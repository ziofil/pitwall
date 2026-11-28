using Pitwall.Data;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace Pitwall.Console;

public class MainDisplay(
    MainMenu menu,
    PitWallContext context,
    SessionInfoProcessor sessionInfo,
    SessionSchedule schedule,
    IHttpClientFactory httpClientFactory,
    Formula1Account accountService,
    ILogger<MainDisplay> logger
) : IDisplay
{
    public Screen Screen => Screen.Main;

    private Task<string?>? _fetchVersionTask = null;

    private static readonly string[] Logo =
    [
        "██████╗ ██╗████████╗██╗    ██╗ █████╗ ██╗     ██╗     ",
        "██╔══██╗██║╚══██╔══╝██║    ██║██╔══██╗██║     ██║     ",
        "██████╔╝██║   ██║   ██║ █╗ ██║███████║██║     ██║     ",
        "██╔═══╝ ██║   ██║   ██║███╗██║██╔══██║██║     ██║     ",
        "██║     ██║   ██║   ╚███╔███╔╝██║  ██║███████╗███████╗",
        "╚═╝     ╚═╝   ╚═╝    ╚══╝╚══╝ ╚═╝  ╚═╝╚══════╝╚══════╝",
    ];

    // Top to bottom, from racing red to white
    private static readonly string[] LogoColours =
    [
        "#e10600",
        "#ea3a2f",
        "#f2705f",
        "#f8a497",
        "#fcd2cb",
        "#8a8a96",
    ];

    public Task<IRenderable> GetContentAsync()
    {
        var logo = new Rows(
            Logo.Select(
                    (line, i) => (IRenderable)new Markup($"[{LogoColours[i]}]{line}[/]").Centered()
                )
                .Append(new Text(""))
                .Append(new Markup("[bold white]THE TEAM VIEW OF LIVE F1 TIMING[/]").Centered())
                .Append(new Markup($"[grey]{Chequer(40)}[/]").Centered())
        );

        var now = DateTimeOffset.UtcNow;
        var menuPanel = MenuPanel();

        // The version, the update notice when there is one, then the credits that fit
        var update = NewerVersion() is { } newer
            ? $"[green]Pitwall {Markup.Escape(newer)} is out: github.com/ziofil/pitwall/releases[/]"
            : null;
        string[] credits =
        [
            $"v{ThisAssembly.NuGetPackageVersion}",
            .. update is null ? new[] { "github.com/ziofil/pitwall" } : [],
            "a fork of undercut-f1 by Aman Dhoot",
            "unofficial, not associated with Formula 1",
        ];

        var content = new Responsive(
            (width, height) =>
            {
                // Size the panels to their content at this width (the status wraps more on
                // narrow screens), leaving any spare height as space below. On short terminals
                // things give way in turn so the panels keep their height: the pit wall keys
                // (its footer shows them too), then the logo for a one-line title, then the
                // weekend's timetable
                var menuWidth = width * 3 / 5;
                var menuHeight = Lines(menuPanel, menuWidth);
                (bool Keys, bool Weekend, bool Compact)[] fits =
                [
                    (true, true, false),
                    (false, true, false),
                    (false, true, true),
                    (false, false, true),
                ];
                Panel live = null!;
                IRenderable status = null!;
                var liveHeight = 0;
                var bodyHeight = 0;
                var compact = false;
                foreach (var (keys, weekend, smallTitle) in fits)
                {
                    live = LivePanel(now, weekend);
                    status = StatusPanel(keys);
                    liveHeight = Lines(live, width - menuWidth);
                    bodyHeight = Math.Max(
                        menuHeight,
                        liveHeight + Lines(status, width - menuWidth)
                    );
                    compact = smallTitle;
                    var titleHeight = compact ? 1 : Logo.Length + 3;
                    if (height is not { } rows || titleHeight + 1 + bodyHeight + 1 <= rows)
                        break;
                }

                // The status takes the rest of the column, so it ends level with the menu
                var body = new Layout("Body").SplitColumns(
                    new Layout("Menu", menuPanel).Ratio(3),
                    new Layout("Right")
                        .Ratio(2)
                        .SplitRows(
                            new Layout("Live", live).Size(liveHeight),
                            new Layout("Status", status)
                        )
                );
                var footerParts = new List<string>();
                foreach (var part in credits)
                {
                    var candidate = footerParts.Append(part).Prepend(update ?? "");
                    if (Markup.Remove(string.Join(" · ", candidate)).Length > width - 2)
                        break;
                    footerParts.Add(part);
                }
                var footer = new Markup(
                    string.Join(
                        "[grey] · [/]",
                        footerParts
                            .Select(x => $"[grey]{Markup.Escape(x)}[/]")
                            .Prepend(update ?? "")
                            .Where(x => x.Length > 0)
                    )
                ).Centered();

                var title = compact
                    ? (IRenderable)
                        new Markup(
                            "[bold #e10600]PITWALL[/] [grey]·[/] [bold white]THE TEAM VIEW OF LIVE F1 TIMING[/]"
                        ).Centered()
                    : logo;
                return new Layout("Main").SplitRows(
                    new Layout("Logo", title).Size(compact ? 1 : Logo.Length + 3),
                    new Layout("Gap", new Text("")).Size(1),
                    new Layout("Body", body).Size(bodyHeight),
                    new Layout("Footer", footer).Size(1),
                    new Layout("Spare", new Text(""))
                );
            }
        );

        return Task.FromResult<IRenderable>(content);
    }

    private IRenderable MenuPanel()
    {
        var items = menu.Items;
        var selected = menu.SelectedIndex;
        var rows = new List<IRenderable>();
        for (var i = 0; i < items.Count; i++)
        {
            var label = Markup.Escape(items[i].Label);
            var live = items[i].Live ? " [#e10600]●[/]" : "";
            rows.Add(
                i == selected
                    ? new Markup($"[#e10600]▌[/][bold black on white] {label} [/]{live}")
                    : new Markup($"  [white]{label}[/]{live}")
            );
        }
        rows.Add(new Text(""));
        rows.Add(new Markup($"[grey]{Markup.Escape(items[selected].Detail)}[/]"));

        return new Panel(new Rows(rows))
        {
            Header = new PanelHeader("[bold] MENU [/][grey]▲/▼ move · Enter open [/]"),
            Expand = true,
            Padding = new Padding(1, 0),
            BorderStyle = new Style(foreground: PitWallTheme.Grid),
        };
    }

    /// <summary>
    /// The session on now, or else the next one, and the weekend's timetable when it's known
    /// (that needs an F1 TV login).
    /// </summary>
    private Panel LivePanel(DateTimeOffset now, bool withWeekend)
    {
        var rows = new List<IRenderable>();
        var live = schedule.Current(now);
        if (live is not null)
        {
            var progress =
                now < live.Start ? $"starts in {Until(live.Start - now)}"
                : now <= live.End ? $"{Until(now - live.Start)} in"
                : "running over";
            rows.Add(new Markup($"[bold #e10600]●[/] [bold]{Markup.Escape(live.Meeting)}[/]"));
            rows.Add(
                new Markup($"  [bold white]{Markup.Escape(live.Name)}[/] [grey]· {progress}[/]")
            );
            rows.Add(
                new Markup(
                    $"  [grey]{live.Start.ToLocalTime():HH:mm}–{live.End.ToLocalTime():HH:mm} your time[/]"
                )
            );
        }
        else if (schedule.Next(now) is { } next)
        {
            rows.Add(new Markup("[grey]Nothing on right now. Next:[/]"));
            rows.Add(
                new Markup(
                    $"[bold]{Markup.Escape(next.Meeting)}[/] [grey]·[/] {Markup.Escape(next.Name)}"
                )
            );
            rows.Add(
                new Markup(
                    $"[grey]{next.Start.ToLocalTime():ddd d MMM HH:mm} your time · in {Until(next.Start - now)}[/]"
                )
            );
        }
        else if (schedule.Last(now) is { } last)
        {
            rows.Add(new Markup("[grey]Nothing on right now. Last:[/]"));
            rows.Add(
                new Markup(
                    $"[bold]{Markup.Escape(last.Meeting)}[/] [grey]·[/] {Markup.Escape(last.Name)}"
                )
            );
            rows.Add(
                new Markup($"[grey]ended {last.End.ToLocalTime():ddd d MMM HH:mm} your time[/]")
            );
        }
        else
        {
            rows.Add(
                new Markup(
                    schedule.Fetched
                        ? "[grey]Couldn't reach F1's live timing.[/]"
                        : "[grey]Checking F1's live timing…[/]"
                )
            );
        }

        var weekend = withWeekend ? schedule.Weekend(now) : [];
        if (weekend.Count > 1)
        {
            rows.Add(new Text(""));
            rows.Add(new Markup("[grey]This weekend, your time[/]"));
            // One space between columns, so the longest names fit beside the menu at 80 columns
            var grid = new Grid()
                .AddColumn(
                    new GridColumn
                    {
                        Width = 3,
                        NoWrap = true,
                        Padding = new(0, 0, 1, 0),
                    }
                )
                .AddColumn(new GridColumn { NoWrap = true, Padding = new(0, 0, 1, 0) })
                .AddColumn(new GridColumn { NoWrap = true, Padding = new(0) });
            foreach (var session in weekend)
            {
                var on = SessionSchedule.IsOn(session, now);
                grid.AddRow(
                    new Markup($"[grey]{session.Start.ToLocalTime():ddd}[/]"),
                    new Markup(
                        on ? $"[bold]{Markup.Escape(session.Name)}[/]" : Markup.Escape(session.Name)
                    ),
                    new Markup(
                        on ? "[#e10600]● live[/]"
                        : session.Start < now ? "[grey]done[/]"
                        : $"{session.Start.ToLocalTime():HH:mm}"
                    )
                );
            }
            rows.Add(grid);
        }

        return new Panel(new Rows(rows))
        {
            Header = new PanelHeader(
                live is null ? "[bold] LIVE [/]" : "[bold] [#e10600]●[/] LIVE NOW [/]"
            ),
            Expand = true,
            Padding = new Padding(1, 0),
            BorderStyle = new Style(foreground: PitWallTheme.Grid),
        };
    }

    /// <summary>A time to go or gone, roughly: <c>1d 4h</c>, <c>3h 20m</c>, <c>12 min</c>.</summary>
    private static string Until(TimeSpan span) =>
        span.TotalDays >= 1 ? $"{(int)span.TotalDays}d {span.Hours}h"
        : span.TotalHours >= 1 ? $"{(int)span.TotalHours}h {span.Minutes}m"
        : $"{Math.Max(1, (int)Math.Round(span.TotalMinutes))} min";

    private IRenderable StatusPanel(bool withKeys)
    {
        // Labels in their own column, so values that wrap stay lined up
        var grid = new Grid().AddColumn(new GridColumn { Width = 7, NoWrap = true }).AddColumn();
        void Row(string label, string value) =>
            grid.AddRow(new Markup($"[grey]{label}[/]"), new Markup(value));

        if (menu.SessionRunning)
        {
            var session = string.Join(
                " · ",
                new[] { sessionInfo.Latest.Meeting?.Name, sessionInfo.Latest.Name }.Where(x =>
                    !string.IsNullOrWhiteSpace(x)
                )
            );
            Row(
                "SESSION",
                (session.Length == 0 ? "[bold]starting…[/]" : $"[bold]{Markup.Escape(session)}[/]")
                    + "\n[grey]restart Pitwall to watch a different session[/]"
            );
        }
        else
        {
            Row("SESSION", "none running yet");
        }

        // The pit wall follows the leading team until another is picked
        var team = menu.SessionRunning ? context.Team : null;
        Row(
            "TEAM",
            team is null
                ? "[grey]leading team · ▲ ▼ to change[/]"
                : $"[{PitWallTheme.TeamColour(team.Colour).ToMarkup()}]■[/] [bold]{Markup.Escape(team.Name)}[/]"
        );

        Row(
            "F1 TV",
            accountService.IsAuthenticated switch
            {
                Formula1Account.AuthenticationResult.Success =>
                    $"[green]logged in[/] [grey]until {accountService.Payload!.Expiry:yyyy-MM-dd}[/]",
                Formula1Account.AuthenticationResult.ExpiredToken =>
                    "[yellow]login expired[/] [grey]· see F1 TV account[/]",
                _ =>
                    "[yellow]not logged in[/] [grey](needed for live telemetry)[/]",
            }
        );

        var keys = new Grid().AddColumn(new GridColumn { Width = 5, NoWrap = true }).AddColumn();
        foreach (
            var (key, action) in new[]
            {
                ("◄ ►", "change page (or 1–6)"),
                ("▲ ▼", "change team (also Tab)"),
                ("Enter", "pick from the team list"),
                ("Esc", "back to this menu"),
                ("Space", "sync to TV at the start"),
                ("D", "stream delay"),
                ("P", "pause the clock"),
            }
        )
        {
            keys.AddRow(new Markup($"[white]{key}[/]"), new Markup($"[grey]{action}[/]"));
        }

        var rows = new List<IRenderable> { grid };
        if (withKeys)
        {
            rows.Add(new Text(""));
            rows.Add(new Markup("[grey]On the pit wall[/]"));
            rows.Add(keys);
        }

        return new Panel(new Rows(rows))
        {
            Header = new PanelHeader("[bold] STATUS [/]"),
            Expand = true,
            Padding = new Padding(1, 0),
            BorderStyle = new Style(foreground: PitWallTheme.Grid),
        };
    }

    private static string Chequer(int width) =>
        string.Concat(Enumerable.Range(0, width).Select(i => i % 2 == 0 ? "▀" : "▄"));

    /// <summary>
    /// The latest release on GitHub if it's newer than this one, else <c>null</c>. Fetched in the
    /// background, so this is <c>null</c> until the answer is in (or if it can't be fetched).
    /// </summary>
    private string? NewerVersion()
    {
        _fetchVersionTask ??= Task.Run(GetLatestVersionAsync);
        return
            _fetchVersionTask is { IsCompletedSuccessfully: true, Result: { } latest }
            && Version.TryParse(latest.TrimStart('v'), out var latestVersion)
            && Version.TryParse(ThisAssembly.NuGetPackageVersion, out var current)
            && latestVersion > current
            ? latest
            : null;
    }

    /// <summary>How many lines a renderable takes at a width.</summary>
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

    private async Task<string?> GetLatestVersionAsync()
    {
        // Not the "Default" client: that one carries the F1 account token
        var httpClient = httpClientFactory.CreateClient("Public");
        var res = await httpClient.GetFromJsonAsync(
            "https://api.github.com/repos/ziofil/pitwall/tags",
            ConsoleSerializerContext.Pretty.GitHubTagEntryArray
        );
        var tag = res?.FirstOrDefault()?.Name;
        logger.LogInformation("Latest tag from GitHub: {Tag}", tag);
        return tag;
    }

    internal record GitHubTagEntry(string Name);
}
