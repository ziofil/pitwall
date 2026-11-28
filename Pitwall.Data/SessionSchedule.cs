using System.Net;
using Microsoft.Extensions.Logging;

namespace Pitwall.Data;

/// <summary>A session from F1's schedule, with its times in UTC.</summary>
/// <param name="Key">F1's key for the session, unique across seasons.</param>
/// <param name="MeetingKey">F1's key for the event (the weekend) it's part of.</param>
/// <param name="Meeting">The event's name, e.g. <c>Qatar Grand Prix</c>.</param>
/// <param name="Location">Where it is, e.g. <c>Lusail</c>.</param>
/// <param name="Name">The session's name, e.g. <c>Qualifying</c>.</param>
public sealed record ScheduledSession(
    int Key,
    int MeetingKey,
    string Meeting,
    string Location,
    string Name,
    DateTimeOffset Start,
    DateTimeOffset End
);

/// <summary>
/// Which session is on now and which is next, from F1's schedule for the year. Fetched in the
/// background and refreshed every few minutes, so asking never waits on the network.
/// </summary>
/// <remarks>
/// The season's timetable needs an F1 TV login. Without one, the session F1's live timing is set
/// up for is still known, which is enough to tell whether a session is on now.
/// </remarks>
public sealed class SessionSchedule(IDataImporter importer, ILogger<SessionSchedule> logger)
{
    /// <summary>A session counts as on from this long before its start.</summary>
    public static readonly TimeSpan OnBefore = TimeSpan.FromMinutes(15);

    /// <summary>
    /// ...and until this long after its scheduled end, which sessions often overrun. After that
    /// it's in F1's archive, ready to download.
    /// </summary>
    public static readonly TimeSpan OnAfter = TimeSpan.FromMinutes(30);

    private static readonly TimeSpan RefreshEvery = TimeSpan.FromMinutes(5);

    private IReadOnlyList<ScheduledSession> _sessions = [];
    private Task? _fetch;
    private DateTimeOffset _nextFetch;

    /// <summary>
    /// Whether F1 has been asked for the schedule yet. Until then there's nothing to go on; after
    /// it, an empty schedule means F1 couldn't be reached.
    /// </summary>
    public bool Fetched { get; private set; }

    /// <summary>Whether a session is on at a time: from a little before it to a while after.</summary>
    public static bool IsOn(ScheduledSession session, DateTimeOffset now) =>
        now >= session.Start - OnBefore && now <= session.End + OnAfter;

    /// <summary>The session on now, if any.</summary>
    public ScheduledSession? Current(DateTimeOffset now) =>
        Sessions().FirstOrDefault(x => IsOn(x, now));

    /// <summary>The next session to start.</summary>
    public ScheduledSession? Next(DateTimeOffset now) =>
        Sessions().Where(x => x.Start > now).MinBy(x => x.Start);

    /// <summary>The last session to have finished.</summary>
    public ScheduledSession? Last(DateTimeOffset now) =>
        Sessions().Where(x => x.End + OnAfter < now).MaxBy(x => x.End);

    /// <summary>
    /// The timetable of the event on now, or else of the next one, in order. Empty without an F1
    /// TV login apart from the session live timing is set up for.
    /// </summary>
    public IReadOnlyList<ScheduledSession> Weekend(DateTimeOffset now) =>
        (Current(now) ?? Next(now)) is { } session
            ? [.. Sessions().Where(x => x.MeetingKey == session.MeetingKey).OrderBy(x => x.Start)]
            : [];

    /// <summary>Fetches the schedule now, rather than waiting for the next refresh.</summary>
    public Task RefreshAsync() => _fetch = FetchAsync();

    private IReadOnlyList<ScheduledSession> Sessions()
    {
        if (_fetch is null or { IsCompleted: true } && DateTimeOffset.UtcNow >= _nextFetch)
            _fetch = FetchAsync();
        return _sessions;
    }

    private async Task FetchAsync()
    {
        _nextFetch = DateTimeOffset.UtcNow + RefreshEvery;
        var season = TryAsync(
            () => importer.GetMeetingsAsync(DateTimeOffset.UtcNow.Year),
            "the season's schedule"
        );
        var current = TryAsync(importer.GetCurrentSessionAsync, "the current session");
        await Task.WhenAll(season, current).ConfigureAwait(false);

        List<ScheduledSession> sessions =
        [
            .. (season.Result?.Meetings ?? []).SelectMany(meeting =>
                meeting.Sessions.Select(session =>
                    Scheduled(meeting.Key, meeting.Name, meeting.Location, session)
                )
            ),
        ];
        if (current.Result is { } now && sessions.All(x => x.Key != now.Key))
        {
            sessions.Add(Scheduled(now.Meeting.Key, now.Meeting.Name, now.Meeting.Location, now));
        }

        // Keep the last schedule if F1 can't be reached this time
        if (sessions.Count > 0)
            _sessions = sessions;
        Fetched = true;
    }

    private static ScheduledSession Scheduled(
        int meetingKey,
        string meeting,
        string location,
        ListMeetingsApiResponse.Meeting.Session session
    ) =>
        new(
            session.Key,
            meetingKey,
            meeting,
            location,
            session.Name,
            new DateTimeOffset(session.StartDate, session.GmtOffset),
            new DateTimeOffset(session.EndDate, session.GmtOffset)
        );

    private async Task<T?> TryAsync<T>(Func<Task<T>> fetch, string what)
        where T : class
    {
        try
        {
            return await fetch().ConfigureAwait(false);
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.Unauthorized)
        {
            logger.LogDebug("Can't fetch {What} without an F1 TV login", what);
            return null;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to fetch {What}", what);
            return null;
        }
    }
}
