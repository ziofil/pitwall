using System.Collections.Concurrent;

namespace Pitwall.Data;

/// <summary>How one kind of live value is smoothed. See <see cref="LiveSignals"/>.</summary>
public sealed record LiveSignalOptions
{
    /// <summary>How many samples, those nearest the moment read, the curve is fitted through.</summary>
    public int Points { get; init; } = 6;

    /// <summary>
    /// The highest power of the fitted polynomial: 0 holds, 1 is a straight line, 2 a parabola.
    /// Fewer samples than four fit a line at most, as a parabola through three would overshoot.
    /// </summary>
    public int Degree { get; init; } = 2;

    /// <summary>Samples older than this, relative to the newest one, are dropped.</summary>
    public TimeSpan Window { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>The most samples kept per signal.</summary>
    public int Capacity { get; init; } = 32;

    /// <summary>
    /// How far past the newest sample the value keeps following its trend (in a straight line, as
    /// a parabola runs away). Beyond that it holds, so a stalled feed doesn't drift off.
    /// </summary>
    public TimeSpan MaxExtrapolation { get; init; } = TimeSpan.Zero;

    /// <summary>
    /// A sample this far from the one before (in any component) is a real jump, such as a pit
    /// stop, and shows as one rather than being smeared across the curve.
    /// </summary>
    public double Discontinuity { get; init; } = double.PositiveInfinity;

    /// <summary>
    /// How long the value takes to ease from the curve it was on to the one a new sample gives.
    /// Zero for signals read well behind their newest sample, where new samples rarely change
    /// the curve at the moment shown.
    /// </summary>
    public TimeSpan Blend { get; init; } = TimeSpan.Zero;
}

/// <summary>
/// Pitwall's one way of turning the feed's bursts of updates into values that can be drawn at
/// any moment, so every page moves smoothly at a high frame rate. Each signal (keyed by name,
/// e.g. a car's gap or position) is a series of timed samples of one or more numbers; reading it
/// at a moment fits a low-order polynomial by least squares through the samples nearest that
/// moment and evaluates it there.
/// <list type="bullet">
/// <item>Read between samples, the value is interpolated, which is why pages draw slightly behind
/// the newest data (see <see cref="RenderCursor"/>).</item>
/// <item>Read past the newest sample, it follows the trend for at most
/// <see cref="LiveSignalOptions.MaxExtrapolation"/>, then holds.</item>
/// <item>A real discontinuity (<see cref="LiveSignalOptions.Discontinuity"/>, or one marked when
/// adding) starts a new segment: curves never span one, so the jump shows at the moment it
/// happened.</item>
/// <item>When a new sample changes the curve at the moment being shown, the value eases on to the
/// new curve over <see cref="LiveSignalOptions.Blend"/>, so it never jumps because data came
/// in.</item>
/// </list>
/// Values computed from other data, which change in steps (a lap time, a pit loss), glide between
/// them through <see cref="Follow"/>: a single-sample signal whose blend is the glide.
/// <para>Thread-safe: the feed adds samples while the render loop reads them.</para>
/// </summary>
public sealed class LiveSignals(LiveSignalOptions options)
{
    /// <summary>For values that glide from one step to the next over <paramref name="glide"/>.</summary>
    public static LiveSignals Glide(TimeSpan glide, double jump = double.PositiveInfinity) =>
        new(
            new LiveSignalOptions
            {
                Points = 1,
                Degree = 0,
                Capacity = 2,
                Window = TimeSpan.FromDays(1),
                Discontinuity = jump,
                Blend = glide,
            }
        );

    private readonly record struct Sample(DateTimeOffset Time, double[] Value, int Segment);

    /// <summary>
    /// The samples as they were after one was added, easing in from the version before. Mutable
    /// only to drop a finished blend's older version, under the series' lock.
    /// </summary>
    private sealed class Version(Sample[] samples, Version? previous, DateTimeOffset blendStart)
    {
        public readonly Sample[] Samples = samples;
        public Version? Previous = previous;
        public readonly DateTimeOffset BlendStart = blendStart;
    }

    private sealed class Series(int dimension)
    {
        public readonly int Dimension = dimension;
        public readonly List<Sample> Samples = [];
        public Version? Current;
        public int Segment;

        // The latest moment this signal was read at, which is where a blend starts from
        public DateTimeOffset LastShown = DateTimeOffset.MinValue;
    }

