using System;
using System.Collections.Generic;
using System.Globalization;

namespace DynamicWater.Sim;

/// <summary>Synoptic Colorado Front Range annual weather regimes.</summary>
public enum AnnualWeatherRegime
{
    ClearHigh = 0,
    PartlyCloudy = 1,
    WinterSnowstorm = 2,
    SpringUpslopeStorm = 3,
    SummerMonsoonStorm = 4
}

/// <summary>Interactive override for sandbox testing and scenario forcing.</summary>
public enum AnnualWeatherOverride
{
    Auto = 0,
    ClearWarm = 1,
    WinterSnowstorm = 2,
    SpringUpslopeStorm = 3,
    SummerMonsoonStorm = 4,
    FreezingNight = 5
}

/// <summary>Colorado Front Range hydrological seasons.</summary>
public enum RockiesSeason
{
    Winter = 0,
    Spring = 1,
    Summer = 2,
    Autumn = 3
}

/// <summary>Instantaneous meteorological state sampled at a terrain cell.</summary>
public readonly struct WeatherCellSample
{
    public double AirTempC { get; }
    public double RelativeHumidityFrac { get; }
    public double SolarHorizontalWPerM2 { get; }
    public double PrecipTotalMetersPerSec { get; }
    public double RainMetersPerSec { get; }
    public double SnowSweMetersPerSec { get; }
    public double RainFrac { get; }
    public double WindSpeedMps { get; }
    public double CloudCoverFrac { get; }

    public WeatherCellSample(
        double airTempC,
        double relativeHumidityFrac,
        double solarHorizontalWPerM2,
        double precipTotalMetersPerSec,
        double rainMetersPerSec,
        double snowSweMetersPerSec,
        double rainFrac,
        double windSpeedMps,
        double cloudCoverFrac)
    {
        AirTempC = airTempC;
        RelativeHumidityFrac = relativeHumidityFrac;
        SolarHorizontalWPerM2 = solarHorizontalWPerM2;
        PrecipTotalMetersPerSec = precipTotalMetersPerSec;
        RainMetersPerSec = rainMetersPerSec;
        SnowSweMetersPerSec = snowSweMetersPerSec;
        RainFrac = rainFrac;
        WindSpeedMps = windSpeedMps;
        CloudCoverFrac = cloudCoverFrac;
    }
}

/// <summary>Contract for seasonal weather drivers coupled to hydrologic and snowpack models.</summary>
public interface IWeatherDriver
{
    double SimTimeSec { get; }
    int YearNumber { get; }
    double DayOfYear { get; }
    double HourOfDay { get; }
    RockiesSeason Season { get; }
    AnnualWeatherRegime CurrentRegime { get; }
    double CloudCoverFrac { get; }
    double RelativeHumidityFrac { get; }
    double WindSpeedMps { get; }
    double PrecipRateMmPerHour { get; }
    double SunDirX { get; }
    double SunDirY { get; }
    double SunDirZ { get; }
    double ClearSkyDirectWPerM2 { get; }
    double BaseElevAslMeters { get; }

    void Advance(double deltaSec);
    double SampleAirTempC(double elevAslMeters);
    double SampleRainFrac(double airTempC, double relativeHumidityFrac);
    double SampleSlopeSolarWPerM2(double normalX, double normalY, double normalZ, double elevAslMeters);
    WeatherCellSample SampleCell(double elevAslMeters, double normalX, double normalY, double normalZ);
    double ComputeSnowBulkDensityKgPerM3(double snowDepthMeters, double dayOfYear, double airTempC);
    string FormatDateTimeLabel();
}

/// <summary>
/// Full-year Colorado Front Range subalpine/alpine weather model grounded in:
/// - Niwot Ridge LTER C1 (3,022 m) and D1 (3,739 m) climatology (Greenland 1989; Barry 1973; Kittel et al. 2015)
/// - Hock (1999, 2003) and Duffie-Beckman 40 deg N solar geometry and altitude-adjusted transmissivity
/// - Jennings et al. (2018) humidity-dependent continental rain/snow phase threshold
/// - NOAA Atlas 14 Vol. 8 storm intensities (spring upslope and summer afternoon convective monsoons)
/// - Judson and Doesken (2000) fresh snow density and Sturm et al. (2010) Alpine snowpack densification
/// </summary>
public sealed class RockiesAnnualWeather : IWeatherDriver
{
    public const double DefaultBaseElevAslMeters = 3022.0;
    public const double DefaultStartDayOfYear = 121.0; // May 1
    public const double DefaultStartHourOfDay = 7.0;
    public const double LatitudeDeg = 40.0;
    public const double SolarConstantWPerM2 = 1361.0;
    public const double FreshSnowDensityKgPerM3 = 85.0;

