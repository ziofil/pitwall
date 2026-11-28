using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Pitwall.Data;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace Pitwall.Console.Tests;

/// <summary>
/// Replays the recorded 2024 Silverstone race from the repository's sample data up to lap 30.
/// </summary>
public sealed class SampleRaceFixture() : SampleSessionFixture("2024_Silverstone_Race", ReplayToLap)
{
    public const int ReplayToLap = 30;
}

/// <summary>
/// Replays the 2026 Mexico City Grand Prix to lap 56: a recording joined mid-race (at lap 29),
/// with a safety car and a red flag.
/// </summary>
public sealed class SampleMexicoFixture() : SampleSessionFixture("2026_Mexico_City_Race", 55);

/// <summary>Replays the whole recorded 2024 Imola qualifying session.</summary>
public sealed class SampleQualifyingFixture()
    : SampleSessionFixture("2024_Imola_Qualifying", int.MaxValue);

/// <summary>
/// 2026 United States GP qualifying in Q3, as both McLarens are on their final push laps: they
/// cross the line at 22:01:10 and 22:01:18.
/// </summary>
public sealed class SampleAustinQualifyingFixture()
    : SampleSessionFixture(
        "2026_Austin_Qualifying",
        new DateTimeOffset(2026, 10, 24, 22, 0, 40, TimeSpan.Zero)
    );

/// <summary>
/// Pitwall just launched: no session started, no data. F1's schedule is
/// <see cref="FakeArchive"/>'s, between sessions: qualifying at the Qatar Grand Prix finished a
/// couple of hours ago.
/// </summary>
public sealed class NoSessionFixture() : SampleSessionFixture(null, 0);

/// <summary>
/// Pitwall just launched during a session: F1's schedule and archive are <see cref="FakeArchive"/>,
/// half an hour into qualifying at the Qatar Grand Prix.
/// </summary>
public sealed class LiveSessionFixture()
    : SampleSessionFixture(
        null,
        0,
        services =>
            services.AddSingleton<IDataImporter>(x => new FakeArchive(
                x.GetRequiredService<Microsoft.Extensions.Options.IOptions<LiveTimingOptions>>()
            ))
    );

/// <summary>
/// Replays a recorded session from the repository's sample data up to a set lap, so displays can
/// be rendered against real timing data. With no session, nothing is replayed. F1's schedule and
/// archive are a <see cref="FakeArchive"/> with nothing on, so tests never go to F1's servers.
/// </summary>
public abstract class SampleSessionFixture : IDisposable
{
    public IServiceProvider Services { get; }

    // An empty data directory of its own, deleted when the tests using the fixture are done
    private readonly string _dataDirectory;

    /// <summary>Whether the circuit outline could be downloaded for the track page.</summary>
    public bool HasCircuitMap { get; }

    /// <summary>Replays a recorded session from the sample data up to a moment of it.</summary>
    protected SampleSessionFixture(string session, DateTimeOffset until)
        : this(null, 0)
    {
        var clock = Services.GetRequiredService<IDateTimeProvider>();
        SessionReplay.Replay(Services, SampleData.Folder(session), () => clock.Utc >= until);
        HasCircuitMap =
            Services.GetRequiredService<SessionInfoProcessor>().Latest.CircuitPoints.Count > 0;
    }

    /// <param name="configure">Changes to the services, e.g. fakes for F1's servers.</param>
    protected SampleSessionFixture(
        string? session,
        int replayToLap,
        Action<IServiceCollection>? configure = null
    )
    {
        // An empty data directory, so tests never find a downloaded Whisper model and start
        // transcribing (which would download radio audio)
        var dataDirectory = _dataDirectory = Path.Join(
            Path.GetTempPath(),
            $"pitwall-tests-{Guid.NewGuid():N}"
        );
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?> { ["DataDirectory"] = dataDirectory }
            )
            .Build();
        var services = new ServiceCollection()
            .AddLogging(logging => logging.AddProvider(NullLoggerProvider.Instance))
            .AddLiveTiming(configuration)
            .AddSingleton<State>()
            .AddSingleton<PitWallContext>()
            .AddSingleton<PitWallComponents>()
            .Configure<ConsoleOptions>(_ => { })
            .AddSingleton<NoTerminalImages>()
            .AddSingleton<Graphics.ITerminalImages>(x => x.GetRequiredService<NoTerminalImages>())
            .AddSingleton<StartSimulatedSessionOptions>()
            .AddSingleton<SessionDownloads>()
            .AddSingleton<DownloadBrowser>()
            .AddSingleton<DownloadSessionDisplay>()
            .AddSingleton<MainMenu>()
            .AddSingleton<SettingsStore>()
            .AddSingleton<SettingsDisplay>()
            .AddSingleton<RadioTranscriber>()
            .AddSingleton<MainDisplay>()
            .AddSingleton<SelectTeamDisplay>()
            .AddSingleton<PitWallTimingDisplay>()
            .AddSingleton<PitWallStrategyDisplay>()
            .AddSingleton<PitWallTelemetryDisplay>()
            .AddSingleton<PitWallTrackMapDisplay>()
            .AddSingleton<PitWallCommsDisplay>()
            .AddSingleton<RainRadar>()
            .AddSingleton<RainForecast>()
            .AddSingleton<PitWallWeatherDisplay>()
            .AddSingleton<IDataImporter>(x => new FakeArchive(
                x.GetRequiredService<Microsoft.Extensions.Options.IOptions<LiveTimingOptions>>(),
                intoQualifying: TimeSpan.FromHours(3)
            ));
        configure?.Invoke(services);
        Services = services.BuildServiceProvider();

