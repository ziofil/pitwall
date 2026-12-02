using Microsoft.Extensions.DependencyInjection;

namespace Pitwall.Data;

/// <summary>
/// Replays a recorded session into the processors as fast as possible, instead of in real time
/// like <see cref="IJsonTimingClient"/>. Used to render pages from recordings, e.g. for tests and
/// screenshots.
/// </summary>
public static class SessionReplay
{
    /// <summary>
    /// Processes a recording's subscription data and messages, stopping when
    /// <paramref name="stop"/> returns true. The session clock is kept at each message's time, and
    /// left at the time of the last message processed.
    /// </summary>
    /// <param name="directory">A recording folder holding subscribe.json and live.jsonl (or the older .txt names).</param>
    public static void Replay(IServiceProvider services, string directory, Func<bool> stop)
    {
        using var player = new SessionPlayer(services, directory);
        player.PlayUntil(stop);
    }
}

/// <summary>
/// Plays a recorded session into the processors as far as asked, then further on request: e.g. a
/// frame's worth of session time at a time, to render the frames of an animation. The session
/// clock is kept at each message's time as it's processed, as it is when the app replays it.
/// </summary>
public sealed class SessionPlayer : IDisposable
{
    private readonly TimingService _timingService;
    private readonly IDateTimeProvider _clock;
    private readonly IEnumerator<string> _lines;
    private (string Type, string? Data, DateTimeOffset Time)? _next;

    /// <param name="directory">A recording folder holding subscribe.json and live.jsonl (or the older .txt names).</param>
    public SessionPlayer(IServiceProvider services, string directory)
    {
        _timingService = (TimingService)services.GetRequiredService<ITimingService>();
        _clock = services.GetRequiredService<IDateTimeProvider>();

        _timingService.ProcessSubscriptionData(
            File.ReadAllText(FirstExisting(directory, "subscribe.json", "subscribe.txt"))
        );
        _lines = File.ReadLines(FirstExisting(directory, "live.jsonl", "live.txt")).GetEnumerator();
        ReadNext();
    }

    /// <summary>The time of the last message processed, if any.</summary>
    public DateTimeOffset? Last { get; private set; }

    /// <summary>Whether every message has been processed.</summary>
    public bool Finished => _next is null;

    /// <summary>
    /// Processes messages until <paramref name="stop"/> returns true after one, or the recording
    /// ends, leaving the clock at the last message's time.
    /// </summary>
    public void PlayUntil(Func<bool> stop)
    {
        while (_next is { } message)
        {
            Play(message);
            if (stop())
                break;
        }
    }

    /// <summary>Processes every message up to the given time, and sets the clock to it.</summary>
    public void PlayTo(DateTimeOffset time)
    {
        while (_next is { } message && message.Time <= time)
            Play(message);
        SetClock(time);
    }

    public void Dispose() => _lines.Dispose();

    private void Play((string Type, string? Data, DateTimeOffset Time) message)
    {
        SetClock(message.Time);
        _timingService.ProcessData(message.Type, message.Data, message.Time);
        Last = message.Time;
        ReadNext();
    }

    // Keeps the session clock at the given time, as it is when the app replays it
    private void SetClock(DateTimeOffset time) => _clock.Delay = DateTimeOffset.UtcNow - time;

    private void ReadNext()
    {
        _next = null;
        while (_lines.MoveNext())
        {
            if (string.IsNullOrWhiteSpace(_lines.Current))
                continue;
            _next = JsonTimingClient.ProcessLine(_lines.Current);
            return;
        }
    }

    private static string FirstExisting(string directory, params string[] names) =>
        names.Select(x => Path.Join(directory, x)).FirstOrDefault(File.Exists)
        ?? throw new FileNotFoundException($"None of {string.Join(", ", names)} in {directory}");
}