    private const double DaysPerYear = 365.0;
    private const double SecondsPerHour = 3600.0;
    private const double SecondsPerDay = 86400.0;
    private const double SlotDurationSec = 6.0 * SecondsPerHour;
    private const double TransitionDurationSec = 2700.0;
    private const double ScaleHeightMeters = 8434.5;

    private static readonly int[] MonthDays = { 31, 28, 31, 30, 31, 30, 31, 31, 30, 31, 30, 31 };
    private static readonly string[] MonthNames =
    {
        "Jan", "Feb", "Mar", "Apr", "May", "Jun",
        "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"
    };

    private readonly int _seed;
    private readonly List<RegimeSlot> _slots = new();
    private double _startDayOfYear;
    private double _startHourOfDay;
    private AnnualWeatherOverride _override = AnnualWeatherOverride.Auto;

    private double _baseTempC;
    private double _lapseRateCPerKm;
    private double _eccentricityFactor;

    public double BaseElevAslMeters { get; }
    public double SimTimeSec { get; private set; }
    public int YearNumber { get; private set; }
    public double DayOfYear { get; private set; }
    public double HourOfDay { get; private set; }
    public RockiesSeason Season { get; private set; }
    public AnnualWeatherRegime CurrentRegime { get; private set; }

    public double CloudCoverFrac { get; private set; }
    public double RelativeHumidityFrac { get; private set; }
    public double WindSpeedMps { get; private set; }
    public double PrecipRateMmPerHour { get; private set; }

    /// <summary>Unit vector pointing toward the sun in world space (+X East, +Y Up, +Z South).</summary>
    public double SunDirX { get; private set; }
    public double SunDirY { get; private set; }
    public double SunDirZ { get; private set; }
    public double ClearSkyDirectWPerM2 { get; private set; }

    public AnnualWeatherOverride Override
    {
        get => _override;
        set
        {
            if (_override == value) return;
            _override = value;
            RecomputeCurrentState();
        }
    }

    private readonly struct RegimeSlot
    {
        public readonly AnnualWeatherRegime Regime;
        public readonly double CloudFrac;
        public readonly double RhFrac;
        public readonly double WindMps;
        public readonly double PeakPrecipMmPerHour;
        public readonly double TempBiasC;
        public readonly double PhaseOffsetRad;

        public RegimeSlot(
            AnnualWeatherRegime regime,
            double cloudFrac,
            double rhFrac,
            double windMps,
            double peakPrecipMmPerHour,
            double tempBiasC,
            double phaseOffsetRad)
        {
            Regime = regime;
            CloudFrac = cloudFrac;
            RhFrac = rhFrac;
            WindMps = windMps;
            PeakPrecipMmPerHour = peakPrecipMmPerHour;
            TempBiasC = tempBiasC;
            PhaseOffsetRad = phaseOffsetRad;
        }
    }

    private readonly struct MonsoonEvent
    {
        public readonly bool IsActive;
        public readonly double StartHour;
        public readonly double DurationHours;
        public readonly double PeakMmPerHour;
        public readonly double PeakWindMps;

        public MonsoonEvent(
            bool isActive,
            double startHour,
            double durationHours,
            double peakMmPerHour,
            double peakWindMps)
        {
            IsActive = isActive;
            StartHour = startHour;
            DurationHours = durationHours;
            PeakMmPerHour = peakMmPerHour;
            PeakWindMps = peakWindMps;
        }
    }

    public RockiesAnnualWeather(
        int seed = 42,
        double baseElevAslMeters = DefaultBaseElevAslMeters,
        double startDayOfYear = DefaultStartDayOfYear,
        double startHourOfDay = DefaultStartHourOfDay)
    {
        _seed = seed;
        BaseElevAslMeters = baseElevAslMeters;
        Reset(startDayOfYear, startHourOfDay);
    }

    /// <summary>Resets simulation elapsed time to zero at the specified calendar day and hour.</summary>
    public void Reset(
        double startDayOfYear = DefaultStartDayOfYear,
        double startHourOfDay = DefaultStartHourOfDay)
    {
        if (double.IsNaN(startDayOfYear) || double.IsInfinity(startDayOfYear))
            throw new ArgumentOutOfRangeException(nameof(startDayOfYear));
        if (double.IsNaN(startHourOfDay) || double.IsInfinity(startHourOfDay))
            throw new ArgumentOutOfRangeException(nameof(startHourOfDay));

        double wrappedDoy = ((startDayOfYear - 1.0) % DaysPerYear + DaysPerYear) % DaysPerYear + 1.0;
        double wrappedHour = ((startHourOfDay % 24.0) + 24.0) % 24.0;

        _startDayOfYear = wrappedDoy;
        _startHourOfDay = wrappedHour;
        SimTimeSec = 0.0;
        RecomputeCurrentState();
    }

