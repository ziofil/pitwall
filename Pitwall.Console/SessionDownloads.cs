using System.Collections.Concurrent;
using System.Net;
using Microsoft.Extensions.Options;
using Pitwall.Data;

namespace Pitwall.Console;

/// <summary>A download of a past session from F1's archive, running or finished.</summary>
/// <param name="Name">What's being downloaded, e.g. <c>Lusail Qualifying</c>.</param>
public sealed record SessionDownload(string Name, DateTimeOffset Started, Task Task);

/// <summary>
/// Past sessions in F1's archive, by season, and downloads of them into the data directory, where
/// they can be replayed. Downloads carry on in the background when their screen is left.
/// </summary>
public sealed class SessionDownloads(
    IDataImporter importer,
    IOptions<LiveTimingOptions> options,
    ILogger<SessionDownloads> logger
)
{
    /// <summary>The first season in F1's live timing archive.</summary>
    public const int FirstSeason = 2018;

    private readonly ConcurrentDictionary<int, Task<ListMeetingsApiResponse>> _seasons = new();
    private readonly ConcurrentDictionary<int, SessionDownload> _downloads = new();

    /// <summary>The seasons in the archive, latest first.</summary>
    public static IReadOnlyList<int> Seasons(DateTimeOffset now) =>
        [.. Enumerable.Range(FirstSeason, now.Year - FirstSeason + 1).Reverse()];

    /// <summary>
    /// A season's events, fetched the first time it's asked for. A season not published yet
    /// has none.
    /// </summary>
    public Task<ListMeetingsApiResponse> Season(int year) =>
        _seasons.GetOrAdd(year, FetchSeasonAsync);

    /// <summary>
    /// Forgets seasons that couldn't be fetched, and the current one (which gains sessions as
    /// the year goes on), so they're fetched again.
    /// </summary>
    public void Refresh(DateTimeOffset now)
    {
        foreach (var (year, task) in _seasons)
        {
            if (task.IsFaulted || year == now.Year)
                _seasons.TryRemove(year, out _);
        }
    }

    /// <summary>Where a session is saved in the data directory.</summary>
    public string Directory(int year, string location, string session) =>
        Path.Join(
            options.Value.DataDirectory,
            DataImporter.SessionFolderName(year, location, session)
        );

    /// <summary>Whether a session has been downloaded or recorded live, so it can be replayed.</summary>
    public bool IsSaved(int year, string location, string session)
    {
        var directory = Directory(year, location, session);
        return (
                File.Exists(Path.Join(directory, "live.jsonl"))
                || File.Exists(Path.Join(directory, "live.txt"))
            )
            && (
                File.Exists(Path.Join(directory, "subscribe.json"))
                || File.Exists(Path.Join(directory, "subscribe.txt"))
            );
    }

    /// <summary>The latest download of a session, if it's been downloaded in this run.</summary>
    public SessionDownload? Download(int sessionKey) => _downloads.GetValueOrDefault(sessionKey);

    /// <summary>The downloads still running.</summary>
    public IEnumerable<SessionDownload> Running =>
        _downloads.Values.Where(x => !x.Task.IsCompleted);

    /// <summary>Starts downloading a session, unless it's already downloading.</summary>
    public void Start(
        int year,
        ListMeetingsApiResponse.Meeting meeting,
        ListMeetingsApiResponse.Meeting.Session session
    )
    {
        if (Download(session.Key) is { Task.IsCompleted: false })
            return;

        var name = $"{meeting.Location} {session.Name}";
        var directory = Directory(year, meeting.Location, session.Name);
        _downloads[session.Key] = new SessionDownload(
            name,
            DateTimeOffset.UtcNow,
            Task.Run(async () =>
            {
                try
                {
                    // The importer won't write over a recording, so one that stopped part way
                    // through (or has just one of its two files) is in the way
                    if (System.IO.Directory.Exists(directory))
                    {
                        throw new InvalidOperationException(
                            $"{directory} already has part of a recording in it. Delete that folder to download the session."
                        );
                    }
                    await importer.ImportSessionAsync(year, meeting, session.Key);
                    if (!IsSaved(year, meeting.Location, session.Name))
                        throw new InvalidOperationException("Nothing was saved: see the log.");
                    logger.LogInformation("Downloaded {Session} to {Directory}", name, directory);
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "Failed to download {Session}", name);
                    throw;
                }
            })
        );
    }

    private async Task<ListMeetingsApiResponse> FetchSeasonAsync(int year)
    {
        try
        {
            return await importer.GetMeetingsAsync(year);
        }
        catch (HttpRequestException ex)
            when (ex.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden)
        {
            logger.LogInformation("No {Year} season in F1's archive yet", year);
            return new ListMeetingsApiResponse { Year = year, Meetings = [] };
        }
    }
}
