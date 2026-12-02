namespace Pitwall.Data.Tests;

public class LiveSignalsTests
{
    private static readonly DateTimeOffset Start = new(2024, 7, 7, 14, 0, 0, TimeSpan.Zero);

    private static LiveSignals Smoother(double resetThreshold = 100) =>
        new(
            new LiveSignalOptions
            {
                Window = TimeSpan.FromSeconds(10),
                MaxExtrapolation = TimeSpan.FromSeconds(1),
                Discontinuity = resetThreshold,
            }
        );

    [Fact]
    public void InterpolatesBetweenSamples()
    {
        var smoother = Smoother();
        // A value rising steadily by 1 per second, sampled once a second
        for (var i = 0; i <= 5; i++)
            smoother.Add("x", Start.AddSeconds(i), i);

        Assert.True(smoother.TryGet("x", Start.AddSeconds(2.5), out var value));
        Assert.Equal(2.5, value, precision: 6);
    }

    [Fact]
    public void FollowsCurvesWithAQuadraticFit()
    {
        var smoother = Smoother();
        for (var i = 0; i <= 5; i++)
            smoother.Add("x", Start.AddSeconds(i), i * i);

        Assert.True(smoother.TryGet("x", Start.AddSeconds(3.5), out var value));
        Assert.Equal(12.25, value, precision: 6);
    }

    [Fact]
    public void ExtrapolatesLinearlyAndOnlyBriefly()
    {
        var smoother = Smoother();
        for (var i = 0; i <= 5; i++)
            smoother.Add("x", Start.AddSeconds(i), i * i);

        // The trend at the newest sample is about 10 per second; extrapolation stops after 1s
        Assert.True(smoother.TryGet("x", Start.AddSeconds(5.5), out var soon));
        Assert.True(smoother.TryGet("x", Start.AddSeconds(30), out var later));
        Assert.InRange(soon, 29, 31);
        Assert.InRange(later, 34, 36);
    }

    [Fact]
    public void JumpsAtADiscontinuityRatherThanRamping()
    {
        var smoother = Smoother(resetThreshold: 2);
        for (var i = 0; i <= 5; i++)
            smoother.Add("x", Start.AddSeconds(i), 1.0);
        // A pit stop: the gap jumps by 20 seconds and should show as a jump, not a ramp, at the
        // moment it happened
        smoother.Add("x", Start.AddSeconds(6), 21.0);

        Assert.True(smoother.TryGet("x", Start.AddSeconds(5.9), out var before));
        Assert.True(smoother.TryGet("x", Start.AddSeconds(6), out var after));
        Assert.Equal(1.0, before, precision: 6);
        Assert.Equal(21.0, after, precision: 6);
    }

    [Fact]
    public void MarkedDiscontinuitiesSplitTheCurve()
    {
        var smoother = Smoother();
        // A lap distance: rising, then starting again from zero at the line
        for (var i = 0; i <= 5; i++)
            smoother.Add("x", Start.AddSeconds(i), 4000 + (80 * i));
        for (var i = 6; i <= 9; i++)
            smoother.Add("x", Start.AddSeconds(i), 80 * (i - 6), discontinuity: i == 6);

        Assert.True(smoother.TryGet("x", Start.AddSeconds(4.5), out var lastLap));
        Assert.True(smoother.TryGet("x", Start.AddSeconds(7.5), out var thisLap));
        Assert.Equal(4360, lastLap, precision: 6);
        Assert.Equal(120, thisLap, precision: 6);
    }

    [Fact]
    public void FitsEveryComponentOfAVector()
    {
        var smoother = Smoother();
        // A car going round a circle of radius 100, sampled every quarter second
        for (var i = 0; i <= 12; i++)
        {
            var angle = i * 0.1;
            smoother.Add(
                "car",
                Start.AddSeconds(i * 0.25),
                [100 * Math.Cos(angle), 100 * Math.Sin(angle)]
            );
        }

        Span<double> point = stackalloc double[2];
        Assert.True(smoother.TryGet("car", Start.AddSeconds(1.375), point));
        // Halfway between samples on the arc, not on the chord inside it
        var radius = Math.Sqrt((point[0] * point[0]) + (point[1] * point[1]));
        Assert.Equal(100, radius, precision: 1);
    }