    /// <summary>Advances weather simulation time by <paramref name="deltaSec"/> seconds.</summary>
    public void Advance(double deltaSec)
    {
        if (deltaSec < 0.0)
            throw new ArgumentOutOfRangeException(nameof(deltaSec), "Weather delta time cannot be negative.");
        if (deltaSec == 0.0) return;

        SimTimeSec += deltaSec;
        RecomputeCurrentState();
    }

    /// <summary>Elevation-adjusted air temperature in Celsius using current Niwot Ridge lapse rate.</summary>
    public double SampleAirTempC(double elevAslMeters)
        => _baseTempC - _lapseRateCPerKm * (elevAslMeters - BaseElevAslMeters) * 0.001;

    /// <summary>
    /// Jennings et al. (2018) continental Rockies rain fraction (0 = all snow, 1 = all rain)
    /// using current relative humidity.
    /// </summary>
    public double SampleRainFrac(double airTempC) => SampleRainFrac(airTempC, RelativeHumidityFrac);

    /// <summary>
    /// Jennings et al. (2018) continental Rockies rain fraction (0 = all snow, 1 = all rain)
    /// with T50 = clamp(2.2 + (0.65 - RH) * 2.5, 0.6, 3.4) C and +/-1.2 C transition width.
    /// </summary>
    public double SampleRainFrac(double airTempC, double relativeHumidityFrac)
        => ComputeRainFrac(airTempC, relativeHumidityFrac);

    /// <summary>Static Jennings et al. (2018) continental rain/snow phase partitioning helper.</summary>
    public static double ComputeRainFrac(double airTempC, double relativeHumidityFrac)
    {
        double rh = Math.Clamp(relativeHumidityFrac, 0.0, 1.0);
        double t50C = Math.Clamp(2.2 + (0.65 - rh) * 2.5, 0.6, 3.4);
        return SmoothStep(t50C - 1.2, t50C + 1.2, airTempC);
    }

    /// <summary>
    /// Incident direct + isotropic diffuse solar irradiance (W/m^2) on a surface with world normal
    /// (<paramref name="normalX"/>, <paramref name="normalY"/>, <paramref name="normalZ"/>) at
    /// <paramref name="elevAslMeters"/>. Returns 0 at night (SunDirY &lt;= 0).
    /// </summary>
    public double SampleSlopeSolarWPerM2(
        double normalX,
        double normalY,
        double normalZ,
        double elevAslMeters)
    {
        if (SunDirY <= 0.0)
            return 0.0;

        double lenSq = normalX * normalX + normalY * normalY + normalZ * normalZ;
        if (lenSq <= 1e-12)
            return 0.0;

        if (Math.Abs(lenSq - 1.0) > 1e-4)
        {
            double invLen = 1.0 / Math.Sqrt(lenSq);
            normalX *= invLen;
            normalY *= invLen;
            normalZ *= invLen;
        }

        double clearDirect = Math.Abs(elevAslMeters - BaseElevAslMeters) < 1e-3
            ? ClearSkyDirectWPerM2
            : ComputeClearSkyDirectWPerM2(elevAslMeters, SunDirY, _eccentricityFactor);

        double cloud = Math.Clamp(CloudCoverFrac, 0.0, 1.0);
        double cloudTrans = 1.0 - 0.74 * Math.Pow(cloud, 1.5);
        double directNormal = clearDirect * cloudTrans;
        double cosInc = Math.Max(0.0, normalX * SunDirX + normalY * SunDirY + normalZ * SunDirZ);

        double clearHorizontal = clearDirect * SunDirY;
        double diffuseHorizontal = clearHorizontal * (0.14 * (1.0 - 0.35 * cloud) + 0.22 * cloud * cloudTrans);
        double skyViewFrac = 0.5 * (1.0 + Math.Clamp(normalY, -1.0, 1.0));

        return directNormal * cosInc + diffuseHorizontal * skyViewFrac;
    }

