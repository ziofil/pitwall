using Pitwall.Data;
using Meeting = Pitwall.Data.ListMeetingsApiResponse.Meeting;
using Session = Pitwall.Data.ListMeetingsApiResponse.Meeting.Session;

namespace Pitwall.Console;

/// <summary>Where a past session is, as far as downloading it goes.</summary>
public enum ArchiveState
{
    /// <summary>In F1's archive, ready to download.</summary>
    Available,

    /// <summary>Being downloaded now.</summary>
    Downloading,

    /// <summary>Downloaded or recorded live, so it can be replayed.</summary>
    Saved,

    /// <summary>The last download of it failed.</summary>
    Failed,

    /// <summary>On now, so not in the archive yet.</summary>
    OnNow,

    /// <summary>Later in the weekend.</summary>
    NotRunYet,

    /// <summary>Over, but F1's archive doesn't have it.</summary>
    NotInArchive,
}

/// <summary>
/// The download screen's three columns: the seasons, the picked season's events (latest first)
/// and the picked event's sessions. The cursor moves in one column at a time: ► goes right, ◄
/// left, and Enter on a session downloads it, or replays it once it's saved.
/// </summary>
public sealed class DownloadBrowser(
    State state,
    SessionDownloads downloads,
    Formula1Account account,
    IJsonTimingClient jsonTimingClient
)
{
    public enum Column
    {
        Season,
        Event,
        Session,
    }

    public Column Active { get; private set; } = Column.Event;

    // Set once the screen has moved on from a new season that has no events yet
    private bool _skippedEmptySeason;

    /// <summary>F1 only serves its archive to logged-in F1 TV subscribers.</summary>
    public bool LoggedIn => account.IsAuthenticated == Formula1Account.AuthenticationResult.Success;

    public bool LoginExpired =>
        account.IsAuthenticated == Formula1Account.AuthenticationResult.ExpiredToken;

    /// <summary>Opens on the latest season's latest event.</summary>
    public void Open(DateTimeOffset now)
    {
        downloads.Refresh(now);
        Active = Column.Event;
        SeasonRow = EventRow = SessionRow = 0;
        _skippedEmptySeason = false;
        state.CursorOffset = 0;
    }

    public IReadOnlyList<int> Seasons(DateTimeOffset now) => SessionDownloads.Seasons(now);

    /// <summary>The row picked in each column.</summary>
    public int SeasonRow { get; private set; }

    public int EventRow { get; private set; }

    public int SessionRow { get; private set; }

    public int Season(DateTimeOffset now) => Seasons(now)[SeasonRow];

    /// <summary>The picked season's events, being fetched or fetched.</summary>
    public Task<ListMeetingsApiResponse> SeasonTask(DateTimeOffset now) =>
        downloads.Season(Season(now));

    /// <summary>
    /// The picked season's events that have begun, latest first; <c>null</c> until they've been
    /// fetched, or if that failed.
    /// </summary>
    public IReadOnlyList<Meeting>? Events(DateTimeOffset now) =>
        SeasonTask(now) is { IsCompletedSuccessfully: true, Result: var season }
            ?
            [
                .. season
                    .Meetings.Where(x => x.Sessions.Any(s => Start(s) <= now))
                    .OrderByDescending(x => x.Sessions.Max(Start)),
            ]
            : null;

    public Meeting? Event(DateTimeOffset now) =>
        Events(now) is { Count: > 0 } events ? events[Math.Min(EventRow, events.Count - 1)] : null;

    /// <summary>The picked event's sessions, in the order they run.</summary>
    public IReadOnlyList<Session> Sessions(DateTimeOffset now) =>
        Event(now)?.Sessions.OrderBy(Start).ToList() ?? [];

    public Session? Session(DateTimeOffset now) =>
        Sessions(now) is { Count: > 0 } sessions
            ? sessions[Math.Min(SessionRow, sessions.Count - 1)]
            : null;

    public static DateTimeOffset Start(Session session) =>
        new(session.StartDate, session.GmtOffset);

    public static DateTimeOffset End(Session session) => new(session.EndDate, session.GmtOffset);

    public ArchiveState StateOf(int year, Meeting meeting, Session session, DateTimeOffset now)
    {
        var download = downloads.Download(session.Key);
        return download is { Task.IsCompleted: false } ? ArchiveState.Downloading
            : downloads.IsSaved(year, meeting.Location, session.Name) ? ArchiveState.Saved
            : download is { Task.IsFaulted: true } ? ArchiveState.Failed
            : now < Start(session) - SessionSchedule.OnBefore ? ArchiveState.NotRunYet
            : now <= End(session) + SessionSchedule.OnAfter ? ArchiveState.OnNow
            : session.Path is null ? ArchiveState.NotInArchive
            : ArchiveState.Available;
    }

    /// <summary>
    /// Takes the cursor's row into the active column, keeping it within the column. Moving to
    /// another season or event starts its own list at the top.
    /// </summary>
    public void Sync(DateTimeOffset now)
    {
        var count = Active switch
        {
            Column.Season => Seasons(now).Count,
            Column.Event => Events(now)?.Count ?? 0,
            _ => Sessions(now).Count,
        };
        var row = Math.Clamp(state.CursorOffset, 0, Math.Max(count - 1, 0));
        state.CursorOffset = row;
        switch (Active)
        {
            case Column.Season when row != SeasonRow:
                SeasonRow = row;
                EventRow = SessionRow = 0;
                break;
            case Column.Event when row != EventRow:
                EventRow = row;
                SessionRow = 0;
                break;
            case Column.Session:
                SessionRow = row;
                break;
        }

        // In the first weeks of a year the new season has no events yet: open on the last one
        if (
            !_skippedEmptySeason
            && Active == Column.Event
            && SeasonRow == 0
            && Events(now) is []
            && Seasons(now).Count > 1
        )
        {
            _skippedEmptySeason = true;
            SeasonRow = 1;
        }
    }

    /// <summary>► and Enter: into the next column. Only Enter acts on a session.</summary>
    public async Task ChooseAsync(bool enter, DateTimeOffset now)
    {
        Sync(now);
        if (!LoggedIn)
        {
            if (enter)
                await GoAsync(Screen.ManageAccount);
            return;
        }

        switch (Active)
        {
            case Column.Season:
                Active = Column.Event;
                state.CursorOffset = EventRow;
                break;
            case Column.Event when Event(now) is not null:
                Active = Column.Session;
                state.CursorOffset = SessionRow;
                break;
            case Column.Session
                when enter && Event(now) is { } meeting && Session(now) is { } session:
                var year = Season(now);
                switch (StateOf(year, meeting, session, now))
                {
                    case ArchiveState.Available or ArchiveState.Failed:
                        downloads.Start(year, meeting, session);
                        break;
                    // One session a run: once one has started, another can't be loaded
                    case ArchiveState.Saved when !state.SessionStarted:
                        state.SessionStarted = true;
                        _ = jsonTimingClient.LoadSimulationDataAsync(
                            downloads.Directory(year, meeting.Location, session.Name)
                        );
                        await GoAsync(Screen.PitWallTiming);
                        break;
                }
                break;
        }
    }

    /// <summary>◄: back to the column on the left.</summary>
    public void Back(DateTimeOffset now)
    {
        Sync(now);
        switch (Active)
        {
            case Column.Session:
                Active = Column.Event;
                state.CursorOffset = EventRow;
                break;
            case Column.Event:
                Active = Column.Season;
                state.CursorOffset = SeasonRow;
                break;
        }
    }

    private async Task GoAsync(Screen screen)
    {
        await Terminal.OutAsync(ControlSequences.ClearScreen(ClearMode.Full));
        state.CurrentScreen = screen;
        state.CursorOffset = 0;
    }
}