        if (session is null)
            return;
        var lapCount = Services.GetRequiredService<LapCountProcessor>();
        SessionReplay.Replay(
            Services,
            SampleData.Folder(session),
            () => lapCount.Latest.CurrentLap > replayToLap
        );

        // Circuits are shipped with Pitwall, so the map is always there for known circuits
        HasCircuitMap =
            Services.GetRequiredService<SessionInfoProcessor>().Latest.CircuitPoints.Count > 0;
    }

    /// <summary>
    /// Renders a display to plain text at the given terminal size. Also writes the text and a
    /// coloured HTML version to a <c>renders</c> folder next to the test assembly (or to
    /// <c>PITWALL_RENDER_DIR</c> if set), for looking at the result.
    /// </summary>
    public async Task<string> RenderAsync(IDisplay display, int width = 160, int height = 45)
    {
        var content = await display.GetContentAsync();
        var console = AnsiConsole.Create(
            new AnsiConsoleSettings
            {
                Ansi = AnsiSupport.Yes,
                ColorSystem = ColorSystemSupport.TrueColor,
                Out = new AnsiConsoleOutput(new StringWriter()),
                Interactive = InteractionSupport.No,
            }
        );
        console.Profile.Width = width;
        console.Profile.Height = height;
        var recorder = new Recorder(console);
        recorder.Write(content);
        var text = recorder.ExportText();

        var outputDirectory = Environment.GetEnvironmentVariable("PITWALL_RENDER_DIR");
        if (string.IsNullOrWhiteSpace(outputDirectory))
            outputDirectory = Path.Join(AppContext.BaseDirectory, "renders");

        Directory.CreateDirectory(outputDirectory);
        var name = $"{GetType().Name}-{display.Screen}-{width}x{height}";
        await File.WriteAllTextAsync(Path.Join(outputDirectory, $"{name}.txt"), text);
        var html = recorder
            .ExportHtml()
            .Replace(
                "<pre",
                "<pre style=\"background:#000;color:#ddd;font-family:Menlo,monospace;font-size:13px;line-height:1.2;margin:0;padding:8px\""
            );
        await File.WriteAllTextAsync(
            Path.Join(outputDirectory, $"{name}.html"),
            $"<html><body style='margin:0;background:#000'>{html}</body></html>"
        );

        return text;
    }

    public void Dispose()
    {
        if (Directory.Exists(_dataDirectory))
            Directory.Delete(_dataDirectory, recursive: true);
        GC.SuppressFinalize(this);
    }
}

/// <summary>
/// A stand-in for the terminal's image support. By default it reports no inline graphics, so
/// pages use their text fallbacks; tests can switch it on and look at the last image encoded.
/// </summary>
internal sealed class NoTerminalImages : Graphics.ITerminalImages
{
    public bool Supported { get; set; }

    /// <summary>The last image a page sent, as PNG.</summary>
    public byte[]? LastImage { get; private set; }

    public (int Columns, int Rows) WindowCells => (160, 45);

    // A high-resolution screen: 18x36 pixels per cell
    public (int Width, int Height) CellsToPixels(int columns, int rows) =>
        (columns * 18, rows * 36);

    public string[] Encode(SkiaSharp.SKImage image, int columns, int rows)
    {
        using var data = Graphics.SKImageExtensions.EncodeFastPng(image);
        LastImage = data.ToArray();
        return ["image"];
    }
}
