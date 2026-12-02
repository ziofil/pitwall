using Pitwall.Console.Graphics;
using Pitwall.Data;

namespace Pitwall.Console;

/// <summary>
/// Options specific to the console app part of Pitwall.
/// </summary>
public sealed record ConsoleOptions : LiveTimingOptions
{
    /// <summary>
    /// Try to conform to Windows/XDG directory standards by default.
    /// <see cref="Environment.SpecialFolder.ApplicationData"/> will return <c>%APPDATA%</c> on Windows,
    /// <c>$XDG_CONFIG_HOME</c> or <c>~/.config</c> on Linux/Mac.
    /// </summary>
    ///
    /// <returns>
    /// <c>%APPDATA%/pitwall/config.json</c> on Windows,
    /// <c>$XDG_CONFIG_HOME/pitwall/config.json</c> or <c>~/.config/pitwall/config.json</c> on Mac/Linux.
    /// </returns>
    public static string ConfigFilePath => GetConfigFilePath();

    /// <summary>
    /// Prefer to use FFmpeg (<c>ffplay</c>) for audio playback (e.g. Team Radio) instead of more native options
    /// such as <c>mpg123</c> or <c>afplay</c>. FFmpeg is always used on Windows.
    /// Defaults to <see langword="false"/> .
    /// </summary>
    public bool PreferFfmpegPlayback { get; set; } = false;

    /// <summary>
    /// If provided, forces the app to output images using the given protocol.
    /// Otherwise, heuristics and queries will be used to determine if graphics are supported, and which protocol to use.
    /// </summary>
    public GraphicsProtocol? ForceGraphicsProtocol { get; set; } = null;

    /// <summary>
    /// Whether the app should try to prevent the display from turning off/sleeping whilst running.
    /// This is similar to running <c>caffeinate -d pitwall</c> on macOS.
    /// </summary>
    public bool PreventDisplaySleep { get; set; } = false;

    /// <summary>
    /// Whether car positions on the track page glide between updates by fitting a line to
    /// recent samples, rather than jumping to each raw sample as it arrives. The smoothed dot
    /// lags live slightly so it can be fitted from the samples around it.
    /// Defaults to <see langword="true"/>.
    /// </summary>
    public bool EnablePositionSmoothing { get; set; } = true;

    /// <summary>
    /// How many times a second pages showing live values (cars, gaps, telemetry, the lap delta)
    /// redraw at most, so they move smoothly between the feed's updates. Higher is smoother, at
    /// the cost of more CPU and more output for the terminal to draw; pages drawing images slow
    /// down by themselves when frames take too long.
    /// Defaults to 30.
    /// </summary>
    public int FrameRate { get; set; } = DefaultFrameRate;

    /// <summary>The default <see cref="FrameRate"/>.</summary>
    public const int DefaultFrameRate = 30;

    /// <summary>The redraw interval of pages showing live values, from <see cref="FrameRate"/>.</summary>
    public TimeSpan LiveFrameInterval() =>
        TimeSpan.FromSeconds(1.0 / Math.Clamp(FrameRate, 1, 240));

    private static string GetConfigFilePath()
    {
        if (OperatingSystem.IsWindows())
        {
            return Path.Join(
                Environment.GetFolderPath(
                    Environment.SpecialFolder.ApplicationData,
                    Environment.SpecialFolderOption.Create
                ),
                "pitwall",
                "config.json"
            );
        }
        else
        {
            var xdgConfigDirectory = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
            if (string.IsNullOrWhiteSpace(xdgConfigDirectory))
            {
                xdgConfigDirectory = Path.Join(
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    ".config"
                );
            }

            return Path.Join(xdgConfigDirectory, "pitwall", "config.json");
        }
    }
}
