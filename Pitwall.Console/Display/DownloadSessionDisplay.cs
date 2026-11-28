using Microsoft.Extensions.Options;
using Pitwall.Data;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace Pitwall.Console;

/// <summary>
/// Download a past session from F1's archive: pick the season, the event and the session, in
/// three columns. Saved sessions are marked, and replay from here.
/// </summary>
public sealed class DownloadSessionDisplay(
    State state,
    DownloadBrowser browser,
    SessionDownloads downloads,
    IOptions<LiveTimingOptions> options
) : IDisplay
{
    private const string Spinner = "⠋⠙⠹⠸⠼⠴⠦⠧⠇⠏";
    private const int SeasonWidth = 8;

    public Screen Screen => Screen.DownloadSession;

    public Task<IRenderable> GetContentAsync()
    {
        var now = DateTimeOffset.UtcNow;
        browser.Sync(now);

        var content = new Responsive(
            (width, height) =>
                new Panel(
                    browser.LoggedIn
                        ? Browser(now, width - 4, (height ?? 30) - 2)
                        : new Markup(LoginNeeded())
                )
                {
                    Header = new PanelHeader(
                        browser.LoggedIn
                            ? "[bold] DOWNLOAD A PAST SESSION [/][grey]▲/▼ move · ► choose · ◄ back · Esc menu [/]"
                            : "[bold] DOWNLOAD A PAST SESSION [/][grey]Enter log in · Esc menu [/]"
                    ),
                    Expand = true,
                    Padding = new Padding(1, 0),
                    BorderStyle = new Style(foreground: PitWallTheme.Grid),
                }
        );
        return Task.FromResult<IRenderable>(content);
    }

    private string LoginNeeded() =>
        $"""
            {(
                browser.LoginExpired
                    ? "[yellow]Your F1 TV login has expired.[/]"
                    : "[yellow]Downloading past sessions needs an F1 TV login.[/]"
            )} F1 only serves its archive to logged-in subscribers.

            Press [bold]Enter[/] to log in, or [bold]Esc[/] to go back.
            """;

    private IRenderable Browser(DateTimeOffset now, int width, int height)
    {
        // The detail of the row under the cursor and where downloads go, below the columns
        var detail = new Markup($"[grey]{Detail(now)}[/]");
        var dataDirectory = Markup.Escape(options.Value.DataDirectory);
        var footer = new Markup(
            $"[grey]Downloads are saved in {dataDirectory}, and listed under Replay a session.[/]"
        );
        var rows = Math.Max(3, height - 1 - 1 - Lines(detail, width) - 1 - Lines(footer, width));

        // The event names take what's left after the seasons and sessions, up to the longest
        // names; on wide screens the spare room is left on the right
        var sessionWidth = Math.Clamp(width * 2 / 5, 28, 40);
        var eventWidth = Math.Clamp(width - SeasonWidth - sessionWidth, 16, 36);

        var grid = new Grid()
            .AddColumn(
                new GridColumn
                {
                    Width = SeasonWidth,
                    NoWrap = true,
                    Padding = new(0),
                }
            )
            .AddColumn(
                new GridColumn
                {
                    Width = eventWidth,
                    NoWrap = true,
                    Padding = new(0),
                }
            )
            .AddColumn(
                new GridColumn
                {
                    Width = sessionWidth,
                    NoWrap = true,
                    Padding = new(0),
                }
            );
        grid.AddRow(
            new Markup("[grey]  SEASON[/]"),
            new Markup("[grey]  EVENT[/]"),
            new Markup("[grey]  SESSION[/]")
        );
        grid.AddRow(
            new Rows(SeasonRows(now, rows)),
            new Rows(EventRows(now, eventWidth, rows)),
            new Rows(SessionRows(now, sessionWidth, rows))
        );

        return new Rows(grid, new Text(""), detail, new Text(""), footer);
    }

    private IEnumerable<IRenderable> SeasonRows(DateTimeOffset now, int rows)
    {
        var seasons = browser.Seasons(now);
        var (from, to) = Window(seasons.Count, browser.SeasonRow, rows);
        for (var i = from; i < to; i++)
        {
            yield return Row(
                seasons[i].ToString(System.Globalization.CultureInfo.InvariantCulture),
                "",
                "grey",
                i == browser.SeasonRow,
                browser.Active == DownloadBrowser.Column.Season,
                dim: false,
                SeasonWidth
            );
        }
    }

    private IEnumerable<IRenderable> EventRows(DateTimeOffset now, int width, int rows)
    {
        var season = browser.SeasonTask(now);
        var events = browser.Events(now);
        if (events is null)
        {
            yield return new Markup(
                season.IsFaulted
                    ? $"  [red]Couldn't get the {browser.Season(now)} season[/]"
                    : $"  [grey]Getting the {browser.Season(now)} season…[/]"
            );
            yield break;
        }
        if (events.Count == 0)
        {
            yield return new Markup($"  [grey]No events in {browser.Season(now)} yet[/]");
            yield break;
        }

        var (from, to) = Window(events.Count, browser.EventRow, rows);
        for (var i = from; i < to; i++)
        {
            var meeting = events[i];
            var date = meeting.Sessions.Max(x => x.StartDate);
            yield return Row(
                meeting.Name,
                $"{date:dd MMM}",
                "grey",
                i == Math.Min(browser.EventRow, events.Count - 1),
                browser.Active == DownloadBrowser.Column.Event,
                dim: false,
                width
            );
        }
    }

    private IEnumerable<IRenderable> SessionRows(DateTimeOffset now, int width, int rows)
    {
        if (browser.Event(now) is not { } meeting)
            yield break;

        var year = browser.Season(now);
        var sessions = browser.Sessions(now);
        var (from, to) = Window(sessions.Count, browser.SessionRow, rows);
        for (var i = from; i < to; i++)
        {
            var session = sessions[i];
            var archive = browser.StateOf(year, meeting, session, now);
            var (tag, colour) = archive switch
            {
                ArchiveState.Saved => ("✓ saved", "green"),
                ArchiveState.Downloading => (Downloading(session.Key, now), "#ffe600"),
                ArchiveState.Failed => ("✗ failed", "red"),
                ArchiveState.OnNow => ("● on now", "#e10600"),
                ArchiveState.NotRunYet => ("not run yet", "grey"),
                ArchiveState.NotInArchive => ("not archived", "grey"),
                _ => ("", "grey"),
            };
            yield return Row(
                $"{session.StartDate:ddd}  {session.Name}",
                tag,
                colour,
                i == Math.Min(browser.SessionRow, sessions.Count - 1),
                browser.Active == DownloadBrowser.Column.Session,
                dim: archive
                    is ArchiveState.NotRunYet
                        or ArchiveState.OnNow
                        or ArchiveState.NotInArchive,
                width
            );
        }
    }

    /// <summary>What the row under the cursor is, and what Enter or ► does with it.</summary>
    private string Detail(DateTimeOffset now)
    {
        var year = browser.Season(now);
        if (browser.SeasonTask(now) is { IsFaulted: true, Exception: var ex })
            return $"[red]{Markup.Escape(ex.GetBaseException().Message)}[/]";

        switch (browser.Active)
        {
            case DownloadBrowser.Column.Season:
                return browser.Events(now) is { } events
                    ? $"The {year} season: {events.Count} events so far. ► to see them."
                    : $"The {year} season.";
            case DownloadBrowser.Column.Event:
                return browser.Event(now) is { } meeting
                    ? $"{Markup.Escape(meeting.Name)}, {Markup.Escape(meeting.Location)}. ► to pick a session; ◄ for other seasons."
                    : "◄ for other seasons.";
        }

        if (browser.Event(now) is not { } current || browser.Session(now) is not { } session)
            return "";
        var name = Markup.Escape($"{current.Location} {session.Name}");
        return browser.StateOf(year, current, session, now) switch
        {
            ArchiveState.Available =>
                $"{name} {year}. Enter downloads it from F1's archive (a minute or so), ready to replay.",
            ArchiveState.Downloading =>
                $"Downloading {name}… It carries on if you leave this screen.",
            ArchiveState.Saved when state.SessionStarted =>
                $"{name} is saved. Restart Pitwall to replay it: one session runs at a time.",
            ArchiveState.Saved => $"{name} is saved. [white]Enter replays it.[/]",
            ArchiveState.Failed =>
                $"[red]The download failed: {Markup.Escape(downloads.Download(session.Key)?.Task.Exception?.GetBaseException().Message ?? "")}[/] Enter tries again.",
            ArchiveState.OnNow =>
                $"{name} is on now: watch it live from the menu. It can be downloaded half an hour after it ends.",
            ArchiveState.NotRunYet =>
                $"{name} hasn't run yet: {DownloadBrowser.Start(session).ToLocalTime():ddd d MMM HH:mm} your time.",
            _ => $"F1's archive doesn't have {name}.",
        };
    }

    private string Downloading(int sessionKey, DateTimeOffset now)
    {
        var elapsed = now - (downloads.Download(sessionKey)?.Started ?? now);
        var frame = Spinner[(int)(elapsed.TotalMilliseconds / 100) % Spinner.Length];
        return $"{frame} {(int)elapsed.TotalMinutes}:{elapsed.Seconds:00}";
    }

    /// <summary>
    /// One row of a column, filling its width: the label, with a tag on the right. The row under
    /// the cursor is marked in red, and drawn inverted in the column the cursor is in.
    /// </summary>
    private static Markup Row(
        string label,
        string tag,
        string tagColour,
        bool selected,
        bool active,
        bool dim,
        int width
    )
    {
        // A two-character margin (the marker and a space), the label, a space, the tag, a space
        var tagWidth = tag.Length == 0 ? 0 : tag.Length + 1;
        var text = Fit(label, Math.Max(1, width - 3 - tagWidth));
        var line = Markup.Escape(text) + (tag.Length == 0 ? "" : " " + Markup.Escape(tag));
        if (selected && active)
            return new Markup($"[#e10600]▌[/][bold black on white] {line} [/]");

        var labelColour =
            selected ? "bold white"
            : dim ? "grey"
            : "white";
        var tagMarkup = tag.Length == 0 ? "" : $" [{tagColour}]{Markup.Escape(tag)}[/]";
        return new Markup(
            $"{(selected ? "[#e10600]▌[/]" : " ")} [{labelColour}]{Markup.Escape(text)}[/]{tagMarkup} "
        );
    }

    /// <summary>Cuts text to a width with an ellipsis, or pads it out to it.</summary>
    private static string Fit(string text, int width) =>
        text.Length > width ? text[..(width - 1)] + "…" : text.PadRight(width);

    /// <summary>The rows of a list to show, keeping the selected one in view.</summary>
    private static (int From, int To) Window(int count, int selected, int rows)
    {
        var from = Math.Clamp(selected - rows / 2, 0, Math.Max(count - rows, 0));
        return (from, Math.Min(count, from + rows));
    }

    private static int Lines(IRenderable renderable, int width) =>
        Segment
            .SplitLines(
                renderable.Render(
                    new RenderOptions(
                        AnsiConsole.Console.Profile.Capabilities,
                        new Size(width, 1000)
                    ),
                    width
                )
            )
            .Count;
}
