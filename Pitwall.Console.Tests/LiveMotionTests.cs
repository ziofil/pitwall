using Microsoft.Extensions.DependencyInjection;
using Pitwall.Data;
using Xunit.Abstractions;

namespace Pitwall.Console.Tests;

/// <summary>
/// Nothing replayed yet, for tests that play a recording forward themselves, on a session clock
/// that only moves when set: frames are then exactly a frame apart, however long the test takes
/// to draw each.
/// </summary>
public sealed class SteppedSessionFixture()
    : SampleSessionFixture(
        null,
        0,
        services => services.AddSingleton<IDateTimeProvider>(new SteppedClock())
    )
{
    private sealed class SteppedClock : IDateTimeProvider
    {
        public DateTimeOffset Utc { get; private set; }

        // How a replay sets the clock: the time is now minus the delay
        public TimeSpan Delay
        {
            get => TimeSpan.Zero;
            set => Utc = DateTimeOffset.UtcNow - value;
        }

        public bool IsPaused => false;

        public void TogglePause() { }
    }
}

/// <summary>
/// Plays the Mexico City recording forward a frame at a time, as the app draws it, and checks the
/// live values move every frame by about as much, rather than stalling between the feed's updates
/// and then jumping.
/// </summary>
public class LiveMotionTests(SteppedSessionFixture fixture, ITestOutputHelper output)
    : IClassFixture<SteppedSessionFixture>
{
    private const int Fps = 50;

    [Fact]
    public void CarsAndGapsMoveSmoothlyEveryFrame()
    {
        var services = fixture.Services;
        var clock = services.GetRequiredService<IDateTimeProvider>();
        var positions = services.GetRequiredService<TrackPositionSmoother>();
        var gaps = services.GetRequiredService<TimingSmoother>();
        var timing = services.GetRequiredService<TimingDataProcessor>();
        var lapCount = services.GetRequiredService<LapCountProcessor>();

        using var player = new SessionPlayer(services, SampleData.Folder("2026_Mexico_City_Race"));
        player.PlayUntil(() => lapCount.Latest.CurrentLap > 55);

        var start = clock.Utc;
        var frame = TimeSpan.FromSeconds(1.0 / Fps);
        var lastPosition = new Dictionary<string, (double X, double Y)>();
        var lastGap = new Dictionary<string, double>();
        var positionSteps = new Dictionary<string, List<double>>();
        var gapSteps = new List<double>();
        for (var i = 1; i <= 20 * Fps; i++)
        {
            player.PlayTo(start + (frame * i));
            foreach (var (number, line) in timing.Latest.Lines)
            {
                if (line.Retired == true || line.Stopped == true || line.InPit == true)
                    continue;
                if (positions.TryGetSmoothed(number, out var point))
                {
                    if (lastPosition.TryGetValue(number, out var last) && i > 4 * Fps)
                    {
                        var step = Math.Sqrt(
                            Math.Pow(point.x - last.X, 2) + Math.Pow(point.y - last.Y, 2)
                        );
                        (
                            positionSteps.TryGetValue(number, out var list)
                                ? list
                                : positionSteps[number] = []
                        ).Add(step);
                    }
                    lastPosition[number] = point;
                }
                if (gaps.GapToLeader(number) is { } gap)
                {
                    if (lastGap.TryGetValue(number, out var previous) && i > 4 * Fps)
                        gapSteps.Add(Math.Abs(gap - previous));
                    lastGap[number] = gap;
                }
            }
        }

        // A car at racing speed moves a few units of the feed's coordinates every frame, and its
        // speed hardly changes in a fiftieth of a second, so each frame's step is about the last
        // one's. One that stalls shows as frames that don't move, then a frame that jumps.
        var stalls = 0;
        var frames = 0;
        var worstJump = 1.0;
        foreach (var (number, steps) in positionSteps)
        {
            var median = steps.Order().ElementAt(steps.Count / 2);
            if (median < 1)
                continue;
            frames += steps.Count;
            stalls += steps.Count(x => x < median * 0.2);
            for (var i = 1; i < steps.Count; i++)
            {
                if (steps[i - 1] > median * 0.2)
                    worstJump = Math.Max(worstJump, steps[i] / steps[i - 1]);
            }
        }
        var largestGapStep = gapSteps.Max();
        output.WriteLine(
            $"Cars: {frames} frames, {stalls} stalled, worst step {worstJump:0.00}x the one before. "
                + $"Gaps: largest step {largestGapStep:0.0000}s"
        );

        Assert.True(frames > 1000);
        Assert.True(stalls < frames / 1000, $"{stalls} of {frames} car frames stalled");
        Assert.True(worstJump < 1.5, $"A car moved {worstJump:0.00}x its last step in one frame");
        Assert.True(largestGapStep < 0.05, $"A gap changed by {largestGapStep:0.000}s in a frame");
    }
}

/// <summary>
/// Plays the qualifying recording forward a frame at a time and checks the live delta to each
/// car's best lap moves with the car, rather than waiting for each batch of telemetry. Its own
/// class, so its own session: the services hold one recording at a time.
/// </summary>
public class LapDeltaMotionTests(SteppedSessionFixture fixture, ITestOutputHelper output)
    : IClassFixture<SteppedSessionFixture>
{
    private const int Fps = 50;

    [Fact]
    public void TheLapDeltaMovesEveryFrame()
    {
        var services = fixture.Services;
        var clock = services.GetRequiredService<IDateTimeProvider>();
        var delta = services.GetRequiredService<LapDelta>();

        // Both McLarens on their final push laps in Q3
        using var player = new SessionPlayer(services, SampleData.Folder("2026_Austin_Qualifying"));
        var moment = new DateTimeOffset(2026, 10, 24, 22, 0, 48, TimeSpan.Zero);
        player.PlayUntil(() => clock.Utc >= moment);

        var start = clock.Utc;
        var frame = TimeSpan.FromSeconds(1.0 / Fps);
        var last = new Dictionary<string, double>();
        var steps = new List<double>();
        for (var i = 1; i <= 12 * Fps; i++)
        {
            player.PlayTo(start + (frame * i));
            foreach (var number in new[] { "1", "81" })
            {
                if (delta.Live(number) is not { } live)
                    continue;
                if (last.TryGetValue(number, out var previous))
                    steps.Add(Math.Abs(live - previous));
                last[number] = live;
            }
        }

        // It changes as the car goes round, so a frame where it doesn't is one where it's waiting
        // for the next telemetry, to then catch up at once
        var held = steps.Count(x => x < 1e-5);
        output.WriteLine(
            $"Delta: {steps.Count} frames, {held} held, largest step {steps.Max():0.0000}s"
        );
        Assert.True(steps.Count > 1000);
        Assert.True(held < steps.Count / 10, $"{held} of {steps.Count} frames held still");
        Assert.True(steps.Max() < 0.02, $"The delta changed by {steps.Max():0.000}s in a frame");
    }
}