    /// <summary>Samples complete atmospheric and precipitation state for a single terrain cell.</summary>
    public WeatherCellSample SampleCell(
        double elevAslMeters,
        double normalX,
        double normalY,
        double normalZ)
    {
        double airTempC = SampleAirTempC(elevAslMeters);
        double rh = RelativeHumidityFrac;
        double solar = SampleSlopeSolarWPerM2(normalX, normalY, normalZ, elevAslMeters);
        double totalMps = PrecipRateMmPerHour / 3_600_000.0;
        double rainFrac = ComputeRainFrac(airTempC, rh);
        double rainMps = totalMps * rainFrac;
        double snowSweMps = totalMps * (1.0 - rainFrac);

        return new WeatherCellSample(
            airTempC: airTempC,
            relativeHumidityFrac: rh,
            solarHorizontalWPerM2: solar,
            precipTotalMetersPerSec: totalMps,
            rainMetersPerSec: rainMps,
            snowSweMetersPerSec: snowSweMps,
            rainFrac: rainFrac,
            windSpeedMps: WindSpeedMps,
            cloudCoverFrac: CloudCoverFrac);
    }

    /// <summary>
    /// Sturm et al. (2010) Alpine snowpack bulk density (kg/m^3) from depth, day of year, and air temperature,
    /// clamping ripe spring/summer wet snowpack cleanly into 400-500 kg/m^3 when air temperature exceeds 0 C.
    /// </summary>
    public double ComputeSnowBulkDensityKgPerM3(
        double snowDepthMeters,
        double dayOfYear,
        double airTempC)
    {
        const double rho0 = 223.7;
        const double rhoMax = 597.5;
        const double k1PerCm = 0.0012;
        const double k2PerDay = 0.0038;

        double wrappedDoy = ((dayOfYear - 1.0) % DaysPerYear + DaysPerYear) % DaysPerYear + 1.0;
        double depthCm = Math.Max(0.0, snowDepthMeters) * 100.0;
        double doyStar = wrappedDoy >= 274.0 ? wrappedDoy - DaysPerYear : wrappedDoy;

        double expArg = Math.Max(0.0, k1PerCm * depthCm + k2PerDay * doyStar);
        double sturmDensity = rho0 + (rhoMax - rho0) * (1.0 - Math.Exp(-expArg));

        bool isMeltSeason = wrappedDoy >= 91.0 && wrappedDoy <= 243.0;
        if (isMeltSeason && airTempC > 0.0)
        {
            double meltProgress = SmoothStep(0.0, 5.0, airTempC);
            double ripened = sturmDensity + 35.0 * meltProgress;
            return Math.Clamp(Math.Max(sturmDensity, Math.Max(400.0, ripened)), 400.0, 500.0);
        }

        return Math.Clamp(sturmDensity, rho0, rhoMax);
    }

    /// <summary>Formats current simulation calendar timestamp, e.g. "Yr 1 May 04 14:30".</summary>
    public string FormatDateTimeLabel()
    {
        int doyInt = Math.Clamp((int)Math.Floor(DayOfYear), 1, 365);
        int remaining = doyInt;
        int monthIndex = 0;
        while (monthIndex < 11 && remaining > MonthDays[monthIndex])
        {
            remaining -= MonthDays[monthIndex];
            monthIndex++;
        }

        int totalMinutes = Math.Clamp((int)Math.Floor(HourOfDay * 60.0 + 1e-6), 0, 1439);
        int hour = totalMinutes / 60;
        int minute = totalMinutes % 60;

        return string.Format(
            CultureInfo.InvariantCulture,
            "Yr {0} {1} {2:00} {3:00}:{4:00}",
            YearNumber,
            MonthNames[monthIndex],
            remaining,
            hour,
            minute);
    }

