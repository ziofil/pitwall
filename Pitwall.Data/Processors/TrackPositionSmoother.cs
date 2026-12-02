using System.Collections.Concurrent;
using EntryStatus = Pitwall.Data.PositionDataPoint.PositionData.Entry.DriverStatus;

namespace Pitwall.Data;

/// <summary>
/// Smooths driver-tracker dots: each car is drawn a moment behind the newest sample (see
/// <see cref="RenderCursor"/>), at a curve fitted through its nearest samples in x and y (as
/// <see cref="LiveSignals"/>), so it glides between the feed's bursty updates rather than
/// teleporting, and follows corners rather than cutting them. Consumes the same Position feed as
/// <see cref="PositionDataProcessor"/>.
/// </summary>
public sealed class TrackPositionSmoother(IDateTimeProvider dateTimeProvider)
    : IProcessor<PositionDataPoint>
{
    // Render this far behind the newest sample so the fit sits between real samples; must exceed
    // the feed's typical update gap (~1s).
    private static readonly TimeSpan RenderDelay = TimeSpan.FromSeconds(1.5);

    // Largest lag the cursor tolerates before resyncing with a forward jump, e.g. after a long
    // feed gap.
    private static readonly TimeSpan MaxLag = TimeSpan.FromSeconds(3);

    // Samples come a quarter of a second or so apart, so a parabola through seven of them spans
    // a corner; past the newest, a car keeps going only briefly, as the feed should catch up.
    // The fit reaches far enough ahead that a new batch of samples nudges it, so ease into that.
    public static readonly LiveSignalOptions Options = new()
    {
        Points = 7,
        Degree = 2,
        Window = TimeSpan.FromSeconds(10),
        Capacity = 32,
        MaxExtrapolation = TimeSpan.FromSeconds(0.5),
        Blend = TimeSpan.FromSeconds(0.3),
    };

    private readonly LiveSignals _positions = new(Options);
    private readonly ConcurrentDictionary<string, bool> _offTrack = new();
    private readonly RenderCursor _cursor = new(dateTimeProvider, RenderDelay, MaxLag);

    public PositionDataPoint Latest { get; private set; } = new();

    public void Process(PositionDataPoint data)
    {
        Latest = data;
        foreach (var batch in data.Position)
        {
            foreach (var (driverNumber, entry) in batch.Entries)
            {
                if (!entry.X.HasValue || !entry.Y.HasValue)
                    continue;

                // Off-track samples (pit lane, gravel) aren't drawn; forget the car's path so a
                // return to track doesn't smooth a streak across the excursion.
                var offTrack = entry.Status == EntryStatus.OffTrack;
                _offTrack[driverNumber] = offTrack;
                if (offTrack)
                    _positions.Reset(driverNumber);
                else
                    _positions.Add(driverNumber, batch.Timestamp, [entry.X.Value, entry.Y.Value]);
            }
        }

        if (data.Position.Count > 0)
            _cursor.Observe(data.Position.Max(x => x.Timestamp));
    }

    public bool TryGetSmoothed(string driverNumber, out (double x, double y) point)
    {
        point = default;
        if (_offTrack.GetValueOrDefault(driverNumber) || _cursor.Advance() is not { } at)
            return false;

        Span<double> value = stackalloc double[2];
        if (!_positions.TryGet(driverNumber, at, value))
            return false;
        point = (value[0], value[1]);
        return true;
    }
}
