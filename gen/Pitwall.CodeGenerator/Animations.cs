using System.Diagnostics;
using System.IO.Compression;
using Microsoft.Extensions.DependencyInjection;
using Pitwall.Console;
using Pitwall.Data;
using SkiaSharp;

namespace Pitwall.CodeGenerator;

/// <summary>
/// Renders the README's animations: pages played from a recorded session one frame at a time,
/// on a session clock that moves exactly a frame's worth each time, then made into GIFs with
/// FFmpeg. They show what the app draws between the feed's updates, so they're the way to see
/// what a change to <see cref="LiveSignals"/> or its tuning does.
/// </summary>
public sealed class Animations
{
    /// <summary>
    /// Frames per second. GIF frame times are in hundredths of a second, and browsers slow down
    /// anything faster than two, so this is the most a GIF can do.
    /// </summary>
    private const int Fps = 50;

    // Smaller than the screenshots', to keep the files a reasonable size
    private const float FontSize = 14;

    // Played before the recorded frames, so every live value has settled into its pace
    private static readonly TimeSpan WarmUp = TimeSpan.FromSeconds(4);

    /// <summary>One animation: a page, from a moment of a recorded session, for a few seconds.</summary>
    /// <param name="Start">The lap to start after (a race), or the moment to start at.</param>
    /// <param name="Rows">The rows of the page to keep, from the top; all of them if null.</param>
    private sealed record Clip(
        string Name,
        string Session,
        object Start,
        string Team,
        Screen Screen,
        double Seconds,
        int? Rows = null
    );

    private static readonly Clip[] Clips =
    [
        new("track", "2026_Mexico_City_Race", 55, "Red Bull Racing", Screen.PitWallTrackMap, 8),
        new(
            "timing",
            "2026_Mexico_City_Race",
            55,
            "Red Bull Racing",
            Screen.PitWallTiming,
            6,
            Rows: 26
        ),
        new(
            "telemetry",
            "2026_Mexico_City_Race",
            55,
            "Red Bull Racing",
            Screen.PitWallTelemetry,
            6
        ),
        // Both McLarens on their final push laps in Q3
        new(
            "delta",
            "2026_Austin_Qualifying",
            new DateTimeOffset(2026, 10, 24, 22, 0, 48, TimeSpan.Zero),
            "McLaren",
            Screen.PitWallTiming,
            8,
            Rows: 25
        ),
    ];

    /// <summary>A session clock that only moves when it's told to.</summary>
    private sealed class SimulatedClock : IDateTimeProvider
    {
        public DateTimeOffset Utc { get; set; }

        // How a replay sets the clock: the time is now minus the delay. Read, it's none, as if
        // watching live, so the pages don't show how long ago the recording was made
        public TimeSpan Delay
        {
            get => TimeSpan.Zero;
            set => Utc = DateTimeOffset.UtcNow - value;
        }

        public bool IsPaused => false;

        public void TogglePause() { }
    }

    public static IEnumerable<string> Names => Clips.Select(x => x.Name);

    public async Task RenderAsync(string repositoryRoot, IReadOnlyCollection<string> names)
    {
        var outputDirectory = Path.Join(repositoryRoot, "docs/images");
        Directory.CreateDirectory(outputDirectory);
        foreach (var clip in Clips.Where(x => names.Count == 0 || names.Contains(x.Name)))
        {
            var path = Path.Join(outputDirectory, $"{clip.Name}.gif");
            await RenderAsync(repositoryRoot, clip, path);
            await Terminal.OutLineAsync(
                $"  Wrote {Path.GetRelativePath(repositoryRoot, path)} ({new FileInfo(path).Length / 1024} KB)"
            );
        }
    }