    private void RecomputeCurrentState()
    {
        double absHours = (_startDayOfYear - 1.0) * 24.0 + _startHourOfDay + SimTimeSec / SecondsPerHour;
        double absDays = absHours / 24.0;
        int yearIdx = (int)Math.Floor(absDays / DaysPerYear);
        double daysInYear = absDays - yearIdx * DaysPerYear;

        YearNumber = yearIdx + 1;
        double doy = 1.0 + daysInYear;
        if (doy >= 366.0)
            doy = 1.0;
        DayOfYear = doy;

        double hour = (daysInYear - Math.Floor(daysInYear)) * 24.0;
        if (hour >= 24.0 || hour < 0.0)
            hour = 0.0;
        HourOfDay = hour;
        Season = GetSeasonForDayOfYear(DayOfYear);

        UpdateSolarGeometry();

        double absTimeSec = absHours * SecondsPerHour;
        double synopticBiasC;
        double precipMmPerHour;

        if (_override == AnnualWeatherOverride.Auto)
        {
            int slotIdx = Math.Max(0, (int)Math.Floor(absTimeSec / SlotDurationSec));
            EnsureSlotsThrough(slotIdx + 1);
            RegimeSlot cur = _slots[slotIdx];
            RegimeSlot prev = slotIdx > 0 ? _slots[slotIdx - 1] : cur;

            double inSlotSec = absTimeSec - slotIdx * SlotDurationSec;
            double blend = SmoothStep(0.0, TransitionDurationSec, inSlotSec);

            CurrentRegime = cur.Regime;
            CloudCoverFrac = Lerp(prev.CloudFrac, cur.CloudFrac, blend);
            RelativeHumidityFrac = Lerp(prev.RhFrac, cur.RhFrac, blend);
            WindSpeedMps = Lerp(prev.WindMps, cur.WindMps, blend);

            double curPrecip = ComputeSlotPrecipMmPerHour(cur, inSlotSec);
            double prevPrecip = ComputeSlotPrecipMmPerHour(prev, SlotDurationSec);
            precipMmPerHour = Lerp(prevPrecip, curPrecip, blend);
            synopticBiasC = Lerp(prev.TempBiasC, cur.TempBiasC, blend);

            // Smooth multi-day synoptic anomaly wave (+/-3.5 C) from seeded incommensurate harmonics.
            double phaseA = HashUnit(_seed, 901) * Math.PI * 2.0;
            double phaseB = HashUnit(_seed, 902) * Math.PI * 2.0;
            synopticBiasC += 2.3 * Math.Sin(2.0 * Math.PI * absDays / 5.4 + phaseA)
                           + 1.2 * Math.Sin(2.0 * Math.PI * absDays / 11.3 + phaseB);

            // Summer afternoon convective monsoon thunderstorms (13:00-18:00, 30-90 min, 15-40 mm/h).
            if (Season == RockiesSeason.Summer)
            {
                int absDayIdx = (int)Math.Floor(absDays);
                MonsoonEvent monsoon = GetSummerMonsoonEvent(absDayIdx);
                if (monsoon.IsActive)
                {
                    double tEnd = monsoon.StartHour + monsoon.DurationHours;
                    double buildup = SmoothStep(monsoon.StartHour - 0.5, monsoon.StartHour, HourOfDay)
                                   * (1.0 - SmoothStep(tEnd, tEnd + 0.5, HourOfDay));
                    if (buildup > 0.0)
                    {
                        CloudCoverFrac = Math.Max(CloudCoverFrac, Lerp(CloudCoverFrac, 0.92, buildup));
                        RelativeHumidityFrac = Math.Max(RelativeHumidityFrac, Lerp(RelativeHumidityFrac, 0.86, buildup));
                        WindSpeedMps = Math.Max(WindSpeedMps, Lerp(WindSpeedMps, monsoon.PeakWindMps, buildup));
                        synopticBiasC -= 1.8 * buildup;
                    }

                    if (HourOfDay >= monsoon.StartHour && HourOfDay <= tEnd)
                    {
                        double u = (HourOfDay - monsoon.StartHour) / monsoon.DurationHours;
                        double burstShape = Math.Pow(Math.Sin(Math.PI * u), 1.4);
                        double burstRate = monsoon.PeakMmPerHour * burstShape;
                        if (burstRate > 0.5)
                        {
                            CurrentRegime = AnnualWeatherRegime.SummerMonsoonStorm;
                            precipMmPerHour = Math.Max(precipMmPerHour, burstRate);
                        }
                    }
                }
            }
        }
        else if (_override == AnnualWeatherOverride.ClearWarm)
        {
            CurrentRegime = AnnualWeatherRegime.ClearHigh;
            CloudCoverFrac = 0.08;
            RelativeHumidityFrac = 0.40;
            WindSpeedMps = 3.5;
            precipMmPerHour = 0.0;
            synopticBiasC = 2.5;
        }
        else if (_override == AnnualWeatherOverride.WinterSnowstorm)
        {
            CurrentRegime = AnnualWeatherRegime.WinterSnowstorm;
            CloudCoverFrac = 0.94;
            RelativeHumidityFrac = 0.91;
            WindSpeedMps = 10.5;
            double pulse = 0.5 + 0.5 * Math.Sin(SimTimeSec / 2400.0);
            precipMmPerHour = 1.8 + 2.4 * pulse;
            synopticBiasC = -3.5;
        }
        else if (_override == AnnualWeatherOverride.SpringUpslopeStorm)
        {
            CurrentRegime = AnnualWeatherRegime.SpringUpslopeStorm;
            CloudCoverFrac = 0.92;
            RelativeHumidityFrac = 0.90;
            WindSpeedMps = 8.0;
            double pulse = 0.5 + 0.5 * Math.Sin(SimTimeSec / 2400.0);
            precipMmPerHour = 5.5 + 5.0 * pulse;
            synopticBiasC = -2.2;
        }
        else if (_override == AnnualWeatherOverride.SummerMonsoonStorm)
        {
            CurrentRegime = AnnualWeatherRegime.SummerMonsoonStorm;
            CloudCoverFrac = 0.93;
            RelativeHumidityFrac = 0.86;
            WindSpeedMps = 13.0;
            double pulse = 0.5 + 0.5 * Math.Sin(SimTimeSec / 900.0);
            precipMmPerHour = 20.0 + 16.0 * pulse;
            synopticBiasC = -1.8;
        }
        else // AnnualWeatherOverride.FreezingNight
        {
            CurrentRegime = AnnualWeatherRegime.ClearHigh;
            CloudCoverFrac = 0.08;
            RelativeHumidityFrac = 0.52;
            WindSpeedMps = 2.5;
            precipMmPerHour = 0.0;
            synopticBiasC = 0.0;
        }

        PrecipRateMmPerHour = precipMmPerHour;

        // Niwot Ridge C1 annual cosine: Jan mean ~ -8.5 C (coldest DOY ~ 18), Jul mean ~ +11.5 C (MAT +1.5 C).
        double annualCos = Math.Cos(2.0 * Math.PI * (DayOfYear - 18.0) / DaysPerYear);
        double annualMeanC = 1.5 - 10.0 * annualCos;

        // Diurnal temperature range: ~12.5 C clear subalpine (~11-14 C spring/summer, ~9 C deep winter), damped by cloud.
        double clearDtrC = 11.5 - 2.5 * annualCos;
        double effectiveDtrC = clearDtrC * (1.0 - 0.56 * CloudCoverFrac);
        double diurnalNorm = ComputeDiurnalWave(HourOfDay);

        _baseTempC = _override == AnnualWeatherOverride.FreezingNight
            ? -4.5 + 0.8 * diurnalNorm
            : annualMeanC + synopticBiasC + 0.5 * effectiveDtrC * diurnalNorm;

        // Environmental lapse rate: ~6.5 C/km mean (C1 +1.5 C -> D1 -3.2 C), steeper clear day (~7.8 C/km), flatter night (~4.5 C/km).
        double clearFactor = 1.0 - 0.60 * CloudCoverFrac;
        double dayPhase = 0.5 * (diurnalNorm + 1.0);
        _lapseRateCPerKm = 4.6 + 3.3 * dayPhase * clearFactor + 1.4 * (1.0 - clearFactor);
    }

