using System;
using System.Collections.Generic;

namespace DynamicWater.Sim;

/// <summary>Synoptic Colorado Front Range spring weather regime.</summary>
public enum WeatherRegime
{
    ClearHigh = 0,
    PartlyCloudy = 1,
    UpslopeStorm = 2
}

/// <summary>Interactive override for sandbox weather testing.</summary>
public enum WeatherOverride
{
    Auto = 0,
    ClearWarm = 1,
    UpslopeStorm = 2,
    FreezingNight = 3
}

/// <summary>
/// Colorado Front Range subalpine/alpine spring weather model grounded in:
/// - Niwot Ridge LTER (C1 3,022 m / D1 3,739 m) and NRCS Niwot SNOTEL #663 May climatology
/// - Hock (1999, 2003) 40 deg N clear-sky solar geometry and atmospheric transmissivity
/// - Jennings et al. (2018) humidity-dependent continental rain/snow phase threshold
/// - NOAA Atlas 14 Front Range spring upslope storm precipitation rates
/// </summary>
public sealed class RockiesSpringWeather
{
    public const int StartDayOfYear = 121; // May 1
    public const double StartHourOfDay = 7.0;
    public const double LatitudeDeg = 40.0;
    public const double DefaultBaseElevAslMeters = 3020.0;
    public const double SolarConstantWPerM2 = 1361.0;

    private const double SlotDurationSec = 6.0 * 3600.0;
    private const double TransitionDurationSec = 2700.0;

    private readonly int _seed;
    private readonly List<RegimeSlot> _slots = new();
    private WeatherOverride _override = WeatherOverride.Auto;

    public double BaseElevAslMeters { get; }
    public double SimTimeSec { get; private set; }

    public WeatherOverride Override
    {
        get => _override;
        set
        {
            if (_override == value) return;
            _override = value;
            RecomputeCurrentState();
        }
    }

    public WeatherRegime CurrentRegime { get; private set; }
    public int DayOfYear { get; private set; }
    public double HourOfDay { get; private set; }
    public int DaysElapsed { get; private set; }

    public double CloudCoverFrac { get; private set; }
    public double RelativeHumidityFrac { get; private set; }
    public double PrecipRateMps { get; private set; }
    public double PrecipRateMmPerHour => PrecipRateMps * 3_600_000.0;

    public double BaseValleyTempC { get; private set; }
    public double LapseRateCPerKm { get; private set; }

    /// <summary>Unit vector pointing toward sun in world space (+X East, +Y Up, +Z South).</summary>
    public double SunDirX { get; private set; }
    public double SunDirY { get; private set; }
    public double SunDirZ { get; private set; }

    public double DirectNormalWPerM2 { get; private set; }
    public double DiffuseHorizontalWPerM2 { get; private set; }

    private readonly struct RegimeSlot
    {
        public readonly WeatherRegime Regime;
        public readonly double CloudFrac;
        public readonly double RhFrac;
        public readonly double PeakPrecipMmPerHour;
        public readonly double TempBiasC;
        public readonly double PhaseOffsetRad;

        public RegimeSlot(
            WeatherRegime regime,
            double cloudFrac,
            double rhFrac,
            double peakPrecipMmPerHour,
            double tempBiasC,
            double phaseOffsetRad)
        {
            Regime = regime;
            CloudFrac = cloudFrac;
            RhFrac = rhFrac;
            PeakPrecipMmPerHour = peakPrecipMmPerHour;
            TempBiasC = tempBiasC;
            PhaseOffsetRad = phaseOffsetRad;
        }
    }

    public RockiesSpringWeather(int seed = 42, double baseElevAslMeters = DefaultBaseElevAslMeters)
    {
        _seed = seed;
        BaseElevAslMeters = baseElevAslMeters;
        EnsureSlotsThrough(2);
        RecomputeCurrentState();
    }

    public void Reset(double startSimTimeSec = 0.0)
    {
        SimTimeSec = Math.Max(0.0, startSimTimeSec);
        RecomputeCurrentState();
    }

    public void Advance(double weatherDeltaSec)
    {
        if (weatherDeltaSec < 0.0)
            throw new ArgumentOutOfRangeException(nameof(weatherDeltaSec), "Weather delta time cannot be negative.");
        if (weatherDeltaSec == 0.0) return;

        SimTimeSec += weatherDeltaSec;
        RecomputeCurrentState();
    }

