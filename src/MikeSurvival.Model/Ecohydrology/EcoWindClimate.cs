using System;
using System.Collections.Concurrent;

namespace MikeSurvival.Model;

/// <summary>Observer-independent reference-year wind loading for stand spin-up.</summary>
internal sealed class EcoWindClimate
{
    private sealed class CacheGeneration
    {
        internal readonly RockiesWeatherModel Weather;
        internal readonly int ResetRevision;
        internal readonly ConcurrentDictionary<(int X, int Z), Rose> Roses = new();

        internal CacheGeneration(RockiesWeatherModel weather, int resetRevision)
        {
            Weather = weather;
            ResetRevision = resetRevision;
        }
    }

    private readonly object _refreshLock = new();
    private readonly Lazy<RockiesWeatherModel> _defaultWeather;
    private volatile CacheGeneration? _generation;

    internal EcoWindClimate(int seed) => _defaultWeather = new(() => new RockiesWeatherModel(seed));

    internal EcoWindClimate(Func<RockiesWeatherModel> weatherProvider) =>
        _defaultWeather = new(weatherProvider ?? throw new ArgumentNullException(nameof(weatherProvider)));

    /// <summary>
    /// Synchronizes cached wind roses with <paramref name="weather"/>, replacing the active
    /// generation cache atomically whenever the active weather instance changes or its
    /// <see cref="RockiesWeatherModel.ResetRevision"/> advances.
    /// </summary>
    internal void EnsureFresh(RockiesWeatherModel weather)
    {
        if (weather is null)
            throw new ArgumentNullException(nameof(weather));

        _ = GetOrRefreshGeneration(weather);
    }

    private CacheGeneration GetOrRefreshGeneration(RockiesWeatherModel weather)
    {
        int revision = weather.ResetRevision;
        CacheGeneration? current = _generation;
        if (current is not null && ReferenceEquals(weather, current.Weather) && revision == current.ResetRevision)
            return current;

        lock (_refreshLock)
        {
            revision = weather.ResetRevision;
            current = _generation;
            if (current is not null && ReferenceEquals(weather, current.Weather) && revision == current.ResetRevision)
                return current;

            var next = new CacheGeneration(weather, revision);
            _generation = next;
            return next;
        }
    }

    internal Rose At(Meter xMeters, Meter zMeters)
    {
        CacheGeneration? current = _generation;
        RockiesWeatherModel weather = current?.Weather ?? _defaultWeather.Value;
        CacheGeneration gen = GetOrRefreshGeneration(weather);
        var key = (WorldGrid.WorldToCoord(WorldGridLevel.L6, xMeters), WorldGrid.WorldToCoord(WorldGridLevel.L6, zMeters));
        return gen.Roses.GetOrAdd(key, static (k, w) => Build(k, w), gen.Weather);
    }

    private static Rose Build((int X, int Z) key, RockiesWeatherModel weather) => new(
        weather,
        WorldGrid.CoordCenterMeters(WorldGridLevel.L6, key.X),
        WorldGrid.CoordCenterMeters(WorldGridLevel.L6, key.Z));

    internal sealed class Rose
    {
        private const int Days = 365;
        private readonly AngleRad[] _directionRadians = new AngleRad[Days];
        // Cumulative wind load integral sum(v^2) in m^2/s^2 for weighted fall-direction sampling.
        private readonly Fraction[] _cumulativeWindLoadM2PerS2 = new Fraction[Days];
        internal readonly AngleRad PrevailingYawRad;

        internal Rose(RockiesWeatherModel weather, Meter xMeters, Meter zMeters)
        {
            Fraction totalWindLoadM2PerS2 = Fraction.Zero;
            Fraction loadX = Fraction.Zero;
            Fraction loadZ = Fraction.Zero;
            for (int day = 0; day < Days; ++day)
            {
                var time = WorldTimeSeconds.FromDays(Fraction.Of(day - Days) + Fraction.Of(day % 4) * Fraction.Of(0.25));
                weather.SampleSynopticMeanWindVectorAt(
                    xMeters,
                    zMeters,
                    weather.BaseElevAslMeters,
                    time,
                    out var speedMps,
                    out var dirX,
                    out var dirZ);
                Fraction windLoadM2PerS2 = speedMps.Mps() * speedMps.Mps();
                loadX += windLoadM2PerS2 * dirX;
                loadZ += windLoadM2PerS2 * dirZ;
                totalWindLoadM2PerS2 += windLoadM2PerS2;
                _directionRadians[day] = AngleRad.Atan2(dirZ, dirX);
                _cumulativeWindLoadM2PerS2[day] = totalWindLoadM2PerS2;
            }
            PrevailingYawRad = AngleRad.Atan2(loadZ, loadX);
        }

        internal AngleRad FallYawRadians(ulong eventKey)
        {
            Fraction draw = EcoDeterministicHash.Low24ToFraction(EcoDeterministicHash.FastMix(eventKey))
                * _cumulativeWindLoadM2PerS2[Days - 1];
            int lo = 0;
            int hi = Days - 1;
            while (lo < hi)
            {
                int mid = (lo + hi) / 2;
                if (draw < _cumulativeWindLoadM2PerS2[mid]) hi = mid;
                else lo = mid + 1;
            }
            return _directionRadians[lo];
        }
    }
}