    private readonly ConcurrentDictionary<string, Series> _series = new();

    public LiveSignalOptions Options => options;

    /// <inheritdoc cref="Add(string, DateTimeOffset, ReadOnlySpan{double}, bool)"/>
    public void Add(string key, DateTimeOffset time, double value, bool discontinuity = false) =>
        Add(key, time, [value], discontinuity);

    /// <summary>Adds a sample to the signal.</summary>
    /// <param name="discontinuity">
    /// The value jumps here, e.g. a lap distance starting again from zero: start a new segment
    /// whatever <see cref="LiveSignalOptions.Discontinuity"/> says.
    /// </param>
    public void Add(
        string key,
        DateTimeOffset time,
        ReadOnlySpan<double> value,
        bool discontinuity = false
    )
    {
        var dimension = value.Length;
        var series = _series.GetOrAdd(key, _ => new Series(dimension));
        if (series.Dimension != dimension)
        {
            series = new Series(dimension);
            _series[key] = series;
        }

        lock (series)
        {
            var samples = series.Samples;
            if (samples.Count > 0 && time < samples[^1].Time)
            {
                // The clock jumped back (the delay was increased, or a replay restarted), so the
                // samples so far belong to a different timeline: start again. Ignoring the new
                // sample instead would freeze the value until the clock caught up.
                samples.Clear();
                series.Current = null;
                series.LastShown = DateTimeOffset.MinValue;
            }
            else if (samples.Count > 0 && time == samples[^1].Time)
            {
                // A second value for the same moment replaces the first, keeping its segment
                var replaced = samples[^1];
                samples.RemoveAt(samples.Count - 1);
                discontinuity |= samples.Count > 0 && samples[^1].Segment != replaced.Segment;
            }

            var jump =
                samples.Count > 0
                && (discontinuity || Distance(samples[^1].Value, value) > options.Discontinuity);
            if (jump)
                series.Segment++;

            samples.Add(new Sample(time, value.ToArray(), series.Segment));
            var oldest = time - options.Window;
            if (samples[0].Time < oldest)
                samples.RemoveAll(x => x.Time < oldest);
            if (samples.Count > options.Capacity)
                samples.RemoveRange(0, samples.Count - options.Capacity);

            // Blend from whatever was being shown, from the moment it was last shown, unless this
            // is a jump to show as-is. If it hasn't been shown lately, nothing would be seen to
            // jump, so the new curve applies straight away.
            Version? previous = null;
            var shown = series.LastShown > oldest;
            var blendStart = shown ? series.LastShown : time;
            if (options.Blend > TimeSpan.Zero && !jump && shown && series.Current is { } current)
            {
                previous = current;
                // Versions whose blend has finished by now no longer need the ones before them
                for (var version = current; version is not null; version = version.Previous)
                {
                    if (blendStart >= version.BlendStart + options.Blend)
                    {
                        version.Previous = null;
                        break;
                    }
                }
            }
            series.Current = new Version([.. samples], previous, blendStart);
        }
    }

    /// <summary>
    /// Adds the value if it differs from the newest sample: for values computed from other data,
    /// which only change in steps, so the value glides from one step to the next.
    /// </summary>
    public void Follow(string key, DateTimeOffset time, double value)
    {
        if (_series.TryGetValue(key, out var series))
        {
            lock (series)
            {
                if (series.Samples.Count > 0 && series.Samples[^1].Value[0] == value)
                    return;
            }
        }
        Add(key, time, value);
    }

    /// <summary>Forgets the signal, e.g. when the value stops being meaningful.</summary>
    public void Reset(string key) => _series.TryRemove(key, out _);

    /// <summary>Forgets every signal.</summary>
    public void Clear() => _series.Clear();

    /// <inheritdoc cref="TryGet(string, DateTimeOffset, Span{double})"/>
    public bool TryGet(string key, DateTimeOffset at, out double value)
    {
        Span<double> result = stackalloc double[1];
        var found = TryGet(key, at, result);
        value = result[0];
        return found;
    }

    /// <summary>The smoothed value of the signal at the given moment, if there is any data.</summary>
    /// <param name="value">Receives the value, one number per component.</param>
    public bool TryGet(string key, DateTimeOffset at, Span<double> value)
    {
        if (!_series.TryGetValue(key, out var series) || value.Length < series.Dimension)
            return false;
        lock (series)
        {
            if (series.Current is null)
                return false;
            if (at > series.LastShown)
                series.LastShown = at;
            Evaluate(series.Current, at, value);
            return true;
        }
    }