    /// <summary>Elevation-adjusted air temperature in Celsius at the specified ASL elevation.</summary>
    public double SampleAirTempC(double elevAslMeters)
        => BaseValleyTempC - LapseRateCPerKm * (elevAslMeters - BaseElevAslMeters) * 0.001;

    /// <summary>
    /// Total direct + diffuse solar irradiance (W/m^2) incident on a terrain cell with world normal (nx, ny, nz).
    /// Returns 0 at night (SunDirY &lt;= 0).
    /// </summary>
    public double SampleSlopeSolarWPerM2(double nx, double ny, double nz)
    {
        if (SunDirY <= 0.0)
            return 0.0;

        double lenSq = nx * nx + ny * ny + nz * nz;
        if (lenSq > 1e-12 && Math.Abs(lenSq - 1.0) > 1e-4)
        {
            double invLen = 1.0 / Math.Sqrt(lenSq);
            nx *= invLen;
            ny *= invLen;
            nz *= invLen;
        }

        double cosInc = Math.Max(0.0, nx * SunDirX + ny * SunDirY + nz * SunDirZ);
        double skyViewFrac = 0.5 * (1.0 + Math.Clamp(ny, -1.0, 1.0));
        return DirectNormalWPerM2 * cosInc + DiffuseHorizontalWPerM2 * skyViewFrac;
    }

    /// <summary>
    /// Jennings et al. (2018) continental Rockies rain fraction (0 = all snow, 1 = all rain)
    /// using current relative humidity.
    /// </summary>
    public double SampleRainFrac(double tempC) => SampleRainFrac(tempC, RelativeHumidityFrac);

    /// <summary>
    /// Jennings et al. (2018) humidity-dependent rain/snow partitioning with 50% threshold
    /// T50 = clamp(2.2 + (0.65 - rhFrac) * 2.5, 0.6, 3.4) C and +/-1.2 C transition width.
    /// </summary>
    public static double SampleRainFrac(double tempC, double rhFrac)
    {
        double rh = Math.Clamp(rhFrac, 0.0, 1.0);
        double t50C = Math.Clamp(2.2 + (0.65 - rh) * 2.5, 0.6, 3.4);
        return SmoothStep(t50C - 1.2, t50C + 1.2, tempC);
    }