    private void UpdateSolarGeometry()
    {
        double latRad = LatitudeDeg * (Math.PI / 180.0);
        double declDeg = 23.44 * Math.Sin(2.0 * Math.PI * (284.0 + DayOfYear) / DaysPerYear);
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

        _eccentricityFactor = 1.0 + 0.033 * Math.Cos(2.0 * Math.PI * DayOfYear / DaysPerYear);
        ClearSkyDirectWPerM2 = SunDirY > 0.0
            ? ComputeClearSkyDirectWPerM2(BaseElevAslMeters, SunDirY, _eccentricityFactor)
            : 0.0;
    }

    private static double ComputeClearSkyDirectWPerM2(
        double elevAslMeters,
        double sinSolarAltitude,
        double eccentricityFactor)
    {
        if (sinSolarAltitude <= 0.0)
            return 0.0;

        double pressureRatio = Math.Exp(-elevAslMeters / ScaleHeightMeters);
        double airMassExp = pressureRatio / Math.Max(0.08, sinSolarAltitude);
        return SolarConstantWPerM2 * eccentricityFactor * Math.Pow(0.75, airMassExp);
    }

    private MonsoonEvent GetSummerMonsoonEvent(int absDayIdx)
    {
        double r0 = HashUnit(_seed, absDayIdx * 13 + 701);
        if (r0 >= 0.28)
            return default;

        double r1 = HashUnit(_seed, absDayIdx * 13 + 702);
        double r2 = HashUnit(_seed, absDayIdx * 13 + 703);
        double r3 = HashUnit(_seed, absDayIdx * 13 + 704);
        double r4 = HashUnit(_seed, absDayIdx * 13 + 705);

        double durationHours = 0.55 + 0.95 * r2; // 33 to 90 min
        double startHour = 13.0 + (18.0 - durationHours - 13.0) * r1;
        double peakMmPerHour = 15.0 + 25.0 * (r3 * r3); // 15 to 40 mm/h
        double peakWindMps = 10.0 + 6.0 * r4;

        return new MonsoonEvent(true, startHour, durationHours, peakMmPerHour, peakWindMps);
    }