    [Fact]
    public void HeldValuesStepRatherThanInterpolate()
    {
        var smoother = Smoother();
        smoother.Add("gear", Start, 3);
        smoother.Add("gear", Start.AddSeconds(1), 4);

        Span<double> gear = stackalloc double[1];
        Assert.True(smoother.TryGetHeld("gear", Start.AddSeconds(0.9), gear));
        Assert.Equal(3, gear[0]);
        Assert.True(smoother.TryGetHeld("gear", Start.AddSeconds(1), gear));
        Assert.Equal(4, gear[0]);
    }

    [Fact]
    public void FollowedValuesGlideBetweenSteps()
    {
        var glide = LiveSignals.Glide(TimeSpan.FromSeconds(1));
        glide.Follow("lap", Start, 80);
        Assert.True(glide.TryGet("lap", Start.AddSeconds(5), out var settled));
        Assert.Equal(80, settled);

        // The lap time changes: the value eases over the next second instead of jumping
        glide.Follow("lap", Start.AddSeconds(5), 82);
        Assert.True(glide.TryGet("lap", Start.AddSeconds(5), out var start));
        Assert.True(glide.TryGet("lap", Start.AddSeconds(5.5), out var halfway));
        Assert.True(glide.TryGet("lap", Start.AddSeconds(6), out var end));
        Assert.Equal(80, start, precision: 6);
        Assert.Equal(81, halfway, precision: 6);
        Assert.Equal(82, end, precision: 6);
    }

    [Fact]
    public void FollowingAnUnchangedValueAddsNothing()
    {
        var glide = LiveSignals.Glide(TimeSpan.FromSeconds(1));
        glide.Follow("lap", Start, 80);
        glide.TryGet("lap", Start.AddSeconds(0.5), out _);
        glide.Follow("lap", Start.AddSeconds(0.5), 80);

        // Still settled, rather than easing from itself to itself from a new start; a new value
        // eases from the moment last shown
        glide.TryGet("lap", Start.AddSeconds(0.6), out _);
        glide.Follow("lap", Start.AddSeconds(0.6), 90);
        Assert.True(glide.TryGet("lap", Start.AddSeconds(1.1), out var halfway));
        Assert.Equal(85, halfway, precision: 6);
    }

    [Fact]
    public void ShownValueNeverJumpsWhenSamplesArrive()
    {
        // Gaps update about every 4 seconds; the value is shown every 66ms, 1.5s behind
        var smoother = new LiveSignals(TimingSmoother.Options);
        var random = new Random(1);
        var gap = 3.0;
        var nextSample = Start;
        double? previous = null;
        var largestStep = 0.0;

        for (var now = Start; now < Start.AddSeconds(120); now = now.AddMilliseconds(66))
        {
            if (now >= nextSample)
            {
                // A gap closing at ~0.1s per second, with timing noise
                gap -= 0.4 + (random.NextDouble() * 0.2 - 0.1);
                smoother.Add("x", now, gap);
                nextSample = now.AddSeconds(3 + (random.NextDouble() * 3));
            }

            if (smoother.TryGet("x", now.AddSeconds(-1.5), out var shown))
            {
                if (previous is not null)
                    largestStep = Math.Max(largestStep, Math.Abs(shown - previous.Value));
                previous = shown;
            }
        }

        // The value changes at ~0.1s per second, so ~0.007 per frame; allow some easing
        Assert.True(largestStep < 0.05, $"Largest step between frames was {largestStep:0.000}s");
    }

    [Fact]
    public void StartsAgainWhenTheClockJumpsBack()
    {
        var smoother = Smoother();
        // A sample far in the future, e.g. processed before a replay set its clock
        smoother.Add("x", Start.AddDays(1), 20);
        for (var i = 0; i <= 5; i++)
            smoother.Add("x", Start.AddSeconds(i), 7 + (i * 0.1));

        Assert.True(smoother.TryGet("x", Start.AddSeconds(5), out var value));
        Assert.Equal(7.5, value, precision: 3);
    }

    [Fact]
    public void SingleSampleIsHeld()
    {
        var smoother = Smoother();
        smoother.Add("x", Start, 3.2);

        Assert.True(smoother.TryGet("x", Start.AddSeconds(4), out var value));
        Assert.Equal(3.2, value);
        Assert.False(smoother.TryGet("missing", Start, out _));
    }
}