    private static async Task RenderAsync(string repositoryRoot, Clip clip, string path)
    {
        using var canvas = new Screenshots.Canvas(FontSize);
        var clock = new SimulatedClock();
        await using var services = await Screenshots.BuildServicesAsync(
            canvas.Images,
            linkModel: false,
            clock
        );

        var recording = Unpacked(Path.Join(repositoryRoot, "Sample Data", clip.Session));
        using var player = new SessionPlayer(services, recording.FullName);
        var lapCount = services.GetRequiredService<LapCountProcessor>();
        player.PlayUntil(
            clip.Start switch
            {
                int lap => () => lapCount.Latest.CurrentLap > lap,
                DateTimeOffset moment => () => clock.Utc >= moment,
                _ => throw new ArgumentException($"Can't start at {clip.Start}"),
            }
        );
        services.GetRequiredService<State>().SelectedTeam = clip.Team;
        await Terminal.OutLineAsync(
            $"  {clip.Name}: {clip.Session} from {clock.Utc:HH:mm:ss}, following {clip.Team}"
        );

        var frames = Directory.CreateTempSubdirectory("pitwall-gif-");
        try
        {
            var frame = TimeSpan.FromSeconds(1.0 / Fps);
            var start = clock.Utc;
            var warmUpFrames = (int)(WarmUp / frame);
            var recordedFrames = (int)(clip.Seconds * Fps);
            for (var i = 1; i <= warmUpFrames + recordedFrames; i++)
            {
                player.PlayTo(start + (frame * i));
                using var image = await Screenshots.RenderPageAsync(services, canvas, clip.Screen);
                if (i <= warmUpFrames)
                    continue;

                using var cropped = clip.Rows is { } rows
                    ? image.Subset(SKRectI.Create(0, 0, image.Width, rows * canvas.CellHeight))
                    : null;
                using var data = (cropped ?? image).Encode(SKEncodedImageFormat.Png, 100);
                await File.WriteAllBytesAsync(
                    Path.Join(frames.FullName, $"{i - warmUpFrames:00000}.png"),
                    data.ToArray()
                );
            }

            await EncodeGifAsync(frames.FullName, path);
        }
        finally
        {
            frames.Delete(recursive: true);
            if (recording.Name.StartsWith("pitwall-recording-", StringComparison.Ordinal))
                recording.Delete(recursive: true);
        }
    }

    /// <summary>
    /// The recording ready to play: itself, or for one kept gzipped (<c>live.jsonl.gz</c>), a
    /// temporary copy unpacked.
    /// </summary>
    private static DirectoryInfo Unpacked(string folder)
    {
        var packed = Path.Join(folder, "live.jsonl.gz");
        if (!File.Exists(packed))
            return new DirectoryInfo(folder);

        var unpacked = Directory.CreateTempSubdirectory("pitwall-recording-");
        File.Copy(
            Path.Join(folder, "subscribe.json"),
            Path.Join(unpacked.FullName, "subscribe.json")
        );
        using var input = new GZipStream(File.OpenRead(packed), CompressionMode.Decompress);
        using var output = File.Create(Path.Join(unpacked.FullName, "live.jsonl"));
        input.CopyTo(output);
        return unpacked;
    }

    /// <summary>
    /// The frames as a looping GIF: one palette made for the whole clip, from the pixels that
    /// change most, and only the part of each frame that changed stored.
    /// </summary>
    private static async Task EncodeGifAsync(string frames, string path)
    {
        var input = $"-framerate {Fps} -i \"{Path.Join(frames, "%05d.png")}\"";
        var palette = Path.Join(frames, "palette.png");
        await FfmpegAsync($"{input} -vf palettegen=max_colors=256:stats_mode=diff \"{palette}\"");
        await FfmpegAsync(
            $"{input} -i \"{palette}\" -lavfi \"paletteuse=dither=none:diff_mode=rectangle\" -loop 0 \"{path}\""
        );
    }

    private static async Task FfmpegAsync(string arguments)
    {
        using var process =
            Process.Start(
                new ProcessStartInfo("ffmpeg", $"-y -loglevel error {arguments}")
                {
                    RedirectStandardError = true,
                }
            ) ?? throw new InvalidOperationException("FFmpeg didn't start");
        var errors = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"FFmpeg failed: {errors}");
    }
}