    private void EnsureSlotsThrough(int targetIndex)
    {
        while (_slots.Count <= targetIndex)
        {
            int idx = _slots.Count;
            double r0 = HashUnit(_seed, idx * 5 + 0);
            double r1 = HashUnit(_seed, idx * 5 + 1);
            double r2 = HashUnit(_seed, idx * 5 + 2);
            double r3 = HashUnit(_seed, idx * 5 + 3);
            double r4 = HashUnit(_seed, idx * 5 + 4);

            double slotMidDoy = (((idx * SlotDurationSec + 0.5 * SlotDurationSec) / SecondsPerDay) % DaysPerYear) + 1.0;
            RockiesSeason slotSeason = GetSeasonForDayOfYear(slotMidDoy);

            AnnualWeatherRegime prev = idx > 0 ? _slots[idx - 1].Regime : AnnualWeatherRegime.ClearHigh;
            AnnualWeatherRegime regime = PickRegime(slotSeason, prev, r0);

            RegimeSlot slot = regime switch
            {
                AnnualWeatherRegime.ClearHigh => new RegimeSlot(
                    AnnualWeatherRegime.ClearHigh,
                    cloudFrac: 0.04 + 0.12 * r1,
                    rhFrac: slotSeason == RockiesSeason.Summer ? 0.34 + 0.16 * r2 : 0.40 + 0.16 * r2,
                    windMps: slotSeason == RockiesSeason.Winter ? 5.0 + 3.0 * r3 : 2.8 + 2.4 * r3,
                    peakPrecipMmPerHour: 0.0,
                    tempBiasC: -0.3 + 0.9 * r4,
                    phaseOffsetRad: r2 * Math.PI * 2.0),

                AnnualWeatherRegime.PartlyCloudy => new RegimeSlot(
                    AnnualWeatherRegime.PartlyCloudy,
                    cloudFrac: 0.34 + 0.26 * r1,
                    rhFrac: 0.50 + 0.18 * r2,
                    windMps: slotSeason == RockiesSeason.Winter ? 5.8 + 3.5 * r3 : 3.5 + 3.0 * r3,
                    peakPrecipMmPerHour: slotSeason == RockiesSeason.Autumn ? 0.25 * r4 : 0.45 * r4,
                    tempBiasC: -0.4 + 0.8 * r4,
                    phaseOffsetRad: r2 * Math.PI * 2.0),

                AnnualWeatherRegime.WinterSnowstorm => new RegimeSlot(
                    AnnualWeatherRegime.WinterSnowstorm,
                    cloudFrac: 0.86 + 0.12 * r1,
                    rhFrac: 0.84 + 0.12 * r2,
                    windMps: 7.0 + 7.0 * r3,
                    peakPrecipMmPerHour: 1.6 + 2.9 * r4, // 1.6 - 4.5 mm/h SWE
                    tempBiasC: -2.8 + 1.2 * r1,
                    phaseOffsetRad: r2 * Math.PI * 2.0),

                _ => new RegimeSlot( // SpringUpslopeStorm
                    AnnualWeatherRegime.SpringUpslopeStorm,
                    cloudFrac: 0.85 + 0.13 * r1,
                    rhFrac: 0.85 + 0.12 * r2,
                    windMps: 5.5 + 5.0 * r3,
                    peakPrecipMmPerHour: 4.5 + 7.5 * r4, // ramps 2.0 - 12.0 mm/h
                    tempBiasC: -2.6 + 1.0 * r1,
                    phaseOffsetRad: r2 * Math.PI * 2.0)
            };

            _slots.Add(slot);
        }
    }