    /// <summary>
    /// The value as last sampled at or before the given moment, unsmoothed: for values that
    /// change in steps and mustn't be drawn between them, like a gear.
    /// </summary>
    public bool TryGetHeld(string key, DateTimeOffset at, Span<double> value)
    {
        if (!_series.TryGetValue(key, out var series) || value.Length < series.Dimension)
            return false;
        lock (series)
        {
            if (series.Current is not { Samples.Length: > 0 } current)
                return false;
            current.Samples[Math.Max(0, LastAtOrBefore(current.Samples, at))].Value.CopyTo(value);
            return true;
        }
    }

    private void Evaluate(Version version, DateTimeOffset at, Span<double> value)
    {
        Estimate(version.Samples, at, value);
        if (version.Previous is null)
            return;

        var progress = (at - version.BlendStart) / options.Blend;
        if (progress >= 1)
            return;
        if (progress <= 0)
        {
            Evaluate(version.Previous, at, value);
            return;
        }

        // Smoothstep, so the value eases from the old curve on to the new one
        var weight = progress * progress * (3 - (2 * progress));
        Span<double> old = stackalloc double[value.Length];
        Evaluate(version.Previous, at, old);
        for (var i = 0; i < value.Length; i++)
            value[i] = old[i] + ((value[i] - old[i]) * weight);
    }

    /// <summary>
    /// The curve through the samples nearest <paramref name="at"/> in its segment, evaluated there.
    /// </summary>
    /// <remarks>
    /// A moving least-squares fit: the samples are weighted by how near they are, the weight
    /// falling smoothly to nothing at the first sample beyond the <see cref="LiveSignalOptions.Points"/>
    /// nearest. As the moment moves on, samples join and leave the fit with no weight, so the
    /// value moves continuously. (Fitting the nearest few with equal weights would jump each
    /// time the nearest few changed.)
    /// </remarks>
    private void Estimate(Sample[] samples, DateTimeOffset at, Span<double> value)
    {
        // Before the first sample, the curve as it starts
        var index = LastAtOrBefore(samples, at);
        if (index < 0)
            (at, index) = (samples[0].Time, 0);

        // The segment shown is the one under way at that moment
        var segment = samples[index].Segment;
        var (low, high) = (index, index + 1);
        while (low > 0 && samples[low - 1].Segment == segment)
            low--;
        while (high < samples.Length && samples[high].Segment == segment)
            high++;
        var span = samples.AsSpan(low, high - low);
        if (span.Length == 1)
        {
            span[0].Value.CopyTo(value);
            return;
        }

        // Past the segment's newest sample, carry on from the curve there in a straight line
        var newest = span[^1].Time;
        var beyond =
            at > newest
                ? Math.Min((at - newest).TotalSeconds, options.MaxExtrapolation.TotalSeconds)
                : 0;
        var origin = at > newest ? newest : at;

        // How far each sample is from the moment, and how far the fit reaches: to the first
        // sample beyond the nearest few, or a little past the furthest if there aren't more
        Span<double> distances = stackalloc double[span.Length];
        for (var i = 0; i < span.Length; i++)
            distances[i] = Math.Abs((span[i].Time - origin).TotalSeconds);
        Span<double> sorted = stackalloc double[span.Length];
        distances.CopyTo(sorted);
        sorted.Sort();
        var reach =
            span.Length > options.Points ? sorted[options.Points] : (sorted[^1] * 1.5) + 1e-3;
        if (reach <= 0)
        {
            span[^1].Value.CopyTo(value);
            return;
        }

        // Tricube weights: near 1 close by, easing to 0 at the reach
        Span<double> weights = stackalloc double[span.Length];
        var weighted = 0;
        for (var i = 0; i < span.Length; i++)
        {
            var u = distances[i] / reach;
            weights[i] = u >= 1 ? 0 : Math.Pow(1 - (u * u * u), 3);
            if (weights[i] > 0)
                weighted++;
        }

        var degree =
            weighted <= 1 ? 0
            : weighted < 4 ? Math.Min(1, options.Degree)
            : Math.Min(options.Degree, weighted - 1);

        // Times are in seconds from the moment, so the curve's value there is its constant term
        // and its slope the next
        var coefficients = Fit(span, weights, origin, degree, value.Length);
        for (var component = 0; component < value.Length; component++)
        {
            var c = coefficients[component];
            value[component] = c[0] + ((c.Length > 1 ? c[1] : 0) * beyond);
        }
    }

