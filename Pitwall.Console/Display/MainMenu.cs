using Pitwall.Data;

namespace Pitwall.Console;

/// <summary>An entry on the launch screen menu.</summary>
/// <param name="Label">What the entry is called.</param>
/// <param name="Detail">A line explaining what it does, shown while it's selected.</param>
/// <param name="Activate">Runs when the entry is chosen with Enter.</param>
/// <param name="Live">Whether it's for a session on now, which the menu marks.</param>
public sealed record MainMenuItem(
    string Label,
    string Detail,
    Func<Task> Activate,
    bool Live = false
);

/// <summary>
/// The launch screen menu, navigated with the arrow keys and Enter. Which entries are offered
/// depends on whether a session is running.
/// </summary>
public sealed class MainMenu(
    State state,
    ILiveTimingClient liveTimingClient,
    IJsonTimingClient jsonTimingClient,
    StartSimulatedSessionOptions replayOptions,
    TimingDataProcessor timingData,
    PitWallContext context,
    Formula1Account accountService,
    SessionSchedule schedule,
    SessionDownloads downloads,
    DownloadBrowser downloadBrowser
)
{
    /// <summary>Whether a live or recorded session has started sending data.</summary>
    public bool SessionRunning => state.SessionStarted || timingData.Latest.Lines.Count > 0;

    public IReadOnlyList<MainMenuItem> Items
    {
        get
        {
            var items = new List<MainMenuItem>();
            if (SessionRunning)
            {
                items.Add(
                    new(
                        "Open the pit wall",
                        context.Team is { } team
                            ? $"Back to the {team.Name} pit wall."
                            : "Follow a team's two cars; ▲ ▼ change team.",
                        () => Go(Screen.PitWallTiming)
                    )
                );
                items.Add(
                    new(
                        "Change team",
                        "Follow a different team's cars.",
                        () => Go(Screen.SelectTeam)
                    )
                );
            }

            // Only one session per run: once one has started its data can't be cleared, so a
            // second one would mix with it
            if (!SessionRunning)
            {
                // Only while a session is on, from F1's schedule, and named after it
                if (schedule.Current(DateTimeOffset.UtcNow) is { } live)
                {
                    items.Add(
                        new(
                            $"Watch {live.Meeting.Replace("Grand Prix", "GP")} {live.Name} live",
                            $"{live.Meeting} {live.Name} at {live.Location}, {live.Start.ToLocalTime():HH:mm}–{live.End.ToLocalTime():HH:mm} your time. Connects to F1's live timing feed.",
                            async () =>
                            {
                                state.SessionStarted = true;
                                await liveTimingClient.StartAsync();
                                await Go(Screen.PitWallTiming);
                            },
                            Live: true
                        )
                    );
                }
                items.Add(
                    new(
                        "Replay a session",
                        "Play back a session you watched live or downloaded.",
                        async () =>
                        {
                            replayOptions.Sessions =
                                await jsonTimingClient.GetDirectoryNamesAsync();
                            replayOptions.SelectedLocation = null;
                            await Go(Screen.StartSimulatedSession);
                        }
                    )
                );
                var downloading = downloads.Running.Select(x => x.Name).ToList();
                var loggedIn =
                    accountService.IsAuthenticated == Formula1Account.AuthenticationResult.Success;
                var archive =
                    $"Any session since {SessionDownloads.FirstSeason} from F1's archive, to replay.";
                items.Add(
                    new(
                        "Download a past session",
                        downloading.Count > 0 ? $"Downloading {string.Join(", ", downloading)}…"
                            : loggedIn ? archive
                            : $"{archive} Needs an F1 TV login.",
                        async () =>
                        {
                            await Go(Screen.DownloadSession);
                            downloadBrowser.Open(DateTimeOffset.UtcNow);
                        }
                    )
                );
            }
            items.Add(
                new(
                    "F1 TV account",
                    accountService.IsAuthenticated == Formula1Account.AuthenticationResult.Success
                        ? "Logged in. Manage your F1 TV account."
                        : "Log in for car telemetry and positions in live sessions, the weekend's timetable and downloads.",
                    () => Go(Screen.ManageAccount)
                )
            );
            items.Add(
                new(
                    "Settings",
                    "Folders, notifications, radio transcription, image drawing and more.",
                    () => Go(Screen.Settings)
                )
            );
            items.Add(new("Quit", "Close Pitwall.", () => Go(Screen.Shutdown)));
            return items;
        }
    }

    /// <summary>The entry under the cursor, keeping the cursor within the menu.</summary>
    public int SelectedIndex
    {
        get
        {
            var count = Items.Count;
            if (state.CursorOffset >= count)
                state.CursorOffset = count - 1;
            return state.CursorOffset;
        }
    }

    private async Task Go(Screen screen)
    {
        if (screen != Screen.Shutdown)
            await Terminal.OutAsync(ControlSequences.ClearScreen(ClearMode.Full));
        state.CurrentScreen = screen;
        state.CursorOffset = 0;
    }
}