    private void RecomputeCurrentState()
    {
        double totalHours = StartHourOfDay + SimTimeSec / 3600.0;
        DaysElapsed = (int)Math.Floor(totalHours / 24.0);
        HourOfDay = totalHours - DaysElapsed * 24.0;
        DayOfYear = ((StartDayOfYear - 1 + DaysElapsed) % 365) + 1;

        UpdateSolarGeometry();

        double synopticBiasC;
        double precipMmPerHour;

        if (_override == WeatherOverride.Auto)
        {
            int slotIdx = (int)Math.Floor(SimTimeSec / SlotDurationSec);
            EnsureSlotsThrough(slotIdx + 1);
            RegimeSlot cur = _slots[slotIdx];
            RegimeSlot prev = slotIdx > 0 ? _slots[slotIdx - 1] : cur;

            double inSlotSec = SimTimeSec - slotIdx * SlotDurationSec;
            double blend = SmoothStep(0.0, TransitionDurationSec, inSlotSec);

            CurrentRegime = cur.Regime;
            CloudCoverFrac = prev.CloudFrac + (cur.CloudFrac - prev.CloudFrac) * blend;
            RelativeHumidityFrac = prev.RhFrac + (cur.RhFrac - prev.RhFrac) * blend;
            double curPrecip = ComputeSlotPrecipMmPerHour(cur, inSlotSec);
            double prevPrecip = ComputeSlotPrecipMmPerHour(prev, SlotDurationSec);
            precipMmPerHour = prevPrecip + (curPrecip - prevPrecip) * blend;
            synopticBiasC = prev.TempBiasC + (cur.TempBiasC - prev.TempBiasC) * blend;

            // Multi-day synoptic warm/cool wave (~4.5 day period, starts neutral on May 1).
            double days = SimTimeSec / 86400.0;
            synopticBiasC += 1.2 * Math.Sin(2.0 * Math.PI * days / 4.5);
        }
        else if (_override == WeatherOverride.ClearWarm)
        {
            CurrentRegime = WeatherRegime.ClearHigh;
            CloudCoverFrac = 0.08;
            RelativeHumidityFrac = 0.42;
            precipMmPerHour = 0.0;
            synopticBiasC = 3.0;
        }
        else if (_override == WeatherOverride.UpslopeStorm)
        {
            CurrentRegime = WeatherRegime.UpslopeStorm;
            CloudCoverFrac = 0.92;
            RelativeHumidityFrac = 0.90;
            double pulse = 0.5 + 0.5 * Math.Sin(SimTimeSec / 2400.0);
            precipMmPerHour = 5.5 + 5.0 * pulse;
            synopticBiasC = -2.2;
        }
        else // WeatherOverride.FreezingNight
        {
            CurrentRegime = WeatherRegime.ClearHigh;
            CloudCoverFrac = 0.10;
            RelativeHumidityFrac = 0.54;
            precipMmPerHour = 0.0;
            synopticBiasC = 0.0;
        }

        PrecipRateMps = precipMmPerHour / 3_600_000.0;

        // Solar irradiance (Hock 1999) attenuated by cloud cover.
        double sinElev = SunDirY;
        if (sinElev > 0.0)
        {
            double airMassExp = 0.69 / Math.Max(0.08, sinElev);
            double clearDirect = SolarConstantWPerM2 * Math.Pow(0.75, airMassExp);
            double cloudTrans = 1.0 - 0.72 * Math.Pow(Math.Clamp(CloudCoverFrac, 0.0, 1.0), 1.5);
            DirectNormalWPerM2 = clearDirect * cloudTrans;
            double clearHorizontal = clearDirect * sinElev;
            DiffuseHorizontalWPerM2 = clearHorizontal * (0.15 * (1.0 - 0.35 * CloudCoverFrac) + 0.18 * CloudCoverFrac * cloudTrans);
        }
        else
        {
            DirectNormalWPerM2 = 0.0;
            DiffuseHorizontalWPerM2 = 0.0;
        }

        // Diurnal temperature cycle: May subalpine mean ~4.0 C, clear swing +/-6.5 C (Tmin -2.5 C @ 05:00, Tmax +10.5 C @ 15:00).
        double diurnalNorm = ComputeDiurnalWave(HourOfDay);
        double halfSwingC = 6.5 * (1.0 - 0.55 * CloudCoverFrac);
        BaseValleyTempC = _override == WeatherOverride.FreezingNight
            ? -3.5 + 0.8 * diurnalNorm
            : 4.0 + synopticBiasC + halfSwingC * diurnalNorm;

        // Elevation lapse rate: 6.2 C/km baseline, 4.0 C/km nocturnal/overcast, up to 7.5 C/km clear midday.
        double solarFactor = Math.Clamp(sinElev / 0.75, 0.0, 1.0);
        double clearFactor = 1.0 - 0.75 * CloudCoverFrac;
        LapseRateCPerKm = 4.0 + 2.2 * (0.4 + 0.6 * clearFactor) + 1.3 * solarFactor * clearFactor;
    }

    private void UpdateSolarGeometry()
    {
        double latRad = LatitudeDeg * (Math.PI / 180.0);
        double exactDay = DayOfYear + (HourOfDay - 12.0) / 24.0;
        double declDeg = 23.44 * Math.Sin(2.0 * Math.PI * (exactDay - 81.0) / 365.0);
        double declRad = declDeg * (Math.PI / 180.0);
        double hourAngleRad = (HourOfDay - 12.0) * 15.0 * (Math.PI / 180.0);

        double sinLat = Math.Sin(latRad);
        double cosLat = Math.Cos(latRad);
        double sinDec = Math.Sin(declRad);
        double cosDec = Math.Cos(declRad);
        double sinHa = Math.Sin(hourAngleRad);
        double cosHa = Math.Cos(hourAngleRad);

        // +X = East, +Y = Up, +Z = South.
        double x = -cosDec * sinHa;
        double y = sinLat * sinDec + cosLat * cosDec * cosHa;
        double z = sinLat * cosDec * cosHa - cosLat * sinDec;

        double invLen = 1.0 / Math.Sqrt(x * x + y * y + z * z);
        SunDirX = x * invLen;
        SunDirY = y * invLen;
        SunDirZ = z * invLen;
    }

    private static double ComputeDiurnalWave(double hour)
    {
        double h = ((hour % 24.0) + 24.0) % 24.0;
        if (h >= 5.0 && h <= 15.0)
        {
            double u = (h - 5.0) / 10.0;
            return -Math.Cos(Math.PI * u);
        }

        double elapsed = h > 15.0 ? h - 15.0 : h + 9.0;
        double uCool = elapsed / 14.0;
        return Math.Cos(Math.PI * uCool);
    }