    private static AnnualWeatherRegime PickRegime(
        RockiesSeason season,
        AnnualWeatherRegime prev,
        double r0)
    {
        return season switch
        {
            RockiesSeason.Winter => prev switch
            {
                AnnualWeatherRegime.ClearHigh => r0 < 0.75 ? AnnualWeatherRegime.ClearHigh : AnnualWeatherRegime.PartlyCloudy,
                AnnualWeatherRegime.PartlyCloudy => r0 < 0.51 ? AnnualWeatherRegime.ClearHigh
                                                  : (r0 < 0.93 ? AnnualWeatherRegime.PartlyCloudy : AnnualWeatherRegime.WinterSnowstorm),
                AnnualWeatherRegime.WinterSnowstorm => r0 < 0.55 ? AnnualWeatherRegime.WinterSnowstorm
                                                     : (r0 < 0.88 ? AnnualWeatherRegime.PartlyCloudy : AnnualWeatherRegime.ClearHigh),
                _ => r0 < 0.50 ? AnnualWeatherRegime.PartlyCloudy : AnnualWeatherRegime.ClearHigh
            },

            RockiesSeason.Spring => prev switch
            {
                AnnualWeatherRegime.ClearHigh => r0 < 0.77 ? AnnualWeatherRegime.ClearHigh : AnnualWeatherRegime.PartlyCloudy,
                AnnualWeatherRegime.PartlyCloudy => r0 < 0.55 ? AnnualWeatherRegime.ClearHigh
                                                  : (r0 < 0.955 ? AnnualWeatherRegime.PartlyCloudy : AnnualWeatherRegime.SpringUpslopeStorm),
                AnnualWeatherRegime.SpringUpslopeStorm => r0 < 0.65 ? AnnualWeatherRegime.SpringUpslopeStorm
                                                        : (r0 < 0.90 ? AnnualWeatherRegime.PartlyCloudy : AnnualWeatherRegime.ClearHigh),
                _ => r0 < 0.55 ? AnnualWeatherRegime.PartlyCloudy : AnnualWeatherRegime.ClearHigh
            },

            RockiesSeason.Summer => prev switch
            {
                AnnualWeatherRegime.ClearHigh => r0 < 0.74 ? AnnualWeatherRegime.ClearHigh : AnnualWeatherRegime.PartlyCloudy,
                _ => r0 < 0.58 ? AnnualWeatherRegime.ClearHigh : AnnualWeatherRegime.PartlyCloudy
            },

            _ => prev switch // Autumn: predominantly clear, cool, dry transition
            {
                AnnualWeatherRegime.ClearHigh => r0 < 0.82 ? AnnualWeatherRegime.ClearHigh : AnnualWeatherRegime.PartlyCloudy,
                AnnualWeatherRegime.PartlyCloudy => r0 < 0.68 ? AnnualWeatherRegime.ClearHigh
                                                  : (r0 < 0.985 ? AnnualWeatherRegime.PartlyCloudy : AnnualWeatherRegime.WinterSnowstorm),
                AnnualWeatherRegime.WinterSnowstorm => r0 < 0.30 ? AnnualWeatherRegime.WinterSnowstorm : AnnualWeatherRegime.PartlyCloudy,
                _ => r0 < 0.65 ? AnnualWeatherRegime.ClearHigh : AnnualWeatherRegime.PartlyCloudy
            }
        };
    }

    private static double ComputeSlotPrecipMmPerHour(RegimeSlot slot, double inSlotSec)
    {
        if (slot.Regime == AnnualWeatherRegime.ClearHigh)
            return 0.0;

        double u = Math.Clamp(inSlotSec / SlotDurationSec, 0.0, 1.0);
        if (slot.Regime == AnnualWeatherRegime.PartlyCloudy)
        {
            double pulse = Math.Max(0.0, Math.Sin(u * Math.PI * 2.0 + slot.PhaseOffsetRad));
            return slot.PeakPrecipMmPerHour * pulse;
        }

        if (slot.Regime == AnnualWeatherRegime.WinterSnowstorm)
        {
            double wave = 0.65 + 0.35 * Math.Sin(u * Math.PI * 2.0 + slot.PhaseOffsetRad);
            double rate = 1.5 + (slot.PeakPrecipMmPerHour - 1.5) * wave;
            return Math.Clamp(rate, 1.5, 4.5);
        }

        // SpringUpslopeStorm: 2.0 - 12.0 mm/h.
        double envelope = Math.Sin(u * Math.PI);
        double squall = 0.5 + 0.5 * Math.Sin(u * Math.PI * 3.0 + slot.PhaseOffsetRad);
        double upslopeRate = 2.0 + (slot.PeakPrecipMmPerHour - 2.0) * (0.65 * envelope + 0.35 * squall);
        return Math.Clamp(upslopeRate, 2.0, 12.0);
    }

    private static RockiesSeason GetSeasonForDayOfYear(double dayOfYear)
    {
        int doy = Math.Clamp((int)Math.Floor(dayOfYear), 1, 365);
        if (doy <= 90 || doy >= 305)
            return RockiesSeason.Winter; // Nov-Mar
        if (doy <= 181)
            return RockiesSeason.Spring; // Apr-Jun
        if (doy <= 243)
            return RockiesSeason.Summer; // Jul-Aug
        return RockiesSeason.Autumn; // Sep-Oct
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

    private static double Lerp(double a, double b, double t) => a + (b - a) * t;
}
