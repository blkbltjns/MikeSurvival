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
    private const double HoursPerYear = 365.0 * 24.0;
    private const double CalendarOriginToleranceHours = 1e-7;

    private readonly record struct WeatherInterval(
        long StartMinute,
        int DayOfYear,
        double HourOfDay,
        RockiesWeatherModel Weather);

    private readonly WeatherInterval _epoch;
    private readonly WeatherInterval[] _weatherChanges;
    private readonly int _seed;

    internal sealed record ActionAt(long MinuteIndex, WaterColumnInput[] Inputs);
    internal readonly List<ActionAt> Actions;

    public int EpochDayOfYear => _epoch.DayOfYear;
    public double EpochHourOfDay => _epoch.HourOfDay;
    public RockiesWeatherModel EpochWeather => _epoch.Weather;

    public WatershedRoutingHistory(int seed, int dayOfYear, double hourOfDay, RockiesWeatherOverride setting)
    {
        ValidateCalendarOrigin(dayOfYear, hourOfDay);
        _seed = seed;
        Actions = new List<ActionAt>();
        _epoch = CreateInterval(0L, dayOfYear, hourOfDay, setting);
        _weatherChanges = Array.Empty<WeatherInterval>();
    }

    private WatershedRoutingHistory(
        int seed,
        WeatherInterval epoch,
        WeatherInterval[] weatherChanges,
        List<ActionAt> actions)
    {
        _seed = seed;
        _epoch = epoch;
        _weatherChanges = weatherChanges;
        Actions = actions;
    }

    /// <summary>After draining the worker, keep explicit solid displacements when resetting
    /// the season on the same world. No water stores carry over to a new weather epoch.</summary>
    public WatershedRoutingHistory WithCalendarReset(int dayOfYear, double hourOfDay, RockiesWeatherOverride setting)
    {
        var next = new WatershedRoutingHistory(_seed, dayOfYear, hourOfDay, setting);
        foreach (ActionAt action in Actions)
        {
            List<WaterColumnInput>? solids = null;
            for (int i = 0; i < action.Inputs.Length; i++)
            {
                WaterColumnInput input = action.Inputs[i];
                if (input.Kind is WaterInputKind.Earth or WaterInputKind.Obstacle)
                {
                    solids ??= new List<WaterColumnInput>(action.Inputs.Length);
                    solids.Add(input);
                }
            }
            if (solids != null)
                next.Actions.Add(new ActionAt(0L, solids.ToArray()));
        }
        return next;
    }

    private WeatherInterval CreateInterval(long startMinute, int dayOfYear, double hourOfDay, RockiesWeatherOverride setting) =>
        new(
            startMinute,
            dayOfYear,
            hourOfDay,
            new RockiesWeatherModel(
                _seed,
                startDayOfYear: Fraction.Of(dayOfYear),
                startHourOfDay: HourOfDay.Hours(hourOfDay))
            {
                Override = setting
            });

    private static void ValidateCalendarOrigin(int dayOfYear, double hourOfDay)
    {
        if (dayOfYear is < 1 or > 365)
            throw new ArgumentOutOfRangeException(nameof(dayOfYear), dayOfYear, "Day of year must lie in [1, 365].");
        if (!double.IsFinite(hourOfDay) || hourOfDay < 0.0 || hourOfDay >= 24.0)
            throw new ArgumentOutOfRangeException(nameof(hourOfDay), hourOfDay, "Hour of day must be finite and in [0, 24).");
    }

    private static bool IsSameCalendarOrigin(int dayA, double hourA, int dayB, double hourB)
    {
        double totalHoursA = (dayA - 1) * 24.0 + hourA;
        double totalHoursB = (dayB - 1) * 24.0 + hourB;
        double diffHours = Math.Abs(totalHoursA - totalHoursB) % HoursPerYear;
        if (diffHours > 0.5 * HoursPerYear)
            diffHours = HoursPerYear - diffHours;
        return diffHours < CalendarOriginToleranceHours;
    }

    public WatershedRoutingHistory WithWeather(long startMinute, int dayOfYear, double hourOfDay, RockiesWeatherOverride setting)
    {
        ValidateCalendarOrigin(dayOfYear, hourOfDay);
        WeatherInterval last = _weatherChanges.Length > 0 ? _weatherChanges[^1] : _epoch;
        if (startMinute < last.StartMinute)
            throw new ArgumentOutOfRangeException(nameof(startMinute));

        // Coalesce identical origins across midnight and Day 365 / Day 1 floating-point roundoff.
        if (IsSameCalendarOrigin(last.DayOfYear, last.HourOfDay, dayOfYear, hourOfDay)
            && last.Weather.Override == setting)
        {
            return this;
        }

        WeatherInterval nextInterval = CreateInterval(startMinute, dayOfYear, hourOfDay, setting);
        int keepCount = _weatherChanges.Length > 0 && _weatherChanges[^1].StartMinute == startMinute
            ? _weatherChanges.Length - 1
            : _weatherChanges.Length;
        var updated = new WeatherInterval[keepCount + 1];
        if (keepCount > 0)
            Array.Copy(_weatherChanges, updated, keepCount);
        updated[keepCount] = nextInterval;
        return new WatershedRoutingHistory(_seed, _epoch, updated, Actions);
    }

    public RockiesWeatherModel At(long minuteIndex)
    {
        if (minuteIndex < 0L)
            throw new ArgumentOutOfRangeException(nameof(minuteIndex));
        for (int i = _weatherChanges.Length - 1; i >= 0; i--)
        {
            if (_weatherChanges[i].StartMinute <= minuteIndex)
                return _weatherChanges[i].Weather;
        }
        return _epoch.Weather;
    }

    /// <summary>Run on the routing worker. Pause only at completed minute boundaries.</summary>
    public bool ReplayTo(GpuWatershedCompute gpu, UnifiedSubBasinId id, long endMinute, Func<bool> superseded)
        => ReplayTo(gpu, id, endMinute, superseded, out _);

    public bool ReplayTo(
        GpuWatershedCompute gpu,
        UnifiedSubBasinId id,
        long endMinute,
        Func<bool> superseded,
        out WaterColumnInput? missing)
        => gpu.ReplayMinutesOnWorker(id, this, endMinute, superseded, out missing);
}
