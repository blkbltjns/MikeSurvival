using System;
using System.Collections.Generic;
using MikeSurvival.Model;

namespace MikeSurvival.GpuCompute;

/// <summary>
/// Immutable weather settings and worker-ordered input events. Minute zero
/// has a separate initialization epoch, even if weather changes before the first tick.
/// </summary>
public sealed class WatershedRoutingHistory
{
    private readonly record struct Interval(long Start, int Day, double Hour, RockiesWeatherModel Weather);
    private readonly Interval[] _intervals;
    private readonly int _seed;
    internal sealed record ActionAt(long Minute, WaterColumnInput[] Inputs);
    internal readonly List<ActionAt> Actions;

    public int EpochDay => _intervals[0].Day;
    public double EpochHour => _intervals[0].Hour;
    public RockiesWeatherModel EpochWeather => _intervals[0].Weather;

    public WatershedRoutingHistory(int seed, int day, double hour, RockiesWeatherOverride setting)
    {
        _seed = seed;
        Actions = new();
        _intervals = [Create(0, day, hour, setting)];
    }

    private WatershedRoutingHistory(int seed, Interval[] intervals, List<ActionAt> actions)
        => (_seed, _intervals, Actions) = (seed, intervals, actions);

    /// <summary>After draining the worker, keep explicit solid displacements when resetting
    /// the season on the same world. No water stores carry over to a new weather epoch.</summary>
    public WatershedRoutingHistory WithCalendarReset(int day, double hour, RockiesWeatherOverride setting)
    {
        var next = new WatershedRoutingHistory(_seed, day, hour, setting);
        foreach (var action in Actions)
            if (action.Inputs[0].Kind is WaterInputKind.Earth or WaterInputKind.Obstacle)
                next.Actions.Add(new(0, action.Inputs));
        return next;
    }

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
        return new(_seed, [.. _intervals.AsSpan(0, keep), Create(minute, day, hour, setting)], Actions);
    }

    public RockiesWeatherModel At(long minute)
    {
        for (int i = _intervals.Length - 1; i >= 0; i--)
            if (_intervals[i].Start <= minute) return _intervals[i].Weather;
        throw new ArgumentOutOfRangeException(nameof(minute));
    }

    /// <summary>Run on the routing worker. Pause only at completed minute boundaries.</summary>
    public bool ReplayTo(GpuWatershedCompute gpu, UnifiedSubBasinId id, long end, Func<bool> superseded)
        => ReplayTo(gpu,id,end,superseded,out _);

    public bool ReplayTo(GpuWatershedCompute gpu, UnifiedSubBasinId id, long end, Func<bool> superseded,
        out WaterColumnInput? missing)
    {
        missing = null;
        long first = gpu.GetCanonicalMinute(id);
        if (first < 0 || first > end)
            throw new InvalidOperationException($"Cannot replay {id} from minute {first} to {end}.");
        if (superseded()) return false;
        missing = gpu.BindHistory(id, this);
        if (missing.HasValue) return false;
        for (long minute = first; minute < end; ++minute)
        {
            if (superseded()) return false;
            gpu.AdvanceCanonicalMinutes(1, At(minute), WorldTimeSeconds.Seconds(minute * 60.0), basinId: id);
        }
        return !superseded();
    }
}