    /// <summary>The index of the newest sample at or before the moment, or -1 if there's none.</summary>
    private static int LastAtOrBefore(Sample[] samples, DateTimeOffset at)
    {
        var (low, high) = (0, samples.Length - 1);
        var found = -1;
        while (low <= high)
        {
            var middle = (low + high) / 2;
            if (samples[middle].Time <= at)
                (found, low) = (middle, middle + 1);
            else
                high = middle - 1;
        }
        return found;
    }

    /// <summary>
    /// A weighted least-squares polynomial per component through the samples, coefficients lowest
    /// power first, falling back to a lower degree if the samples can't determine this one.
    /// </summary>
    private static double[][] Fit(
        ReadOnlySpan<Sample> samples,
        ReadOnlySpan<double> weights,
        DateTimeOffset origin,
        int degree,
        int dimension
    )
    {
        for (; degree > 0; degree--)
        {
            if (Solve(samples, weights, origin, degree, dimension) is { } solved)
                return solved;
        }

        // Degree zero: the weighted mean
        var mean = new double[dimension][];
        var total = 0.0;
        foreach (var weight in weights)
            total += weight;
        for (var component = 0; component < dimension; component++)
        {
            var sum = 0.0;
            for (var i = 0; i < samples.Length; i++)
                sum += weights[i] * samples[i].Value[component];
            mean[component] = [sum / total];
        }
        return mean;
    }

    /// <summary>
    /// The weighted normal equations for every component at once, solved by Gaussian elimination,
    /// or <c>null</c> if they're singular.
    /// </summary>
    private static double[][]? Solve(
        ReadOnlySpan<Sample> samples,
        ReadOnlySpan<double> weights,
        DateTimeOffset origin,
        int degree,
        int dimension
    )
    {
        var size = degree + 1;
        var columns = size + dimension;
        var matrix = new double[size, columns];
        Span<double> powers = stackalloc double[(2 * degree) + 1];
        for (var sample = 0; sample < samples.Length; sample++)
        {
            var weight = weights[sample];
            if (weight <= 0)
                continue;
            var x = (samples[sample].Time - origin).TotalSeconds;
            powers[0] = weight;
            for (var i = 1; i < powers.Length; i++)
                powers[i] = powers[i - 1] * x;
            for (var row = 0; row < size; row++)
            {
                for (var column = 0; column < size; column++)
                    matrix[row, column] += powers[row + column];
                for (var component = 0; component < dimension; component++)
                    matrix[row, size + component] += powers[row] * samples[sample].Value[component];
            }
        }

        for (var pivot = 0; pivot < size; pivot++)
        {
            var best = pivot;
            for (var row = pivot + 1; row < size; row++)
            {
                if (Math.Abs(matrix[row, pivot]) > Math.Abs(matrix[best, pivot]))
                    best = row;
            }
            if (Math.Abs(matrix[best, pivot]) < 1e-12)
                return null;
            if (best != pivot)
            {
                for (var column = 0; column < columns; column++)
                    (matrix[pivot, column], matrix[best, column]) = (
                        matrix[best, column],
                        matrix[pivot, column]
                    );
            }
            for (var row = 0; row < size; row++)
            {
                if (row == pivot)
                    continue;
                var factor = matrix[row, pivot] / matrix[pivot, pivot];
                for (var column = pivot; column < columns; column++)
                    matrix[row, column] -= factor * matrix[pivot, column];
            }
        }

        var coefficients = new double[dimension][];
        for (var component = 0; component < dimension; component++)
        {
            coefficients[component] = new double[size];
            for (var i = 0; i < size; i++)
                coefficients[component][i] = matrix[i, size + component] / matrix[i, i];
        }
        return coefficients;
    }

    private static double Distance(double[] a, ReadOnlySpan<double> b)
    {
        var largest = 0.0;
        for (var i = 0; i < a.Length; i++)
            largest = Math.Max(largest, Math.Abs(a[i] - b[i]));
        return largest;
    }
}