    private static double ComputeSlotPrecipMmPerHour(RegimeSlot slot, double inSlotSec)
    {
        if (slot.Regime == WeatherRegime.ClearHigh)
            return 0.0;

        double u = Math.Clamp(inSlotSec / SlotDurationSec, 0.0, 1.0);
        if (slot.Regime == WeatherRegime.PartlyCloudy)
        {
            double pulse = Math.Max(0.0, Math.Sin(u * Math.PI * 2.0 + slot.PhaseOffsetRad));
            return slot.PeakPrecipMmPerHour * pulse;
        }

        // UpslopeStorm: rises smoothly from 2.5 mm/h to peak (up to 12 mm/h) and eases smoothly.
        double envelope = Math.Sin(u * Math.PI);
        double squall = 0.5 + 0.5 * Math.Sin(u * Math.PI * 3.0 + slot.PhaseOffsetRad);
        double rate = 2.5 + (slot.PeakPrecipMmPerHour - 2.5) * (0.65 * envelope + 0.35 * squall);
        return Math.Clamp(rate, 2.5, 12.0);
    }

    private void EnsureSlotsThrough(int targetIndex)
    {
        while (_slots.Count <= targetIndex)
        {
            int idx = _slots.Count;
            double r0 = HashUnit(_seed, idx * 4 + 0);
            double r1 = HashUnit(_seed, idx * 4 + 1);
            double r2 = HashUnit(_seed, idx * 4 + 2);
            double r3 = HashUnit(_seed, idx * 4 + 3);

            WeatherRegime regime;
            if (idx <= 1)
            {
                // May 1 morning through midday starts clear so spring snowmelt wakes under sun.
                regime = WeatherRegime.ClearHigh;
            }
            else
            {
                WeatherRegime prev = _slots[idx - 1].Regime;
                regime = prev switch
                {
                    WeatherRegime.ClearHigh => r0 < 0.62 ? WeatherRegime.ClearHigh : WeatherRegime.PartlyCloudy,
                    WeatherRegime.PartlyCloudy => r0 < 0.38 ? WeatherRegime.ClearHigh : (r0 < 0.74 ? WeatherRegime.PartlyCloudy : WeatherRegime.UpslopeStorm),
                    _ => r0 < 0.48 ? WeatherRegime.UpslopeStorm : (r0 < 0.84 ? WeatherRegime.PartlyCloudy : WeatherRegime.ClearHigh)
                };
            }

            RegimeSlot slot = regime switch
            {
                WeatherRegime.ClearHigh => new RegimeSlot(
                    WeatherRegime.ClearHigh,
                    cloudFrac: 0.05 + 0.12 * r1,
                    rhFrac: 0.36 + 0.16 * r2,
                    peakPrecipMmPerHour: 0.0,
                    tempBiasC: -0.4 + 0.9 * r3,
                    phaseOffsetRad: r2 * Math.PI * 2.0),
                WeatherRegime.PartlyCloudy => new RegimeSlot(
                    WeatherRegime.PartlyCloudy,
                    cloudFrac: 0.35 + 0.25 * r1,
                    rhFrac: 0.52 + 0.18 * r2,
                    peakPrecipMmPerHour: 0.5 * r3,
                    tempBiasC: -0.5 + 1.0 * r3,
                    phaseOffsetRad: r2 * Math.PI * 2.0),
                _ => new RegimeSlot(
                    WeatherRegime.UpslopeStorm,
                    cloudFrac: 0.85 + 0.13 * r1,
                    rhFrac: 0.84 + 0.12 * r2,
                    peakPrecipMmPerHour: 6.5 + 5.5 * r3,
                    tempBiasC: -3.0 + 1.0 * r3,
                    phaseOffsetRad: r2 * Math.PI * 2.0)
            };

            _slots.Add(slot);
        }
    }

    private static double HashUnit(int seed, int salt)
    {
        unchecked
        {
            uint x = (uint)(seed * 747796405) ^ (uint)(salt * 2891336453u) ^ 0x9E3779B9u;
            x = ((x >> 16) ^ x) * 0x45d9f3bu;
            x = ((x >> 16) ^ x) * 0x45d9f3bu;
            x = (x >> 16) ^ x;
            return (x & 0x00FFFFFFu) / 16777216.0;
        }
    }

    private static double SmoothStep(double e0, double e1, double x)
    {
        double u = Math.Clamp((x - e0) / (e1 - e0), 0.0, 1.0);
        return u * u * (3.0 - 2.0 * u);
    }
}
