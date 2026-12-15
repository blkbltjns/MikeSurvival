using System;
using MikeSurvival.Model;

namespace MikeSurvival.GpuCompute;

/// <summary>
/// Immutable record of the weather settings used by the live worker. Minute zero
/// has a separate initialization epoch, even if weather changes before the first tick.
/// </summary>
public sealed class WatershedRoutingHistory
{
    private readonly record struct Interval(long Start, int Day, double Hour, RockiesWeatherModel Weather);
    private readonly Interval[] _intervals;
    private readonly int _seed;

    public int EpochDay => _intervals[0].Day;
    public double EpochHour => _intervals[0].Hour;
    public RockiesWeatherModel EpochWeather => _intervals[0].Weather;

    public WatershedRoutingHistory(int seed, int day, double hour, RockiesWeatherOverride setting)
    {
        _seed = seed;
        _intervals = [Create(0, day, hour, setting)];
    }

    private WatershedRoutingHistory(int seed, Interval[] intervals) => (_seed, _intervals) = (seed, intervals);

    private Interval Create(long minute, int day, double hour, RockiesWeatherOverride setting) =>
        new(minute, day, hour, new RockiesWeatherModel(_seed, startDayOfYear: Fraction.Of(day),
            startHourOfDay: HourOfDay.Hours(hour)) { Override = setting });

    public WatershedRoutingHistory WithWeather(long minute, int day, double hour, RockiesWeatherOverride setting)
    {
        var last = _intervals[^1];
        if (minute < last.Start) throw new ArgumentOutOfRangeException(nameof(minute));
        // Allow roundoff in recovering the calendar origin from an elapsed time.
        if (last.Day == day && Math.Abs(last.Hour - hour) < 1e-7 && last.Weather.Override == setting)
            return this;
        int keep = last.Start == minute && _intervals.Length > 1 ? _intervals.Length - 1 : _intervals.Length;
        return new(_seed, [.. _intervals.AsSpan(0, keep), Create(minute, day, hour, setting)]);
    }

    public RockiesWeatherModel At(long minute)
    {
        for (int i = _intervals.Length - 1; i >= 0; i--)
            if (_intervals[i].Start <= minute) return _intervals[i].Weather;
        throw new ArgumentOutOfRangeException(nameof(minute));
    }

    /// <summary>Run on the routing worker. Pause only at completed minute boundaries.</summary>
    public bool ReplayTo(GpuWatershedCompute gpu, UnifiedSubBasinId id, long end, Func<bool> superseded)
    {
        long first = gpu.GetCanonicalMinute(id);
        if (first < 0 || first > end)
            throw new InvalidOperationException($"Cannot replay {id} from minute {first} to {end}.");
        for (long minute = first; minute < end; ++minute)
        {
            if (superseded()) return false;
            gpu.AdvanceCanonicalMinutes(1, At(minute), WorldTimeSeconds.Seconds(minute * 60.0), basinId: id);
        }
        return !superseded();
    }
}
