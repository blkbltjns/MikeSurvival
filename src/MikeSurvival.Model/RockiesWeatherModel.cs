using System;
using System.Globalization;

namespace MikeSurvival.Model;

/// <summary>Colorado Front Range hydrological seasons.</summary>
public enum RockiesSeason
{
    Winter = 0,
    Spring = 1,
    Summer = 2,
    Autumn = 3,
}

/// <summary>Synoptic Colorado Front Range annual weather regimes.</summary>
public enum RockiesWeatherRegime
{
    ClearHigh = 0,
    PartlyCloudy = 1,
    WinterSnowstorm = 2,
    SpringUpslopeStorm = 3,
    SummerMonsoonStorm = 4,
}

/// <summary>Interactive override for testing and scenario forcing.</summary>
public enum RockiesWeatherOverride
{
    Auto = 0,
    ClearWarm = 1,
    WinterSnowstorm = 2,
    SpringUpslopeStorm = 3,
    SummerMonsoonStorm = 4,
    FreezingNight = 5,
    WindyRidge = 6,
    AlpineBlizzard = 7,
}

/// <summary>Instantaneous meteorological state sampled at a terrain point.</summary>
public readonly struct RockiesWeatherSample
{
    public TempC AirTempC { get; }
    public Fraction RelativeHumidityFrac { get; }
    public Fraction SolarRadiationWPerM2 { get; }
    public Fraction PrecipRateMmPerHour { get; }
    public Fraction RainRateMmPerHour { get; }
    public Fraction SnowSweRateMmPerHour { get; }
    public Fraction RainFrac { get; }
    public SpeedMps WindSpeedMps { get; }
    public Fraction CloudCoverFrac { get; }

    public RockiesWeatherSample(
        TempC airTempC,
        Fraction relativeHumidityFrac,
        Fraction solarRadiationWPerM2,
        Fraction precipRateMmPerHour,
        Fraction rainRateMmPerHour,
        Fraction snowSweRateMmPerHour,
        Fraction rainFrac,
        SpeedMps windSpeedMps,
        Fraction cloudCoverFrac)
    {
        AirTempC = airTempC;
        RelativeHumidityFrac = relativeHumidityFrac;
        SolarRadiationWPerM2 = solarRadiationWPerM2;
        PrecipRateMmPerHour = precipRateMmPerHour;
        RainRateMmPerHour = rainRateMmPerHour;
        SnowSweRateMmPerHour = snowSweRateMmPerHour;
        RainFrac = rainFrac;
        WindSpeedMps = windSpeedMps;
        CloudCoverFrac = cloudCoverFrac;
    }
}

/// <summary>
/// Full-year Colorado Front Range subalpine/alpine weather model grounded in:
/// - Niwot Ridge LTER C1 (3,022 m) and D1 (3,739 m) climatology (Greenland 1989; Barry 1973; Kittel et al. 2015)
/// - Hock (1999, 2003) and Duffie-Beckman 40 deg N solar geometry and enhanced temperature-index snowmelt
/// - Musselman, Molotch &amp; Brooks (2008) subalpine conifer canopy solar transmittance and snowfall interception
/// - Link &amp; Marks (1999) and Pomeroy et al. (2009) sub-canopy wind attenuation
/// - Hood, Williams &amp; Cline (1999) aerodynamic snowpack sublimation
/// - Kahn et al. (2008) alpine groundwater baseflow contribution
/// - Jennings et al. (2018) humidity-dependent continental rain/snow phase threshold
/// - NOAA Atlas 14 Vol. 8 storm intensities (spring upslope and summer afternoon convective monsoons)
/// - Judson and Doesken (2000) fresh snow density and Sturm et al. (2010) Alpine snowpack densification
/// </summary>
public sealed class RockiesWeatherModel
{
    public static readonly Meter DefaultBaseElevAslMeters = Meter.Create(3022.0);
    public const float DefaultStartDayOfYear = 121f; // May 1
    public const float DefaultStartHourOfDay = 7f;
    public const float LatitudeDeg = 40.0f;
    public const float SolarConstantWPerM2 = 1361.0f;
    public const float FreshSnowDensityKgPerM3 = 85.0f;

    public const int SnowLutElevBands = 8;
    public const int SnowLutChannels = 6;
    public const float CanopySolarTransmittanceFrac = 0.24f;
    public const float CanopyWindAttenuationFrac = 0.35f;
    public const float CanopySnowInterceptionPassFrac = 0.80f;

    private const double DaysPerYear = 365.0;
    private const double SecondsPerHour = 3600.0;
    private const double SecondsPerDay = 86400.0;
    private const double SlotDurationSec = 6.0 * SecondsPerHour;
    private const double TransitionDurationSec = 2700.0;
    private const double ScaleHeightMeters = 8434.5;

    private const double SnowLutMinElevM = 2800.0;
    private const double SnowLutMaxElevM = 4000.0;
    private const double MaxSnowIntegrationStepSec = 900.0;
    private const double DdfMmPerDayC = 4.5;
    private const double ASnowMeltMmPerDayCWPerM2 = 0.008;
    private const double SnowSublimationBaseMmPerDayKpa = 0.95;
    private const double SnowSublimationWindCoeffPerMps = 0.45;
    private const double SnowSublimationMaxMmPerDay = 2.2;
    private const double CanopyDiffuseSkyViewFrac = 0.48;
    private const double RoutingLagSec = 7200.0;
    private const double WinterGroundwaterBaseflowFrac = 0.25;

    // Kaimal et al. (1972) / Wieringa (1973) multi-harmonic surface-layer turbulent wind gusts [D].
    // Four incommensurate periods span the energy-containing eddy band (~0.02-0.2 Hz).
    private const double GustPeriod1Sec = 5.3; // [D]
    private const double GustPeriod2Sec = 11.7; // [D]
    private const double GustPeriod3Sec = 23.1; // [D]
    private const double GustPeriod4Sec = 47.0; // [D]
    private const double GustWaveEnvelopeGain = 1.18; // [D] keeps 30 s peaks near nominal amplitude while preserving exact zero mean
    private const double ClearHighGustAmpFrac = 0.12; // [D]
    private const double StormGustAmpFrac = 0.26; // [D] ~+/-24% typical swings at moderate storm winds
    private const double SevereGustAmpFrac = 0.38; // [D] strong +/-38% surges in severe gales/blizzards/monsoons
    private const double ClearHighVeerDeg = 4.0; // [D]
    private const double StormVeerDeg = 9.0; // [D]
    private const double SevereVeerDeg = 14.0; // [D]
    private static readonly double Sin25 = Math.Sin(25.0 * Math.PI / 180.0);
    private static readonly double Cos25 = Math.Cos(25.0 * Math.PI / 180.0);
    private static readonly double[] ChannelWeights = { 0.25, 0.15, 0.15, 0.125, 0.125, 0.20 };

    private static readonly int[] MonthDays = { 31, 28, 31, 30, 31, 30, 31, 31, 30, 31, 30, 31 };
    private static readonly string[] MonthNames =
    {
        "Jan", "Feb", "Mar", "Apr", "May", "Jun",
        "Jul", "Aug", "Sep", "Oct", "Nov", "Dec",
    };

    private readonly int _seed;
    private readonly double _baseElevAslM;
    private readonly double[,] _snowLutSweMeters = new double[SnowLutElevBands, SnowLutChannels];
    private readonly double[] _routedMeltMmPerHour = new double[SnowLutElevBands];
    private readonly double[] _routedRainMmPerHour = new double[SnowLutElevBands];
    private double _startDayOfYear;
    private double _startHourOfDay;
    private double _simTimeSec;
    private double _dayOfYear;
    private double _hourOfDay;
    private double _baseTempC;
    private double _lapseRateCPerKm;
    private double _eccentricityFactor;
    private double _cloudCoverFrac;
    private double _relativeHumidityFrac;
    private double _meanWindSpeedMps;
    private double _windSpeedMps;
    private double _synopticWindDirX = 0.9702957;
    private double _synopticWindDirZ = 0.2419219;
    private double _synopticWindAzimuthRad = 1.8151424;
    private double _precipRateMmPerHour;
    private double _sunDirX;
    private double _sunDirY;
    private double _sunDirZ;
    private double _clearSkyDirectWPerM2;
    private double _lastTempOffsetC;
    private RockiesWeatherOverride _override = RockiesWeatherOverride.Auto;

    public Meter BaseElevAslMeters { get; }
    public Meter SnowLutMinElevAslMeters => Meter.Create(SnowLutMinElevM);
    public Meter SnowLutMaxElevAslMeters => Meter.Create(SnowLutMaxElevM);
    public int SnowpackRevision { get; private set; }
    public int ResetRevision { get; private set; }
    public Second SimTimeSeconds => Second.Create(_simTimeSec);
    public int YearNumber { get; private set; }
    public float DayOfYear => (float)_dayOfYear;
    public HourOfDay HourOfDay => HourOfDay.Hours(_hourOfDay);
    public RockiesSeason Season { get; private set; }
    public RockiesWeatherRegime CurrentRegime { get; private set; }

    public Fraction CloudCoverFrac => Fraction.Of(_cloudCoverFrac);
    public Fraction RelativeHumidityFrac => Fraction.Of(_relativeHumidityFrac);
    public SpeedMps WindSpeedMps => SpeedMps.Mps(Fraction.Of(_windSpeedMps));
    /// <summary>Unit X (+East) component of direction toward which synoptic wind blows.</summary>
    public float SynopticWindDirX => (float)_synopticWindDirX;
    /// <summary>Unit Z (+South, -North) component of direction toward which synoptic wind blows.</summary>
    public float SynopticWindDirZ => (float)_synopticWindDirZ;
    /// <summary>Compass azimuth in radians [0, 2pi) toward which synoptic wind blows (0 = North -Z, pi/2 = East +X).</summary>
    public float SynopticWindAzimuthRad => (float)_synopticWindAzimuthRad;
    public Fraction PrecipRateMmPerHour => Fraction.Of(_precipRateMmPerHour);

    /// <summary>Unit vector pointing toward the sun in world space (+X East, +Y Up, +Z South).</summary>
    public float SunDirX => (float)_sunDirX;
    public float SunDirY => (float)_sunDirY;
    public float SunDirZ => (float)_sunDirZ;
    public Fraction ClearSkyDirectWPerM2 => Fraction.Of(_clearSkyDirectWPerM2);

    public RockiesWeatherOverride Override
    {
        get => _override;
        set
        {
            if (_override == value) return;
            _override = value;
            RecomputeCurrentState();
            SeedRoutedRunoffFromCurrentState();
        }
    }

    private readonly struct RegimeSlot
    {
        internal readonly RockiesWeatherRegime Regime;
        internal readonly float CloudFrac;
        internal readonly float RhFrac;
        internal readonly float WindMps;
        internal readonly float PeakPrecipMmPerHour;
        internal readonly float TempBiasC;
        internal readonly float PhaseOffsetRad;

        internal RegimeSlot(
            RockiesWeatherRegime regime,
            float cloudFrac,
            float rhFrac,
            float windMps,
            float peakPrecipMmPerHour,
            float tempBiasC,
            float phaseOffsetRad)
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
        internal readonly bool IsActive;
        internal readonly float StartHour;
        internal readonly float DurationHours;
        internal readonly float PeakMmPerHour;
        internal readonly float PeakWindMps;

        internal MonsoonEvent(
            bool isActive,
            float startHour,
            float durationHours,
            float peakMmPerHour,
            float peakWindMps)
        {
            IsActive = isActive;
            StartHour = startHour;
            DurationHours = durationHours;
            PeakMmPerHour = peakMmPerHour;
            PeakWindMps = peakWindMps;
        }
    }

    public RockiesWeatherModel(
        int seed = 42,
        Meter? baseElevAslMeters = null,
        float startDayOfYear = DefaultStartDayOfYear,
        float startHourOfDay = DefaultStartHourOfDay)
    {
        _seed = seed;
        BaseElevAslMeters = baseElevAslMeters ?? DefaultBaseElevAslMeters;
        _baseElevAslM = BaseElevAslMeters.Meters().ToDisplayDouble();
        Reset(startDayOfYear, startHourOfDay);
    }

    /// <summary>Resets simulation elapsed time to zero at the specified calendar day and hour.</summary>
    public void Reset(
        float startDayOfYear = DefaultStartDayOfYear,
        float startHourOfDay = DefaultStartHourOfDay)
    {
        if (!float.IsFinite(startDayOfYear))
            throw new ArgumentOutOfRangeException(nameof(startDayOfYear));
        if (!float.IsFinite(startHourOfDay))
            throw new ArgumentOutOfRangeException(nameof(startHourOfDay));

        double wrappedDoy = ((startDayOfYear - 1.0) % DaysPerYear + DaysPerYear) % DaysPerYear + 1.0;
        double wrappedHour = ((startHourOfDay % 24.0) + 24.0) % 24.0;

        _startDayOfYear = wrappedDoy;
        _startHourOfDay = wrappedHour;
        _simTimeSec = 0.0;
        _lastTempOffsetC = 0.0;
        RecomputeCurrentState();
        SeedSnowpackLut();
        SeedRoutedRunoffFromCurrentState();
        SnowpackRevision++;
        ResetRevision++;
    }

    /// <summary>Advances weather simulation time by <paramref name="deltaSec"/>.</summary>
    public void Advance(Second deltaSec) => Advance(deltaSec, TempC.C(0.0));

    /// <summary>
    /// Advances weather simulation time by <paramref name="deltaSec"/> with an additive air-temperature
    /// offset, integrating the 8-band × 6-channel directional snowpack LUT in &lt;= 900 s substeps.
    /// </summary>
    public void Advance(Second deltaSec, TempC tempOffsetC)
    {
        double dt = deltaSec.Seconds().ToDisplayDouble();
        if (!double.IsFinite(dt) || dt < 0.0)
            throw new ArgumentOutOfRangeException(nameof(deltaSec), "Weather delta time must be finite and non-negative.");
        if (dt == 0.0) return;

        double offsetC = tempOffsetC.Celsius().ToDisplayDouble();
        if (!double.IsFinite(offsetC))
            throw new ArgumentOutOfRangeException(nameof(tempOffsetC));
        _lastTempOffsetC = offsetC;

        int steps = Math.Max(1, (int)Math.Ceiling(dt / MaxSnowIntegrationStepSec));
        double stepDt = dt / steps;
        bool anySnowChanged = false;
        for (int i = 0; i < steps; i++)
        {
            _simTimeSec += stepDt;
            RecomputeCurrentState();
            if (StepSnowpackAndRunoff(stepDt, offsetC))
                anySnowChanged = true;
        }

        if (anySnowChanged)
            SnowpackRevision++;
    }

    /// <summary>
    /// Samples directional snow water equivalent (m SWE) blended smoothly across elevation bands,
    /// terrain slope/aspect normal (+X East, +Y Up, +Z South), and subalpine conifer canopy shade.
    /// </summary>
    public Meter SampleSnowSweMeters(
        Meter elevAslMeters,
        Fraction normalXFrac,
        Fraction normalYFrac,
        Fraction normalZFrac,
        Fraction canopyShadeFrac)
        => SampleSnowSweMetersDouble(
            elevAslMeters,
            normalXFrac.ToDisplayDouble(),
            normalYFrac.ToDisplayDouble(),
            normalZFrac.ToDisplayDouble(),
            canopyShadeFrac);

    public Meter SampleSnowSweMeters(
        Meter elevAslMeters,
        float normalX,
        float normalY,
        float normalZ,
        Fraction canopyShadeFrac)
        => SampleSnowSweMetersDouble(elevAslMeters, normalX, normalY, normalZ, canopyShadeFrac);

    private Meter SampleSnowSweMetersDouble(
        Meter elevAslMeters,
        double normalX,
        double normalY,
        double normalZ,
        Fraction canopyShadeFrac)
    {
        double elevM = Math.Clamp(elevAslMeters.Meters().ToDisplayDouble(), SnowLutMinElevM, SnowLutMaxElevM);
        double bandF = (elevM - SnowLutMinElevM) / (SnowLutMaxElevM - SnowLutMinElevM) * (SnowLutElevBands - 1);
        int b0 = Math.Clamp((int)Math.Floor(bandF), 0, SnowLutElevBands - 1);
        int b1 = Math.Min(b0 + 1, SnowLutElevBands - 1);
        double tb = bandF - b0;

        double nx = normalX;
        double ny = normalY;
        double nz = normalZ;
        double lenSq = nx * nx + ny * ny + nz * nz;
        if (lenSq <= 1e-12)
        {
            nx = 0.0;
            ny = 1.0;
            nz = 0.0;
        }
        else if (Math.Abs(lenSq - 1.0) > 1e-4)
        {
            double inv = 1.0 / Math.Sqrt(lenSq);
            nx *= inv;
            ny *= inv;
            nz *= inv;
        }

        double sinSlope = Math.Sqrt(Math.Max(0.0, 1.0 - ny * ny));
        double slopeTilt = Math.Clamp(sinSlope / Sin25, 0.0, 1.0);
        double wS = Math.Max(0.0, nz);
        double wN = Math.Max(0.0, -nz);
        double wE = Math.Max(0.0, nx);
        double wW = Math.Max(0.0, -nx);
        double wSum = wS + wN + wE + wW;

        double shade = Math.Clamp(canopyShadeFrac.ToDisplayDouble(), 0.0, 1.0);

        double swe0 = EvalBandSweMeters(b0, slopeTilt, wS, wN, wE, wW, wSum, shade);
        double swe1 = b1 == b0 ? swe0 : EvalBandSweMeters(b1, slopeTilt, wS, wN, wE, wW, wSum, shade);
        return Meter.Create(Lerp(swe0, swe1, tb));
    }

    /// <summary>
    /// Fills a 48-element row-major buffer (<c>band * 6 + channel</c>) with the current
    /// 8 elevation band × 6 microclimate channel SWE values in meters.
    /// </summary>
    public void FillSnowpackLutSweMeters(float[] destination48)
    {
        if (destination48 is null)
            throw new ArgumentNullException(nameof(destination48));
        if (destination48.Length < SnowLutElevBands * SnowLutChannels)
            throw new ArgumentException($"Destination length must be at least {SnowLutElevBands * SnowLutChannels}.", nameof(destination48));

        for (int b = 0; b < SnowLutElevBands; b++)
        {
            int row = b * SnowLutChannels;
            for (int c = 0; c < SnowLutChannels; c++)
                destination48[row + c] = (float)_snowLutSweMeters[b, c];
        }
    }

    /// <summary>Elevation-adjusted air temperature in Celsius using current Niwot Ridge lapse rate.</summary>
    public TempC SampleAirTempC(Meter elevAslMeters)
    {
        double elevDiffM = elevAslMeters.Meters().ToDisplayDouble() - _baseElevAslM;
        return TempC.C(_baseTempC - _lapseRateCPerKm * elevDiffM * 0.001);
    }

    /// <summary>
    /// Jennings et al. (2018) continental Rockies rain fraction (0 = all snow, 1 = all rain)
    /// using current relative humidity.
    /// </summary>
    public Fraction SampleRainFrac(TempC airTempC) => SampleRainFrac(airTempC, RelativeHumidityFrac);

    /// <summary>
    /// Jennings et al. (2018) continental Rockies rain fraction (0 = all snow, 1 = all rain)
    /// with T50 = clamp(2.2 + (0.65 - RH) * 2.5, 0.6, 3.4) C and +/-1.2 C transition width.
    /// </summary>
    public Fraction SampleRainFrac(TempC airTempC, Fraction relativeHumidityFrac)
        => ComputeRainFrac(airTempC, relativeHumidityFrac);

    /// <summary>Static Jennings et al. (2018) continental rain/snow phase partitioning helper.</summary>
    public static Fraction ComputeRainFrac(TempC airTempC, Fraction relativeHumidityFrac)
    {
        double rh = Math.Clamp(relativeHumidityFrac.ToDisplayDouble(), 0.0, 1.0);
        double t50C = Math.Clamp(2.2 + (0.65 - rh) * 2.5, 0.6, 3.4);
        return Fraction.Of(SmoothStep(t50C - 1.2, t50C + 1.2, airTempC.Celsius().ToDisplayDouble()));
    }

    /// <summary>
    /// Incident direct + isotropic diffuse solar irradiance (W/m^2) on a surface with world normal
    /// (<paramref name="normalX"/>, <paramref name="normalY"/>, <paramref name="normalZ"/>) at
    /// <paramref name="elevAslMeters"/>. Returns 0 at night (SunDirY &lt;= 0).
    /// </summary>
    public Fraction SampleSlopeSolarWPerM2(
        float normalX,
        float normalY,
        float normalZ,
        Meter elevAslMeters)
        => Fraction.Of(SampleSlopeSolarDouble(
            normalX, normalY, normalZ,
            elevAslMeters.Meters().ToDisplayDouble(),
            directTransmittance: 1.0,
            diffuseTransmittance: 1.0));

    public IrradianceWPerM2 SampleSlopeSolarIrradiance(
        Fraction normalXFrac,
        Fraction normalYFrac,
        Fraction normalZFrac,
        Meter elevAslMeters)
        => IrradianceWPerM2.WPerM2(SampleSlopeSolarDouble(
            normalXFrac.ToDisplayDouble(),
            normalYFrac.ToDisplayDouble(),
            normalZFrac.ToDisplayDouble(),
            elevAslMeters.Meters().ToDisplayDouble(),
            directTransmittance: 1.0,
            diffuseTransmittance: 1.0));

    private double SampleSlopeSolarDouble(
        double normalX,
        double normalY,
        double normalZ,
        double elevM,
        double directTransmittance,
        double diffuseTransmittance)
    {
        ComputeSlopeSolarComponents(
            normalX, normalY, normalZ, elevM,
            out double directSlope, out double diffuseSlope, out _);
        return directSlope * directTransmittance + diffuseSlope * diffuseTransmittance;
    }

    internal void SampleSlopeSolarComponents(
        float normalX,
        float normalY,
        float normalZ,
        Meter elevAslMeters,
        out Fraction directSlopeWPerM2,
        out Fraction diffuseSlopeWPerM2,
        out Fraction globalHorizontalWPerM2)
    {
        ComputeSlopeSolarComponents(
            normalX, normalY, normalZ,
            elevAslMeters.Meters().ToDisplayDouble(),
            out double directSlope, out double diffuseSlope, out double globalHorizontal);
        directSlopeWPerM2 = Fraction.Of(directSlope);
        diffuseSlopeWPerM2 = Fraction.Of(diffuseSlope);
        globalHorizontalWPerM2 = Fraction.Of(globalHorizontal);
    }

    private void ComputeSlopeSolarComponents(
        double normalX,
        double normalY,
        double normalZ,
        double elevM,
        out double directSlopeWPerM2,
        out double diffuseSlopeWPerM2,
        out double globalHorizontalWPerM2)
    {
        if (_sunDirY <= 0.0)
        {
            directSlopeWPerM2 = 0.0;
            diffuseSlopeWPerM2 = 0.0;
            globalHorizontalWPerM2 = 0.0;
            return;
        }

        double nx = normalX;
        double ny = normalY;
        double nz = normalZ;
        double lenSq = nx * nx + ny * ny + nz * nz;
        if (lenSq <= 1e-12)
        {
            directSlopeWPerM2 = 0.0;
            diffuseSlopeWPerM2 = 0.0;
            globalHorizontalWPerM2 = 0.0;
            return;
        }

        if (Math.Abs(lenSq - 1.0) > 1e-4)
        {
            double invLen = 1.0 / Math.Sqrt(lenSq);
            nx *= invLen;
            ny *= invLen;
            nz *= invLen;
        }

        double clearDirect = Math.Abs(elevM - _baseElevAslM) < 1e-3
            ? _clearSkyDirectWPerM2
            : ComputeClearSkyDirectWPerM2(elevM, _sunDirY, _eccentricityFactor);

        double cloud = Math.Clamp(_cloudCoverFrac, 0.0, 1.0);
        double cloudTrans = 1.0 - 0.74 * Math.Pow(cloud, 1.5);
        double directNormal = clearDirect * cloudTrans;
        double cosInc = Math.Max(0.0, nx * _sunDirX + ny * _sunDirY + nz * _sunDirZ);

        double clearHorizontal = clearDirect * _sunDirY;
        double diffuseHorizontal = clearHorizontal * (0.14 * (1.0 - 0.35 * cloud) + 0.22 * cloud * cloudTrans);
        double skyViewFrac = 0.5 * (1.0 + Math.Clamp(ny, -1.0, 1.0));

        directSlopeWPerM2 = directNormal * cosInc;
        diffuseSlopeWPerM2 = diffuseHorizontal * skyViewFrac;
        globalHorizontalWPerM2 = directNormal * _sunDirY + diffuseHorizontal;
    }

    public Fraction SamplePrecipRateMmPerHour() => PrecipRateMmPerHour;

    /// <summary>
    /// Free-atmosphere synoptic wind speed scaled smoothly with elevation ASL
    /// (1.0x at 3,022 m Niwot C1 up to ~1.55x on 3,800+ m exposed alpine ridges).
    /// </summary>
    public SpeedMps SampleSynopticWindSpeedAt(Meter elevAslMeters)
    {
        double elevM = elevAslMeters.Meters().ToDisplayDouble();
        double scale = 0.90
            + 0.10 * SmoothStep(2820.0, 3022.0, elevM)
            + 0.55 * SmoothStep(3022.0, 3820.0, elevM);
        return SpeedMps.Mps(Fraction.Of(_windSpeedMps * scale));
    }

    /// <summary>
    /// Samples an <see cref="EnvironmentState"/> directly consumable by <c>ThermalState</c>
    /// and <c>TerrainWorld</c>.
    /// </summary>
    public EnvironmentState SampleEnvironmentAt(
        Meter elevAslMeters,
        float normalX = 0f,
        float normalY = 1f,
        float normalZ = 0f)
    {
        TempC airTempC = SampleAirTempC(elevAslMeters);
        Fraction solar = SampleSlopeSolarWPerM2(normalX, normalY, normalZ, elevAslMeters);
        double rainFrac = ComputeRainFrac(airTempC, RelativeHumidityFrac).ToDisplayDouble();

        // Dry cold snow wets outer shell fabric far less than warm rain or wet sleet.
        double precipFrac = _precipRateMmPerHour <= 0.0
            ? 0.0
            : Math.Clamp(_precipRateMmPerHour * (0.25 + 0.75 * rainFrac) / 10.0, 0.0, 1.0);

        return new EnvironmentState
        {
            AmbientTempC = airTempC,
            WindSpeedMps = SampleSynopticWindSpeedAt(elevAslMeters),
            RelativeHumidityFrac = RelativeHumidityFrac,
            SolarRadiationWPerM2 = solar,
            PrecipitationFrac = Fraction.Of(precipFrac),
        };
    }

    /// <summary>Samples complete atmospheric and precipitation state at a terrain point.</summary>
    public RockiesWeatherSample SampleCell(
        Meter elevAslMeters,
        float normalX = 0f,
        float normalY = 1f,
        float normalZ = 0f)
    {
        TempC airTempC = SampleAirTempC(elevAslMeters);
        Fraction solar = SampleSlopeSolarWPerM2(normalX, normalY, normalZ, elevAslMeters);
        Fraction rainFrac = ComputeRainFrac(airTempC, RelativeHumidityFrac);
        double rFrac = rainFrac.ToDisplayDouble();
        double rainMmH = _precipRateMmPerHour * rFrac;
        double snowMmH = _precipRateMmPerHour * (1.0 - rFrac);

        return new RockiesWeatherSample(
            airTempC: airTempC,
            relativeHumidityFrac: RelativeHumidityFrac,
            solarRadiationWPerM2: solar,
            precipRateMmPerHour: PrecipRateMmPerHour,
            rainRateMmPerHour: Fraction.Of(rainMmH),
            snowSweRateMmPerHour: Fraction.Of(snowMmH),
            rainFrac: rainFrac,
            windSpeedMps: WindSpeedMps,
            cloudCoverFrac: CloudCoverFrac);
    }

    /// <summary>
    /// Stateless, thread-safe meteorological query at an arbitrary signed world timestamp
    /// (including negative pre-Day-0 timestamps such as Oct 1 water-year spin-up) on a flat surface.
    /// Does not mutate live simulation state.
    /// </summary>
    public RockiesWeatherSample SampleAt(
        Meter xMeters,
        Meter zMeters,
        Meter elevAslMeters,
        WorldTimeSeconds worldTime)
        => SampleAt(xMeters, zMeters, elevAslMeters, worldTime, Fraction.Zero, Fraction.One, Fraction.Zero);

    /// <summary>
    /// Stateless, thread-safe meteorological query at an arbitrary signed world timestamp
    /// (including negative pre-Day-0 timestamps such as Oct 1 water-year spin-up) for a terrain point
    /// with world surface normal (<paramref name="normalXFrac"/>, <paramref name="normalYFrac"/>, <paramref name="normalZFrac"/>).
    /// Uses mean synoptic wind scaled by elevation without short-period Kaimal gust aliasing, and does not mutate live state.
    /// </summary>
    public RockiesWeatherSample SampleAt(
        Meter xMeters,
        Meter zMeters,
        Meter elevAslMeters,
        WorldTimeSeconds worldTime,
        Fraction normalXFrac,
        Fraction normalYFrac,
        Fraction normalZFrac)
    {
        _ = xMeters;
        _ = zMeters;

        Fraction worldTimeSec = worldTime.Seconds();
        Fraction absHours = Fraction.Of((_startDayOfYear - 1.0) * 24.0 + _startHourOfDay) + worldTimeSec / Fraction.Of(SecondsPerHour);
        Fraction absDays = absHours / Fraction.Of(24.0);
        long yearIdx = (absDays / Fraction.Of(DaysPerYear)).FloorToLong();
        Fraction daysInYear = absDays - Fraction.Of((double)yearIdx * DaysPerYear);

        Fraction doy = Fraction.One + daysInYear;
        if (doy >= Fraction.Of(366.0))
            doy = Fraction.One;

        Fraction hour = (daysInYear - daysInYear.Floor()) * Fraction.Of(24.0);
        if (hour >= Fraction.Of(24.0) || hour < Fraction.Zero)
            hour = Fraction.Zero;

        RockiesSeason season = GetSeasonForDayOfYear(doy);

        Fraction absTimeSec = absHours * Fraction.Of(SecondsPerHour);
        Fraction cloudCover;
        Fraction rh;
        Fraction baseWindMps;
        Fraction precipMmPerHour;
        Fraction synopticBiasC;

        if (_override == RockiesWeatherOverride.Auto)
        {
            long slotIdx = (absTimeSec / Fraction.Of(SlotDurationSec)).FloorToLong();
            ComputeSlotPair(slotIdx, out RegimeSlot prev, out RegimeSlot cur);

            Fraction inSlotSec = absTimeSec - Fraction.Of((double)slotIdx * SlotDurationSec);
            Fraction blend = SmoothStepFrac(Fraction.Zero, Fraction.Of(TransitionDurationSec), inSlotSec);

            cloudCover = LerpFrac(Fraction.Of(prev.CloudFrac), Fraction.Of(cur.CloudFrac), blend);
            rh = LerpFrac(Fraction.Of(prev.RhFrac), Fraction.Of(cur.RhFrac), blend);
            baseWindMps = LerpFrac(Fraction.Of(prev.WindMps), Fraction.Of(cur.WindMps), blend);

            Fraction curPrecip = ComputeSlotPrecipMmPerHourFrac(cur, inSlotSec);
            Fraction prevPrecip = ComputeSlotPrecipMmPerHourFrac(prev, Fraction.Of(SlotDurationSec));
            precipMmPerHour = LerpFrac(prevPrecip, curPrecip, blend);
            synopticBiasC = LerpFrac(Fraction.Of(prev.TempBiasC), Fraction.Of(cur.TempBiasC), blend);

            Fraction twoPi = Fraction.Of(Math.PI * 2.0);
            Fraction phaseA = ModelMath.HashUnit(_seed, 901) * twoPi;
            Fraction phaseB = ModelMath.HashUnit(_seed, 902) * twoPi;
            synopticBiasC = synopticBiasC
                + Fraction.Of(2.3) * (twoPi * absDays / Fraction.Of(5.4) + phaseA).Sin()
                + Fraction.Of(1.2) * (twoPi * absDays / Fraction.Of(11.3) + phaseB).Sin();

            if (season == RockiesSeason.Summer)
            {
                long absDayIdx = absDays.FloorToLong();
                MonsoonEvent monsoon = GetSummerMonsoonEvent(absDayIdx);
                if (monsoon.IsActive)
                {
                    Fraction startHr = Fraction.Of(monsoon.StartHour);
                    Fraction durHr = Fraction.Of(monsoon.DurationHours);
                    Fraction tEnd = startHr + durHr;
                    Fraction buildup = SmoothStepFrac(startHr - Fraction.Of(0.5), startHr, hour)
                                     * (Fraction.One - SmoothStepFrac(tEnd, tEnd + Fraction.Of(0.5), hour));
                    if (buildup > Fraction.Zero)
                    {
                        cloudCover = Fraction.Max(cloudCover, LerpFrac(cloudCover, Fraction.Of(0.92), buildup));
                        rh = Fraction.Max(rh, LerpFrac(rh, Fraction.Of(0.86), buildup));
                        baseWindMps = Fraction.Max(baseWindMps, LerpFrac(baseWindMps, Fraction.Of(monsoon.PeakWindMps), buildup));
                        synopticBiasC = synopticBiasC - Fraction.Of(1.8) * buildup;
                    }

                    if (hour >= startHr && hour <= tEnd)
                    {
                        Fraction u = (hour - startHr) / durHr;
                        Fraction burstShape = (Fraction.Pi * u).Sin().Pow(Fraction.Of(1.4));
                        Fraction burstRate = Fraction.Of(monsoon.PeakMmPerHour) * burstShape;
                        if (burstRate > Fraction.Of(0.5))
                            precipMmPerHour = Fraction.Max(precipMmPerHour, burstRate);
                    }
                }
            }
        }
        else if (_override == RockiesWeatherOverride.ClearWarm)
        {
            cloudCover = Fraction.Of(0.08);
            rh = Fraction.Of(0.40);
            baseWindMps = Fraction.Of(3.5);
            precipMmPerHour = Fraction.Zero;
            synopticBiasC = Fraction.Of(2.5);
        }
        else if (_override == RockiesWeatherOverride.WinterSnowstorm)
        {
            cloudCover = Fraction.Of(0.94);
            rh = Fraction.Of(0.91);
            baseWindMps = Fraction.Zero;
            Fraction pulse = Fraction.Of(0.5) + Fraction.Of(0.5) * (worldTimeSec / Fraction.Of(2400.0)).Sin();
            precipMmPerHour = Fraction.Of(3.8) + Fraction.Of(1.2) * pulse;
            synopticBiasC = Fraction.Of(-3.5);
        }
        else if (_override == RockiesWeatherOverride.SpringUpslopeStorm)
        {
            cloudCover = Fraction.Of(0.92);
            rh = Fraction.Of(0.90);
            baseWindMps = Fraction.Zero;
            Fraction pulse = Fraction.Of(0.5) + Fraction.Of(0.5) * (worldTimeSec / Fraction.Of(2400.0)).Sin();
            precipMmPerHour = Fraction.Of(5.5) + Fraction.Of(5.0) * pulse;
            synopticBiasC = Fraction.Of(-2.2);
        }
        else if (_override == RockiesWeatherOverride.SummerMonsoonStorm)
        {
            cloudCover = Fraction.Of(0.93);
            rh = Fraction.Of(0.86);
            baseWindMps = Fraction.Of(13.0);
            Fraction pulse = Fraction.Of(0.5) + Fraction.Of(0.5) * (worldTimeSec / Fraction.Of(900.0)).Sin();
            precipMmPerHour = Fraction.Of(20.0) + Fraction.Of(16.0) * pulse;
            synopticBiasC = Fraction.Of(-1.8);
        }
        else if (_override == RockiesWeatherOverride.WindyRidge)
        {
            cloudCover = Fraction.Of(0.16);
            rh = Fraction.Of(0.46);
            baseWindMps = Fraction.Of(12.5);
            precipMmPerHour = Fraction.Zero;
            synopticBiasC = Fraction.Of(-4.0);
        }
        else if (_override == RockiesWeatherOverride.AlpineBlizzard)
        {
            cloudCover = Fraction.Of(0.98);
            rh = Fraction.Of(0.94);
            baseWindMps = Fraction.Of(20.0);
            Fraction pulse = Fraction.Of(0.5) + Fraction.Of(0.5) * (worldTimeSec / Fraction.Of(1800.0)).Sin();
            precipMmPerHour = Fraction.Of(5.5) + Fraction.Of(3.0) * pulse;
            synopticBiasC = Fraction.Of(-6.0);
        }
        else // RockiesWeatherOverride.FreezingNight
        {
            cloudCover = Fraction.Of(0.08);
            rh = Fraction.Of(0.52);
            baseWindMps = Fraction.Of(2.5);
            precipMmPerHour = Fraction.Zero;
            synopticBiasC = Fraction.Zero;
        }

        Fraction annualCos = (Fraction.Of(2.0 * Math.PI) * (doy - Fraction.Of(18.0)) / Fraction.Of(DaysPerYear)).Cos();
        Fraction annualMeanC = Fraction.Of(1.5) - Fraction.Of(10.0) * annualCos;
        Fraction clearDtrC = Fraction.Of(11.5) - Fraction.Of(2.5) * annualCos;
        Fraction effectiveDtrC = clearDtrC * (Fraction.One - Fraction.Of(0.56) * cloudCover);
        Fraction diurnalNorm = ComputeDiurnalWaveFrac(hour);

        Fraction computedBaseTempC = annualMeanC + synopticBiasC + Fraction.Of(0.5) * effectiveDtrC * diurnalNorm;
        Fraction baseTempC = _override switch
        {
            RockiesWeatherOverride.FreezingNight => Fraction.Of(-4.5) + Fraction.Of(0.8) * diurnalNorm,
            RockiesWeatherOverride.WinterSnowstorm => Fraction.Min(computedBaseTempC, Fraction.Of(-4.5) + Fraction.Of(0.5) * diurnalNorm),
            RockiesWeatherOverride.AlpineBlizzard => Fraction.Min(computedBaseTempC, Fraction.Of(-10.5) + Fraction.Of(0.5) * diurnalNorm),
            RockiesWeatherOverride.WindyRidge => Fraction.Min(computedBaseTempC, Fraction.Of(-5.0) + Fraction.Of(0.8) * diurnalNorm),
            RockiesWeatherOverride.SummerMonsoonStorm => Fraction.Max(computedBaseTempC, Fraction.Of(7.5) + Fraction.Of(0.5) * diurnalNorm),
            _ => computedBaseTempC,
        };

        Fraction clearFactor = Fraction.One - Fraction.Of(0.60) * cloudCover;
        Fraction dayPhase = Fraction.Of(0.5) * (diurnalNorm + Fraction.One);
        Fraction lapseRateCPerKm = Fraction.Of(4.6) + Fraction.Of(3.3) * dayPhase * clearFactor + Fraction.Of(1.4) * (Fraction.One - clearFactor);

        Fraction elevM = elevAslMeters.Meters();
        Fraction elevDiffM = elevM - BaseElevAslMeters.Meters();
        TempC airTempC = TempC.C(baseTempC - lapseRateCPerKm * elevDiffM * Fraction.Of(0.001));

        Fraction solar = ComputeSlopeSolarFrac(doy, hour, elevM, cloudCover, normalXFrac, normalYFrac, normalZFrac);
        Fraction clampedRh = rh.Limit01();
        Fraction rainFrac = ComputeRainFrac(airTempC, clampedRh);
        Fraction rainMmH = precipMmPerHour * rainFrac;
        Fraction snowMmH = precipMmPerHour * (Fraction.One - rainFrac);

        Fraction windScale = Fraction.Of(0.90)
            + Fraction.Of(0.10) * SmoothStepFrac(Fraction.Of(2820.0), Fraction.Of(3022.0), elevM)
            + Fraction.Of(0.55) * SmoothStepFrac(Fraction.Of(3022.0), Fraction.Of(3820.0), elevM);
        SpeedMps windMps = SpeedMps.Mps(Fraction.Max(Fraction.Zero, baseWindMps) * windScale);

        return new RockiesWeatherSample(
            airTempC: airTempC,
            relativeHumidityFrac: clampedRh,
            solarRadiationWPerM2: solar,
            precipRateMmPerHour: precipMmPerHour,
            rainRateMmPerHour: rainMmH,
            snowSweRateMmPerHour: snowMmH,
            rainFrac: rainFrac,
            windSpeedMps: windMps,
            cloudCoverFrac: cloudCover.Limit01());
    }

    /// <summary>
    /// Dimensionless seasonal runoff multiplier coupled to the live 8×6 directional Hock snowmelt
    /// and liquid rainfall across upstream elevation bands (with a 2-hour alpine watershed routing lag),
    /// floored at Kahn et al. (2008) groundwater baseflow (~0.25).
    /// </summary>
    public Fraction SampleRunoffMultiplierFrac(Meter elevAslMeters)
    {
        double elevM = elevAslMeters.Meters().ToDisplayDouble();
        double minBandCutoffM = elevM - 180.0;
        double meltWeightedSum = 0.0;
        double rainWeightedSum = 0.0;
        double weightSum = 0.0;

        for (int b = 0; b < SnowLutElevBands; b++)
        {
            double bandElevM = BandElevMeters(b);
            double bandWeight = bandElevM >= minBandCutoffM
                ? 1.0 + 0.35 * SmoothStep(minBandCutoffM, minBandCutoffM + 400.0, bandElevM)
                : 0.20;
            meltWeightedSum += _routedMeltMmPerHour[b] * bandWeight;
            rainWeightedSum += _routedRainMmPerHour[b] * bandWeight;
            weightSum += bandWeight;
        }

        double meanMeltMmH = weightSum > 0.0 ? meltWeightedSum / weightSum : 0.0;
        double meanRainMmH = weightSum > 0.0 ? rainWeightedSum / weightSum : 0.0;

        double snowmeltContrib = 0.16 * meanMeltMmH;
        double rainContrib = meanRainMmH > 0.0 ? 0.24 * Math.Pow(meanRainMmH, 0.88) : 0.0;

        return Fraction.Of(Math.Clamp(WinterGroundwaterBaseflowFrac + snowmeltContrib + rainContrib, 0.20, 2.50));
    }

    /// <summary>
    /// Sturm et al. (2010) Alpine snowpack bulk density (kg/m^3) from depth, day of year, and air temperature,
    /// transitioning smoothly across freeze/thaw [-1.5 C, +3.0 C] and keeping early-autumn storms as fresh pack.
    /// </summary>
    public Fraction ComputeSnowBulkDensityKgPerM3(
        Meter snowDepthMeters,
        float dayOfYear,
        TempC airTempC)
    {
        const double rho0 = 223.7;
        const double rhoMax = 597.5;
        const double k1PerCm = 0.0012;
        const double k2PerDay = 0.0038;

        double wrappedDoy = ((dayOfYear - 1.0) % DaysPerYear + DaysPerYear) % DaysPerYear + 1.0;
        double depthCm = Math.Max(0.0, snowDepthMeters.Meters().ToDisplayDouble()) * 100.0;
        double doyStar;
        if (wrappedDoy >= 230.0)
            doyStar = wrappedDoy - DaysPerYear;
        else if (wrappedDoy > 200.0)
            doyStar = Lerp(wrappedDoy, wrappedDoy - DaysPerYear, SmoothStep(200.0, 230.0, wrappedDoy));
        else
            doyStar = wrappedDoy;

        double expArg = Math.Max(0.0, k1PerCm * depthCm + k2PerDay * doyStar);
        double sturmDensity = rho0 + (rhoMax - rho0) * (1.0 - Math.Exp(-expArg));

        double tempC = airTempC.Celsius().ToDisplayDouble();
        double meltProgress = SmoothStep(-1.5, 3.0, tempC);
        double seasonWeight = SmoothStep(85.0, 95.0, wrappedDoy) * (1.0 - SmoothStep(210.0, 240.0, wrappedDoy));
        double ripeTarget = Math.Clamp(Math.Max(sturmDensity, Math.Max(400.0, sturmDensity + 35.0 * meltProgress)), 400.0, 500.0);
        double blended = Lerp(sturmDensity, ripeTarget, meltProgress * seasonWeight);

        return Fraction.Of(Math.Clamp(blended, rho0, rhoMax));
    }

    /// <summary>Formats current simulation calendar timestamp, e.g. "Yr 1 May 04 14:30".</summary>
    public string FormatDateTimeLabel()
    {
        int doyInt = Math.Clamp((int)Math.Floor(_dayOfYear), 1, 365);
        int remaining = doyInt;
        int monthIndex = 0;
        while (monthIndex < 11 && remaining > MonthDays[monthIndex])
        {
            remaining -= MonthDays[monthIndex];
            monthIndex++;
        }

        int totalMinutes = Math.Clamp((int)Math.Floor(_hourOfDay * 60.0 + 1e-6), 0, 1439);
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
        double absHours = (_startDayOfYear - 1.0) * 24.0 + _startHourOfDay + _simTimeSec / SecondsPerHour;
        double absDays = absHours / 24.0;
        int yearIdx = (int)Math.Floor(absDays / DaysPerYear);
        double daysInYear = absDays - yearIdx * DaysPerYear;

        YearNumber = yearIdx + 1;
        double doy = 1.0 + daysInYear;
        if (doy >= 366.0)
            doy = 1.0;
        _dayOfYear = doy;

        double hour = (daysInYear - Math.Floor(daysInYear)) * 24.0;
        if (hour >= 24.0 || hour < 0.0)
            hour = 0.0;
        _hourOfDay = hour;
        Season = GetSeasonForDayOfYear(_dayOfYear);

        UpdateSolarGeometry();

        double absTimeSec = absHours * SecondsPerHour;
        double synopticBiasC;
        double precipMmPerHour;
        double windDirX;
        double windDirZ;

        if (_override == RockiesWeatherOverride.Auto)
        {
            long slotIdx = (long)Math.Floor(absTimeSec / SlotDurationSec);
            ComputeSlotPair(slotIdx, out RegimeSlot prev, out RegimeSlot cur);

            double inSlotSec = absTimeSec - slotIdx * SlotDurationSec;
            double blend = SmoothStep(0.0, TransitionDurationSec, inSlotSec);

            CurrentRegime = cur.Regime;
            _cloudCoverFrac = Lerp(prev.CloudFrac, cur.CloudFrac, blend);
            _relativeHumidityFrac = Lerp(prev.RhFrac, cur.RhFrac, blend);
            _windSpeedMps = Lerp(prev.WindMps, cur.WindMps, blend);

            ComputeRegimeWindDirection(prev.Regime, absDays, _simTimeSec, out double prevDirX, out double prevDirZ);
            ComputeRegimeWindDirection(cur.Regime, absDays, _simTimeSec, out double curDirX, out double curDirZ);
            windDirX = Lerp(prevDirX, curDirX, blend);
            windDirZ = Lerp(prevDirZ, curDirZ, blend);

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
                long absDayIdx = (long)Math.Floor(absDays);
                MonsoonEvent monsoon = GetSummerMonsoonEvent(absDayIdx);
                if (monsoon.IsActive)
                {
                    double tEnd = monsoon.StartHour + monsoon.DurationHours;
                    double buildup = SmoothStep(monsoon.StartHour - 0.5, monsoon.StartHour, _hourOfDay)
                                   * (1.0 - SmoothStep(tEnd, tEnd + 0.5, _hourOfDay));
                    if (buildup > 0.0)
                    {
                        _cloudCoverFrac = Math.Max(_cloudCoverFrac, Lerp(_cloudCoverFrac, 0.92, buildup));
                        _relativeHumidityFrac = Math.Max(_relativeHumidityFrac, Lerp(_relativeHumidityFrac, 0.86, buildup));
                        _windSpeedMps = Math.Max(_windSpeedMps, Lerp(_windSpeedMps, monsoon.PeakWindMps, buildup));
                        synopticBiasC -= 1.8 * buildup;
                        ComputeRegimeWindDirection(RockiesWeatherRegime.SummerMonsoonStorm, absDays, _simTimeSec, out double monDirX, out double monDirZ);
                        windDirX = Lerp(windDirX, monDirX, buildup);
                        windDirZ = Lerp(windDirZ, monDirZ, buildup);
                    }

                    if (_hourOfDay >= monsoon.StartHour && _hourOfDay <= tEnd)
                    {
                        double u = (_hourOfDay - monsoon.StartHour) / monsoon.DurationHours;
                        double burstShape = Math.Pow(Math.Sin(Math.PI * u), 1.4);
                        double burstRate = monsoon.PeakMmPerHour * burstShape;
                        if (burstRate > 0.5)
                        {
                            CurrentRegime = RockiesWeatherRegime.SummerMonsoonStorm;
                            precipMmPerHour = Math.Max(precipMmPerHour, burstRate);
                        }
                    }
                }
            }
        }
        else if (_override == RockiesWeatherOverride.ClearWarm)
        {
            CurrentRegime = RockiesWeatherRegime.ClearHigh;
            _cloudCoverFrac = 0.08;
            _relativeHumidityFrac = 0.40;
            _windSpeedMps = 3.5;
            precipMmPerHour = 0.0;
            synopticBiasC = 2.5;
            ComputeRegimeWindDirection(CurrentRegime, absDays, _simTimeSec, out windDirX, out windDirZ);
        }
        else if (_override == RockiesWeatherOverride.WinterSnowstorm)
        {
            CurrentRegime = RockiesWeatherRegime.WinterSnowstorm;
            _cloudCoverFrac = 0.94;
            _relativeHumidityFrac = 0.91;
            _windSpeedMps = 0.0; // [D] completely calm heavy snowfall (Kajikawa flutter only)
            double pulse = 0.5 + 0.5 * Math.Sin(_simTimeSec / 2400.0);
            precipMmPerHour = 3.8 + 1.2 * pulse; // [D] 3.8-5.0 mm/h SWE
            synopticBiasC = -3.5;
            ComputeRegimeWindDirection(CurrentRegime, absDays, _simTimeSec, out windDirX, out windDirZ);
        }
        else if (_override == RockiesWeatherOverride.SpringUpslopeStorm)
        {
            CurrentRegime = RockiesWeatherRegime.SpringUpslopeStorm;
            _cloudCoverFrac = 0.92;
            _relativeHumidityFrac = 0.90;
            _windSpeedMps = 0.0; // [D] completely calm non-blizzard upslope storm
            double pulse = 0.5 + 0.5 * Math.Sin(_simTimeSec / 2400.0);
            precipMmPerHour = 5.5 + 5.0 * pulse;
            synopticBiasC = -2.2;
            ComputeRegimeWindDirection(CurrentRegime, absDays, _simTimeSec, out windDirX, out windDirZ);
        }
        else if (_override == RockiesWeatherOverride.SummerMonsoonStorm)
        {
            CurrentRegime = RockiesWeatherRegime.SummerMonsoonStorm;
            _cloudCoverFrac = 0.93;
            _relativeHumidityFrac = 0.86;
            _windSpeedMps = 13.0;
            double pulse = 0.5 + 0.5 * Math.Sin(_simTimeSec / 900.0);
            precipMmPerHour = 20.0 + 16.0 * pulse;
            synopticBiasC = -1.8;
            ComputeRegimeWindDirection(CurrentRegime, absDays, _simTimeSec, out windDirX, out windDirZ);
        }
        else if (_override == RockiesWeatherOverride.WindyRidge)
        {
            CurrentRegime = RockiesWeatherRegime.ClearHigh;
            _cloudCoverFrac = 0.16;
            _relativeHumidityFrac = 0.46;
            _windSpeedMps = 12.5;
            precipMmPerHour = 0.0;
            synopticBiasC = -4.0;
            ComputeRegimeWindDirection(CurrentRegime, absDays, _simTimeSec, out windDirX, out windDirZ);
        }
        else if (_override == RockiesWeatherOverride.AlpineBlizzard)
        {
            CurrentRegime = RockiesWeatherRegime.WinterSnowstorm;
            _cloudCoverFrac = 0.98;
            _relativeHumidityFrac = 0.94;
            _windSpeedMps = 20.0; // [D] sustained heavy Rockies blizzard mean (~45 mph, gusting 26-30 m/s, lulls 14-16 m/s)
            double pulse = 0.5 + 0.5 * Math.Sin(_simTimeSec / 1800.0);
            precipMmPerHour = 5.5 + 3.0 * pulse; // [D] 5.5-8.5 mm/h SWE (NWS Heavy Snow / Front Range blizzard snowband)
            synopticBiasC = -6.0;
            ComputeRegimeWindDirection(CurrentRegime, absDays, _simTimeSec, out windDirX, out windDirZ);
        }
        else // RockiesWeatherOverride.FreezingNight
        {
            CurrentRegime = RockiesWeatherRegime.ClearHigh;
            _cloudCoverFrac = 0.08;
            _relativeHumidityFrac = 0.52;
            _windSpeedMps = 2.5;
            precipMmPerHour = 0.0;
            synopticBiasC = 0.0;
            ComputeRegimeWindDirection(CurrentRegime, absDays, _simTimeSec, out windDirX, out windDirZ);
        }

        double dirLen = Math.Sqrt(windDirX * windDirX + windDirZ * windDirZ);
        if (dirLen > 1e-6)
        {
            _synopticWindDirX = windDirX / dirLen;
            _synopticWindDirZ = windDirZ / dirLen;
        }
        else
        {
            _synopticWindDirX = 1.0;
            _synopticWindDirZ = 0.0;
        }

        // Preserve synoptic mean wind for long-step snowpack integration, then apply real-time
        // Kaimal (1972) / Wieringa (1973) surface-layer turbulent gusts and crosswind veering.
        _meanWindSpeedMps = Math.Max(0.0, _windSpeedMps);
        ApplyKaimalTurbulentGusts(_simTimeSec, ref _windSpeedMps, ref _synopticWindDirX, ref _synopticWindDirZ);

        double rawAz = Math.Atan2(_synopticWindDirX, -_synopticWindDirZ);
        _synopticWindAzimuthRad = rawAz < 0.0 ? rawAz + Math.PI * 2.0 : rawAz;

        _precipRateMmPerHour = precipMmPerHour;

        // Niwot Ridge C1 annual cosine: Jan mean ~ -8.5 C (coldest DOY ~ 18), Jul mean ~ +11.5 C (MAT +1.5 C).
        double annualCos = Math.Cos(2.0 * Math.PI * (_dayOfYear - 18.0) / DaysPerYear);
        double annualMeanC = 1.5 - 10.0 * annualCos;

        // Diurnal temperature range: ~12.5 C clear subalpine (~11-14 C spring/summer, ~9 C deep winter), damped by cloud.
        double clearDtrC = 11.5 - 2.5 * annualCos;
        double effectiveDtrC = clearDtrC * (1.0 - 0.56 * _cloudCoverFrac);
        double diurnalNorm = ComputeDiurnalWave(_hourOfDay);

        double computedBaseTempC = annualMeanC + synopticBiasC + 0.5 * effectiveDtrC * diurnalNorm;
        _baseTempC = _override switch
        {
            RockiesWeatherOverride.FreezingNight => -4.5 + 0.8 * diurnalNorm,
            RockiesWeatherOverride.WinterSnowstorm => Math.Min(computedBaseTempC, -4.5 + 0.5 * diurnalNorm),
            RockiesWeatherOverride.AlpineBlizzard => Math.Min(computedBaseTempC, -10.5 + 0.5 * diurnalNorm),
            RockiesWeatherOverride.WindyRidge => Math.Min(computedBaseTempC, -5.0 + 0.8 * diurnalNorm),
            RockiesWeatherOverride.SummerMonsoonStorm => Math.Max(computedBaseTempC, 7.5 + 0.5 * diurnalNorm),
            _ => computedBaseTempC,
        };

        // Environmental lapse rate: ~6.5 C/km mean (C1 +1.5 C -> D1 -3.2 C), steeper clear day (~7.8 C/km), flatter night (~4.5 C/km).
        double clearFactor = 1.0 - 0.60 * _cloudCoverFrac;
        double dayPhase = 0.5 * (diurnalNorm + 1.0);
        _lapseRateCPerKm = 4.6 + 3.3 * dayPhase * clearFactor + 1.4 * (1.0 - clearFactor);
    }

    private void ComputeRegimeWindDirection(
        RockiesWeatherRegime regime,
        double absDays,
        double simTimeSec,
        out double dirX,
        out double dirZ)
    {
        double p1 = HashUnit(_seed, 911) * Math.PI * 2.0;
        double p2 = HashUnit(_seed, 912) * Math.PI * 2.0;
        double driftDeg = Math.Clamp(
            25.0 * (0.65 * Math.Sin(2.0 * Math.PI * absDays / 6.2 + p1)
                  + 0.35 * Math.Sin(2.0 * Math.PI * absDays / 13.7 + p2)),
            -25.0,
            25.0);

        double towardAzDeg;
        if (regime == RockiesWeatherRegime.SpringUpslopeStorm)
        {
            // Front Range easterly / ENE upslope blowing from East (+X) toward West (-X).
            towardAzDeg = 252.0 + 0.6 * driftDeg;
        }
        else if (regime == RockiesWeatherRegime.SummerMonsoonStorm)
        {
            // Gusty convective outflow shifting continuously with storm phase.
            long absDayIdx = (long)Math.Floor(absDays);
            int outflowSalt = unchecked((int)(absDayIdx * 17L) ^ (int)((absDayIdx >> 32) * 16777619L) + 913);
            double baseOutflowDeg = HashUnit(_seed, outflowSalt) * 360.0;
            double swingPhase = HashUnit(_seed, 914) * Math.PI * 2.0;
            towardAzDeg = baseOutflowDeg + 65.0 * Math.Sin(simTimeSec / 720.0 + swingPhase);
        }
        else
        {
            // Prevailing Rockies Westerly / WNW blowing from West (-X) toward East (+X, ~ESE).
            towardAzDeg = 104.0 + driftDeg;
        }

        double azRad = towardAzDeg * (Math.PI / 180.0);
        dirX = Math.Sin(azRad);
        dirZ = -Math.Cos(azRad);
    }

    private void ApplyKaimalTurbulentGusts(
        double simTimeSec,
        ref double windSpeedMps,
        ref double dirX,
        ref double dirZ)
    {
        // Smoothly scale gust turbulence intensity and crosswind veering with mean synoptic wind speed
        // so slot transitions in Auto mode have zero discontinuities and calm snowfalls stay gentle [D].
        double meanWindMps = Math.Max(0.0, windSpeedMps);
        double moderateRamp = SmoothStep(3.0, 9.0, meanWindMps);
        double severeRamp = SmoothStep(9.0, 12.5, meanWindMps);
        double gustAmpFrac = Lerp(
            Lerp(ClearHighGustAmpFrac, StormGustAmpFrac, moderateRamp),
            SevereGustAmpFrac,
            severeRamp);
        double veerDeg = Lerp(
            Lerp(ClearHighVeerDeg, StormVeerDeg, moderateRamp),
            SevereVeerDeg,
            severeRamp);

        double twoPi = Math.PI * 2.0;
        double p1 = HashUnit(_seed, 921) * twoPi;
        double p2 = HashUnit(_seed, 922) * twoPi;
        double p3 = HashUnit(_seed, 923) * twoPi;
        double p4 = HashUnit(_seed, 924) * twoPi;

        double speedWave = 0.14 * Math.Sin(twoPi * simTimeSec / GustPeriod1Sec + p1)
                         + 0.24 * Math.Sin(twoPi * simTimeSec / GustPeriod2Sec + p2)
                         + 0.32 * Math.Sin(twoPi * simTimeSec / GustPeriod3Sec + p3)
                         + 0.30 * Math.Sin(twoPi * simTimeSec / GustPeriod4Sec + p4);
        double gustFactor = Math.Max(0.0, 1.0 + gustAmpFrac * GustWaveEnvelopeGain * speedWave);
        windSpeedMps = Math.Max(0.0, windSpeedMps) * gustFactor;

        double v1 = HashUnit(_seed, 931) * twoPi;
        double v2 = HashUnit(_seed, 932) * twoPi;
        double v3 = HashUnit(_seed, 933) * twoPi;
        double v4 = HashUnit(_seed, 934) * twoPi;

        double veerWave = 0.16 * Math.Sin(twoPi * simTimeSec / GustPeriod1Sec + v1)
                        + 0.26 * Math.Sin(twoPi * simTimeSec / GustPeriod2Sec + v2)
                        + 0.30 * Math.Sin(twoPi * simTimeSec / GustPeriod3Sec + v3)
                        + 0.28 * Math.Sin(twoPi * simTimeSec / GustPeriod4Sec + v4);
        double veerRad = veerDeg * GustWaveEnvelopeGain * veerWave * (Math.PI / 180.0);
        double cosV = Math.Cos(veerRad);
        double sinV = Math.Sin(veerRad);
        double rotX = dirX * cosV - dirZ * sinV;
        double rotZ = dirX * sinV + dirZ * cosV;
        dirX = rotX;
        dirZ = rotZ;
    }

    private void UpdateSolarGeometry()
    {
        double latRad = LatitudeDeg * (Math.PI / 180.0);
        double declDeg = 23.44 * Math.Sin(2.0 * Math.PI * (284.0 + _dayOfYear) / DaysPerYear);
        double declRad = declDeg * (Math.PI / 180.0);
        double hourAngleRad = (_hourOfDay - 12.0) * 15.0 * (Math.PI / 180.0);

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
        _sunDirX = x * invLen;
        _sunDirY = y * invLen;
        _sunDirZ = z * invLen;

        _eccentricityFactor = 1.0 + 0.033 * Math.Cos(2.0 * Math.PI * _dayOfYear / DaysPerYear);
        _clearSkyDirectWPerM2 = _sunDirY > 0.0
            ? ComputeClearSkyDirectWPerM2(_baseElevAslM, _sunDirY, _eccentricityFactor)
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

    private MonsoonEvent GetSummerMonsoonEvent(long absDayIdx)
    {
        int saltBase = unchecked((int)(absDayIdx * 13L) ^ (int)((absDayIdx >> 32) * 16777619L));
        double r0 = HashUnit(_seed, unchecked(saltBase + 701));
        if (r0 >= 0.28)
            return default;

        double r1 = HashUnit(_seed, unchecked(saltBase + 702));
        double r2 = HashUnit(_seed, unchecked(saltBase + 703));
        double r3 = HashUnit(_seed, unchecked(saltBase + 704));
        double r4 = HashUnit(_seed, unchecked(saltBase + 705));

        float durationHours = (float)(0.55 + 0.95 * r2); // 33 to 90 min
        float startHour = (float)(13.0 + (18.0 - durationHours - 13.0) * r1);
        float peakMmPerHour = (float)(15.0 + 25.0 * (r3 * r3)); // 15 to 40 mm/h
        float peakWindMps = (float)(10.0 + 6.0 * r4);

        return new MonsoonEvent(true, startHour, durationHours, peakMmPerHour, peakWindMps);
    }

    private double HashSlotUnit(long slotIdx, int channel)
    {
        int salt = unchecked((int)(slotIdx * 5L + channel) ^ (int)((slotIdx >> 32) * 16777619L));
        return HashUnit(_seed, salt);
    }

    private static RockiesSeason GetSlotSeason(long slotIdx)
    {
        double slotMidDays = (slotIdx * SlotDurationSec + 0.5 * SlotDurationSec) / SecondsPerDay;
        double wrappedDays = ((slotMidDays % DaysPerYear) + DaysPerYear) % DaysPerYear;
        return GetSeasonForDayOfYear(wrappedDays + 1.0);
    }

    /// <summary>
    /// Stateless, exact-coalescing signed-slot Markov evaluation (Propp-Wilson CFTP over the
    /// 4 synoptic regimes) with zero clamping at slot 0 and exact C0 continuity across every
    /// boundary (including -1 -&gt; 0 -&gt; +1).
    /// </summary>
    private RockiesWeatherRegime ComputeStationaryRegime(long targetSlot)
    {
        int window = 8;
        while (window <= 64)
        {
            long start = targetSlot - window;
            RockiesWeatherRegime s0 = RockiesWeatherRegime.ClearHigh;
            RockiesWeatherRegime s1 = RockiesWeatherRegime.PartlyCloudy;
            RockiesWeatherRegime s2 = RockiesWeatherRegime.WinterSnowstorm;
            RockiesWeatherRegime s3 = RockiesWeatherRegime.SpringUpslopeStorm;

            for (long s = start; s <= targetSlot; s++)
            {
                RockiesSeason season = GetSlotSeason(s);
                double r0 = HashSlotUnit(s, 0);
                s0 = PickRegime(season, s0, r0);
                s1 = PickRegime(season, s1, r0);
                s2 = PickRegime(season, s2, r0);
                s3 = PickRegime(season, s3, r0);
            }

            if (s0 == s1 && s1 == s2 && s2 == s3)
                return s0;

            window *= 2;
        }

        RockiesWeatherRegime fallback = RockiesWeatherRegime.ClearHigh;
        for (long s = targetSlot - 64; s <= targetSlot; s++)
            fallback = PickRegime(GetSlotSeason(s), fallback, HashSlotUnit(s, 0));
        return fallback;
    }

    private void ComputeSlotPair(long slotIdx, out RegimeSlot prev, out RegimeSlot cur)
    {
        RockiesWeatherRegime prevRegime = ComputeStationaryRegime(slotIdx - 1);
        prev = BuildRegimeSlot(slotIdx - 1, prevRegime);

        RockiesSeason curSeason = GetSlotSeason(slotIdx);
        double r0 = HashSlotUnit(slotIdx, 0);
        RockiesWeatherRegime curRegime = PickRegime(curSeason, prevRegime, r0);
        cur = BuildRegimeSlot(slotIdx, curRegime);
    }

    private RegimeSlot BuildRegimeSlot(long slotIdx, RockiesWeatherRegime regime)
    {
        double r1 = HashSlotUnit(slotIdx, 1);
        double r2 = HashSlotUnit(slotIdx, 2);
        double r3 = HashSlotUnit(slotIdx, 3);
        double r4 = HashSlotUnit(slotIdx, 4);

        double slotMidDays = (slotIdx * SlotDurationSec + 0.5 * SlotDurationSec) / SecondsPerDay;
        RockiesSeason slotSeason = GetSlotSeason(slotIdx);

        // Emergent continuous synoptic wind driven by an independent multi-day pressure-gradient wave
        // plus mesoscale slot variability [D], decoupled from precipitation regime so snowfalls span
        // windless calm powder (0.0-2.5 m/s), breezy snow (4-9 m/s), and emergent blizzards (14-21.5 m/s).
        double pressureGrad = SampleSynopticPressureGradientFrac(slotMidDays);
        double windExposure = Math.Clamp(0.65 * pressureGrad + 0.35 * r3, 0.0, 1.0);
        double activeExposure = Math.Clamp((windExposure - 0.14) / 0.86, 0.0, 1.0); // [D] calm deadband reaching 0 m/s
        bool strongJetSeason = slotSeason == RockiesSeason.Winter || slotSeason == RockiesSeason.Spring;
        double emergentWindMps = strongJetSeason
            ? 6.5 * activeExposure + 15.0 * Math.Pow(activeExposure, 2.3)
            : 5.0 * activeExposure + 9.0 * Math.Pow(activeExposure, 2.3);

        return regime switch
        {
            RockiesWeatherRegime.ClearHigh => new RegimeSlot(
                RockiesWeatherRegime.ClearHigh,
                cloudFrac: (float)(0.04 + 0.12 * r1),
                rhFrac: (float)(slotSeason == RockiesSeason.Summer ? 0.34 + 0.16 * r2 : 0.40 + 0.16 * r2),
                windMps: (float)emergentWindMps,
                peakPrecipMmPerHour: 0.0f,
                tempBiasC: (float)(-0.3 + 0.9 * r4),
                phaseOffsetRad: (float)(r2 * Math.PI * 2.0)),

            RockiesWeatherRegime.PartlyCloudy => new RegimeSlot(
                RockiesWeatherRegime.PartlyCloudy,
                cloudFrac: (float)(0.34 + 0.26 * r1),
                rhFrac: (float)(0.50 + 0.18 * r2),
                windMps: (float)emergentWindMps,
                peakPrecipMmPerHour: (float)(slotSeason == RockiesSeason.Autumn ? 0.25 * r4 : 0.45 * r4),
                tempBiasC: (float)(-0.4 + 0.8 * r4),
                phaseOffsetRad: (float)(r2 * Math.PI * 2.0)),

            RockiesWeatherRegime.WinterSnowstorm => new RegimeSlot(
                RockiesWeatherRegime.WinterSnowstorm,
                cloudFrac: (float)(0.86 + 0.12 * r1),
                rhFrac: (float)(0.84 + 0.12 * r2),
                windMps: (float)emergentWindMps,
                peakPrecipMmPerHour: (float)(1.6 + 3.4 * r4), // 1.6 - 5.0 mm/h SWE [D]
                tempBiasC: (float)(-2.8 + 1.2 * r1),
                phaseOffsetRad: (float)(r2 * Math.PI * 2.0)),

            _ => new RegimeSlot( // SpringUpslopeStorm
                RockiesWeatherRegime.SpringUpslopeStorm,
                cloudFrac: (float)(0.85 + 0.13 * r1),
                rhFrac: (float)(0.85 + 0.12 * r2),
                windMps: (float)emergentWindMps,
                peakPrecipMmPerHour: (float)(4.5 + 7.5 * r4), // ramps 2.0 - 12.0 mm/h
                tempBiasC: (float)(-2.6 + 1.0 * r1),
                phaseOffsetRad: (float)(r2 * Math.PI * 2.0))
        };
    }

    private double SampleSynopticPressureGradientFrac(double absDays)
    {
        double twoPi = Math.PI * 2.0;
        double p1 = HashUnit(_seed, 941) * twoPi;
        double p2 = HashUnit(_seed, 942) * twoPi;
        double p3 = HashUnit(_seed, 943) * twoPi;
        double wave = 0.45 * Math.Sin(twoPi * absDays / 2.7 + p1)
                    + 0.35 * Math.Sin(twoPi * absDays / 6.1 + p2)
                    + 0.20 * Math.Sin(twoPi * absDays / 13.4 + p3);
        return Math.Clamp(0.5 + 0.72 * wave, 0.0, 1.0);
    }

    private static RockiesWeatherRegime PickRegime(
        RockiesSeason season,
        RockiesWeatherRegime prev,
        double r0)
    {
        return season switch
        {
            RockiesSeason.Winter => prev switch
            {
                RockiesWeatherRegime.ClearHigh => r0 < 0.75 ? RockiesWeatherRegime.ClearHigh : RockiesWeatherRegime.PartlyCloudy,
                RockiesWeatherRegime.PartlyCloudy => r0 < 0.51 ? RockiesWeatherRegime.ClearHigh
                                                  : (r0 < 0.93 ? RockiesWeatherRegime.PartlyCloudy : RockiesWeatherRegime.WinterSnowstorm),
                RockiesWeatherRegime.WinterSnowstorm => r0 < 0.55 ? RockiesWeatherRegime.WinterSnowstorm
                                                     : (r0 < 0.88 ? RockiesWeatherRegime.PartlyCloudy : RockiesWeatherRegime.ClearHigh),
                _ => r0 < 0.50 ? RockiesWeatherRegime.PartlyCloudy : RockiesWeatherRegime.ClearHigh
            },

            RockiesSeason.Spring => prev switch
            {
                RockiesWeatherRegime.ClearHigh => r0 < 0.77 ? RockiesWeatherRegime.ClearHigh : RockiesWeatherRegime.PartlyCloudy,
                RockiesWeatherRegime.PartlyCloudy => r0 < 0.55 ? RockiesWeatherRegime.ClearHigh
                                                  : (r0 < 0.955 ? RockiesWeatherRegime.PartlyCloudy : RockiesWeatherRegime.SpringUpslopeStorm),
                RockiesWeatherRegime.SpringUpslopeStorm => r0 < 0.65 ? RockiesWeatherRegime.SpringUpslopeStorm
                                                        : (r0 < 0.90 ? RockiesWeatherRegime.PartlyCloudy : RockiesWeatherRegime.ClearHigh),
                _ => r0 < 0.55 ? RockiesWeatherRegime.PartlyCloudy : RockiesWeatherRegime.ClearHigh
            },

            RockiesSeason.Summer => prev switch
            {
                RockiesWeatherRegime.ClearHigh => r0 < 0.74 ? RockiesWeatherRegime.ClearHigh : RockiesWeatherRegime.PartlyCloudy,
                _ => r0 < 0.58 ? RockiesWeatherRegime.ClearHigh : RockiesWeatherRegime.PartlyCloudy
            },

            _ => prev switch // Autumn: predominantly clear, cool, dry transition
            {
                RockiesWeatherRegime.ClearHigh => r0 < 0.82 ? RockiesWeatherRegime.ClearHigh : RockiesWeatherRegime.PartlyCloudy,
                RockiesWeatherRegime.PartlyCloudy => r0 < 0.68 ? RockiesWeatherRegime.ClearHigh
                                                  : (r0 < 0.985 ? RockiesWeatherRegime.PartlyCloudy : RockiesWeatherRegime.WinterSnowstorm),
                RockiesWeatherRegime.WinterSnowstorm => r0 < 0.30 ? RockiesWeatherRegime.WinterSnowstorm : RockiesWeatherRegime.PartlyCloudy,
                _ => r0 < 0.65 ? RockiesWeatherRegime.ClearHigh : RockiesWeatherRegime.PartlyCloudy
            }
        };
    }

    private static double ComputeSlotPrecipMmPerHour(RegimeSlot slot, double inSlotSec)
    {
        if (slot.Regime == RockiesWeatherRegime.ClearHigh)
            return 0.0;

        double u = Math.Clamp(inSlotSec / SlotDurationSec, 0.0, 1.0);
        if (slot.Regime == RockiesWeatherRegime.PartlyCloudy)
        {
            double pulse = Math.Max(0.0, Math.Sin(u * Math.PI * 2.0 + slot.PhaseOffsetRad));
            return slot.PeakPrecipMmPerHour * pulse;
        }

        if (slot.Regime == RockiesWeatherRegime.WinterSnowstorm)
        {
            double wave = 0.65 + 0.35 * Math.Sin(u * Math.PI * 2.0 + slot.PhaseOffsetRad);
            double rate = 1.5 + (slot.PeakPrecipMmPerHour - 1.5) * wave;
            return Math.Clamp(rate, 1.5, 5.0);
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

    private static double HashUnit(int seed, int salt) => ModelMath.HashUnit(seed, salt).ToDisplayDouble();

    private static double SmoothStep(double e0, double e1, double x)
    {
        double u = Math.Clamp((x - e0) / (e1 - e0), 0.0, 1.0);
        return u * u * (3.0 - 2.0 * u);
    }

    private static double Lerp(double a, double b, double t) => a + (b - a) * t;

    private static Fraction SmoothStepFrac(Fraction e0, Fraction e1, Fraction x)
    {
        Fraction u = ((x - e0) / (e1 - e0)).Limit01();
        return u * u * (Fraction.Of(3.0) - Fraction.Of(2.0) * u);
    }

    private static Fraction LerpFrac(Fraction a, Fraction b, Fraction t) => a + (b - a) * t;

    private static RockiesSeason GetSeasonForDayOfYear(Fraction dayOfYear)
    {
        int doy = Math.Clamp(dayOfYear.FloorToInt(), 1, 365);
        if (doy <= 90 || doy >= 305)
            return RockiesSeason.Winter;
        if (doy <= 181)
            return RockiesSeason.Spring;
        if (doy <= 243)
            return RockiesSeason.Summer;
        return RockiesSeason.Autumn;
    }

    private static Fraction ComputeSlotPrecipMmPerHourFrac(RegimeSlot slot, Fraction inSlotSec)
    {
        if (slot.Regime == RockiesWeatherRegime.ClearHigh)
            return Fraction.Zero;

        Fraction u = (inSlotSec / Fraction.Of(SlotDurationSec)).Limit01();
        Fraction phase = Fraction.Of(slot.PhaseOffsetRad);
        Fraction peak = Fraction.Of(slot.PeakPrecipMmPerHour);
        Fraction twoPi = Fraction.Of(Math.PI * 2.0);

        if (slot.Regime == RockiesWeatherRegime.PartlyCloudy)
        {
            Fraction pulse = Fraction.Max(Fraction.Zero, (u * twoPi + phase).Sin());
            return peak * pulse;
        }

        if (slot.Regime == RockiesWeatherRegime.WinterSnowstorm)
        {
            Fraction wave = Fraction.Of(0.65) + Fraction.Of(0.35) * (u * twoPi + phase).Sin();
            Fraction rate = Fraction.Of(1.5) + (peak - Fraction.Of(1.5)) * wave;
            return rate.LimitTo(Fraction.Of(1.5), Fraction.Of(5.0));
        }

        Fraction envelope = (u * Fraction.Pi).Sin();
        Fraction squall = Fraction.Of(0.5) + Fraction.Of(0.5) * (u * Fraction.Of(Math.PI * 3.0) + phase).Sin();
        Fraction upslopeRate = Fraction.Of(2.0) + (peak - Fraction.Of(2.0)) * (Fraction.Of(0.65) * envelope + Fraction.Of(0.35) * squall);
        return upslopeRate.LimitTo(Fraction.Of(2.0), Fraction.Of(12.0));
    }

    private static Fraction ComputeDiurnalWaveFrac(Fraction hour)
    {
        Fraction h = hour - (hour / Fraction.Of(24.0)).Floor() * Fraction.Of(24.0);
        if (h >= Fraction.Of(5.0) && h <= Fraction.Of(15.0))
        {
            Fraction u = (h - Fraction.Of(5.0)) / Fraction.Of(10.0);
            return -(Fraction.Pi * u).Cos();
        }

        Fraction elapsed = h > Fraction.Of(15.0) ? h - Fraction.Of(15.0) : h + Fraction.Of(9.0);
        Fraction uCool = elapsed / Fraction.Of(14.0);
        return (Fraction.Pi * uCool).Cos();
    }

    private static Fraction ComputeSlopeSolarFrac(
        Fraction doy,
        Fraction hour,
        Fraction elevM,
        Fraction cloudCover,
        Fraction normalX,
        Fraction normalY,
        Fraction normalZ)
    {
        Fraction degToRad = Fraction.Of(Math.PI / 180.0);
        Fraction latRad = Fraction.Of(LatitudeDeg) * degToRad;
        Fraction declDeg = Fraction.Of(23.44) * (Fraction.Of(2.0 * Math.PI) * (Fraction.Of(284.0) + doy) / Fraction.Of(DaysPerYear)).Sin();
        Fraction declRad = declDeg * degToRad;
        Fraction hourAngleRad = (hour - Fraction.Of(12.0)) * Fraction.Of(15.0) * degToRad;

        Fraction sinLat = latRad.Sin();
        Fraction cosLat = latRad.Cos();
        Fraction sinDec = declRad.Sin();
        Fraction cosDec = declRad.Cos();
        Fraction sinHa = hourAngleRad.Sin();
        Fraction cosHa = hourAngleRad.Cos();

        Fraction sx = -cosDec * sinHa;
        Fraction sy = sinLat * sinDec + cosLat * cosDec * cosHa;
        Fraction sz = sinLat * cosDec * cosHa - cosLat * sinDec;

        Fraction sunInvLen = Fraction.One / (sx * sx + sy * sy + sz * sz).Sqrt();
        Fraction sunX = sx * sunInvLen;
        Fraction sunY = sy * sunInvLen;
        Fraction sunZ = sz * sunInvLen;

        if (sunY <= Fraction.Zero)
            return Fraction.Zero;

        Fraction nx = normalX;
        Fraction ny = normalY;
        Fraction nz = normalZ;
        Fraction lenSq = nx * nx + ny * ny + nz * nz;
        if (lenSq <= Fraction.Of(1e-12))
            return Fraction.Zero;

        if ((lenSq - Fraction.One).Abs() > Fraction.Of(1e-4))
        {
            Fraction invLen = Fraction.One / lenSq.Sqrt();
            nx = nx * invLen;
            ny = ny * invLen;
            nz = nz * invLen;
        }

        Fraction ecc = Fraction.One + Fraction.Of(0.033) * (Fraction.Of(2.0 * Math.PI) * doy / Fraction.Of(DaysPerYear)).Cos();
        Fraction pressureRatio = (-elevM / Fraction.Of(ScaleHeightMeters)).Exp();
        Fraction airMassExp = pressureRatio / Fraction.Max(Fraction.Of(0.08), sunY);
        Fraction clearDirect = Fraction.Of(SolarConstantWPerM2) * ecc * Fraction.Of(0.75).Pow(airMassExp);

        Fraction cloud = cloudCover.Limit01();
        Fraction cloudTrans = Fraction.One - Fraction.Of(0.74) * cloud.Pow(Fraction.Of(1.5));
        Fraction directNormal = clearDirect * cloudTrans;
        Fraction cosInc = Fraction.Max(Fraction.Zero, nx * sunX + ny * sunY + nz * sunZ);

        Fraction clearHorizontal = clearDirect * sunY;
        Fraction diffuseHorizontal = clearHorizontal * (Fraction.Of(0.14) * (Fraction.One - Fraction.Of(0.35) * cloud) + Fraction.Of(0.22) * cloud * cloudTrans);
        Fraction skyViewFrac = Fraction.Of(0.5) * (Fraction.One + ny.LimitTo(Fraction.Of(-1.0), Fraction.One));

        return directNormal * cosInc + diffuseHorizontal * skyViewFrac;
    }

    private static double BandElevMeters(int bandIndex)
        => SnowLutMinElevM + bandIndex * ((SnowLutMaxElevM - SnowLutMinElevM) / (SnowLutElevBands - 1));

    private static void GetChannelBasis(
        int channel,
        out double nx,
        out double ny,
        out double nz,
        out double directTrans,
        out double diffuseTrans,
        out double windMult,
        out double snowThroughfallMult)
    {
        switch (channel)
        {
            case 1: // OpenSouth (25 deg south-facing, +Z = South)
                nx = 0.0;
                ny = Cos25;
                nz = Sin25;
                directTrans = 1.0;
                diffuseTrans = 1.0;
                windMult = 1.0;
                snowThroughfallMult = 1.0;
                break;
            case 2: // OpenNorth (25 deg north-facing, -Z = North)
                nx = 0.0;
                ny = Cos25;
                nz = -Sin25;
                directTrans = 1.0;
                diffuseTrans = 1.0;
                windMult = 1.0;
                snowThroughfallMult = 1.0;
                break;
            case 3: // OpenEast (25 deg east-facing, +X = East, morning sun)
                nx = Sin25;
                ny = Cos25;
                nz = 0.0;
                directTrans = 1.0;
                diffuseTrans = 1.0;
                windMult = 1.0;
                snowThroughfallMult = 1.0;
                break;
            case 4: // OpenWest (25 deg west-facing, -X = West, warm afternoon sun)
                nx = -Sin25;
                ny = Cos25;
                nz = 0.0;
                directTrans = 1.0;
                diffuseTrans = 1.0;
                windMult = 1.0;
                snowThroughfallMult = 1.0;
                break;
            case 5: // CanopyShaded (flat under dense subalpine conifer canopy)
                nx = 0.0;
                ny = 1.0;
                nz = 0.0;
                directTrans = CanopySolarTransmittanceFrac;
                diffuseTrans = CanopyDiffuseSkyViewFrac;
                windMult = CanopyWindAttenuationFrac;
                snowThroughfallMult = CanopySnowInterceptionPassFrac;
                break;
            default: // 0: OpenFlat
                nx = 0.0;
                ny = 1.0;
                nz = 0.0;
                directTrans = 1.0;
                diffuseTrans = 1.0;
                windMult = 1.0;
                snowThroughfallMult = 1.0;
                break;
        }
    }

    private double EvalBandSweMeters(
        int band,
        double slopeTilt,
        double wS,
        double wN,
        double wE,
        double wW,
        double wSum,
        double shade)
    {
        double sweFlat = _snowLutSweMeters[band, 0];
        double sweOpen;
        if (slopeTilt > 1e-6 && wSum > 1e-6)
        {
            double sweSlope = (wS * _snowLutSweMeters[band, 1]
                             + wN * _snowLutSweMeters[band, 2]
                             + wE * _snowLutSweMeters[band, 3]
                             + wW * _snowLutSweMeters[band, 4]) / wSum;
            sweOpen = Lerp(sweFlat, sweSlope, slopeTilt);
        }
        else
        {
            sweOpen = sweFlat;
        }

        return Lerp(sweOpen, _snowLutSweMeters[band, 5], shade);
    }

    private void SeedSnowpackLut()
    {
        double doy = _dayOfYear;
        for (int b = 0; b < SnowLutElevBands; b++)
        {
            double elevM = BandElevMeters(b);
            double elevFrac = Math.Clamp((elevM - SnowLutMinElevM) / (SnowLutMaxElevM - SnowLutMinElevM), 0.0, 1.0);

            // Niwot SNOTEL #663 (3,021 m): ~381 mm median peak SWE; alpine D1 (3,739 m): ~550-580+ mm.
            double peakSweM = 0.29 + 0.35 * Math.Pow(elevFrac, 0.85);
            double peakDoy = 96.0 + 32.0 * elevFrac;
            double startAccumDoy = 305.0 - 20.0 * elevFrac;
            double meltOutDoy = 152.0 + 64.0 * elevFrac;

            double flatSweM;
            double meltProgress;
            if (doy >= startAccumDoy || doy <= peakDoy)
            {
                double accumSpan = (peakDoy + DaysPerYear) - startAccumDoy;
                double daysIn = doy >= startAccumDoy ? doy - startAccumDoy : doy + DaysPerYear - startAccumDoy;
                double u = Math.Clamp(daysIn / accumSpan, 0.0, 1.0);
                flatSweM = peakSweM * Math.Pow(u, 1.15);
                meltProgress = SmoothStep(peakDoy - 14.0, peakDoy, doy) * 0.25;
            }
            else if (doy < meltOutDoy)
            {
                double u = Math.Clamp((doy - peakDoy) / Math.Max(1.0, meltOutDoy - peakDoy), 0.0, 1.0);
                flatSweM = peakSweM * (1.0 - SmoothStep(0.0, 1.0, u));
                meltProgress = 0.25 + 0.75 * SmoothStep(0.0, 0.45, u);
            }
            else if (elevFrac > 0.78 && doy >= 268.0 && doy < startAccumDoy)
            {
                // Trace early-autumn high-alpine ridge dustings above ~3,730 m.
                flatSweM = 0.025 * ((elevFrac - 0.78) / 0.22) * SmoothStep(268.0, startAccumDoy, doy);
                meltProgress = 0.0;
            }
            else
            {
                flatSweM = 0.0;
                meltProgress = 1.0;
            }

            // Channel 0..5 modifiers blend smoothly from winter accumulation (canopy interception)
            // to spring/summer differential melt (south/west bare first, north/shade persist).
            _snowLutSweMeters[b, 0] = flatSweM;
            _snowLutSweMeters[b, 1] = flatSweM * Lerp(0.94, 0.72, meltProgress);
            _snowLutSweMeters[b, 2] = flatSweM * Lerp(1.06, 1.24, meltProgress);
            _snowLutSweMeters[b, 3] = flatSweM * Lerp(1.00, 0.96, meltProgress);
            _snowLutSweMeters[b, 4] = flatSweM * Lerp(0.98, 0.82, meltProgress);
            _snowLutSweMeters[b, 5] = flatSweM * Lerp(0.85, 1.08, meltProgress);

            // Preserve lingering high-alpine north-chute snow into mid-summer above ~3,650 m.
            if (elevFrac > 0.70 && doy >= meltOutDoy && doy <= 228.0)
            {
                double chuteFade = 1.0 - SmoothStep(meltOutDoy, 228.0, doy);
                double chuteBase = 0.095 * ((elevFrac - 0.70) / 0.30) * chuteFade;
                _snowLutSweMeters[b, 2] = Math.Max(_snowLutSweMeters[b, 2], chuteBase);
                _snowLutSweMeters[b, 5] = Math.Max(_snowLutSweMeters[b, 5], chuteBase * 0.45);
            }
        }
    }

    private void SeedRoutedRunoffFromCurrentState()
    {
        double rh = Math.Clamp(_relativeHumidityFrac, 0.0, 1.0);
        double precipMmH = _precipRateMmPerHour;

        for (int b = 0; b < SnowLutElevBands; b++)
        {
            double bandElevM = BandElevMeters(b);
            double airTempC = _baseTempC - _lapseRateCPerKm * (bandElevM - _baseElevAslM) * 0.001 + _lastTempOffsetC;
            double rainFrac = ComputeRainFrac(TempC.C(airTempC), Fraction.Of(rh)).ToDisplayDouble();
            double bandMeltMmH = 0.0;

            for (int c = 0; c < SnowLutChannels; c++)
            {
                double swe = _snowLutSweMeters[b, c];
                if (airTempC > 0.0 && swe > 1e-6)
                {
                    GetChannelBasis(c, out double nx, out double ny, out double nz, out double directT, out double diffT, out _, out _);
                    double iSlope = SampleSlopeSolarDouble(nx, ny, nz, bandElevM, directT, diffT);
                    double potMeltMmH = (DdfMmPerDayC + ASnowMeltMmPerDayCWPerM2 * iSlope) * airTempC / 24.0;
                    bandMeltMmH += potMeltMmH * ChannelWeights[c];
                }
            }

            _routedMeltMmPerHour[b] = bandMeltMmH;
            _routedRainMmPerHour[b] = precipMmH * rainFrac;
        }
    }

    private bool StepSnowpackAndRunoff(double stepDt, double tempOffsetC)
    {
        const double mmPerHourToMps = 0.001 / SecondsPerHour;
        const double mmPerDayToMps = 0.001 / SecondsPerDay;

        double rh = Math.Clamp(_relativeHumidityFrac, 0.0, 1.0);
        double windMps = Math.Max(0.0, _meanWindSpeedMps);
        double precipMmH = _precipRateMmPerHour;
        double routeAlpha = 1.0 - Math.Exp(-stepDt / RoutingLagSec);
        bool anySnowChanged = false;

        for (int b = 0; b < SnowLutElevBands; b++)
        {
            double bandElevM = BandElevMeters(b);
            double airTempC = _baseTempC - _lapseRateCPerKm * (bandElevM - _baseElevAslM) * 0.001 + tempOffsetC;
            double rainFrac = ComputeRainFrac(TempC.C(airTempC), Fraction.Of(rh)).ToDisplayDouble();
            double rainMmH = precipMmH * rainFrac;
            double snowRateMmH = precipMmH * (1.0 - rainFrac);
            double snowFallBaseM = snowRateMmH * mmPerHourToMps * stepDt;

            double clampedTetensTempC = Math.Max(-200.0, airTempC);
            double esWaterKpa = 0.6108 * Math.Exp(17.27 * clampedTetensTempC / (clampedTetensTempC + 237.3));
            double esIceKpa = clampedTetensTempC <= 0.0
                ? 0.6108 * Math.Exp(21.875 * clampedTetensTempC / (clampedTetensTempC + 265.5))
                : esWaterKpa;
            double vpdIceKpa = Math.Max(0.0, esIceKpa - rh * esWaterKpa);

            double actualMeltMWeighted = 0.0;

            for (int c = 0; c < SnowLutChannels; c++)
            {
                double sweOld = _snowLutSweMeters[b, c];
                if (sweOld <= 0.0 && snowFallBaseM <= 0.0)
                    continue;

                GetChannelBasis(
                    c,
                    out double nx,
                    out double ny,
                    out double nz,
                    out double directTrans,
                    out double diffuseTrans,
                    out double windMult,
                    out double snowThroughfallMult);

                double swe = sweOld + snowFallBaseM * snowThroughfallMult;
                double meltedM = 0.0;

                if (airTempC > 0.0 && swe > 0.0)
                {
                    double iSlope = SampleSlopeSolarDouble(nx, ny, nz, bandElevM, directTrans, diffuseTrans);
                    double meltRateMps = (DdfMmPerDayC + ASnowMeltMmPerDayCWPerM2 * iSlope) * airTempC / (1000.0 * SecondsPerDay);
                    meltedM = Math.Min(swe, meltRateMps * stepDt);
                    swe -= meltedM;
                }

                // Hood, Williams & Cline (1999) aerodynamic snowpack sublimation (wind attenuated under canopy).
                if (swe > 1e-8 && rainMmH <= 1e-6 && vpdIceKpa > 0.0)
                {
                    double localWindMps = windMps * windMult;
                    double sublimMmPerDay = Math.Clamp(
                        SnowSublimationBaseMmPerDayKpa * (1.0 + SnowSublimationWindCoeffPerMps * localWindMps) * vpdIceKpa,
                        0.0,
                        SnowSublimationMaxMmPerDay);
                    double sublimM = Math.Min(swe, sublimMmPerDay * mmPerDayToMps * stepDt);
                    swe -= sublimM;
                }

                if (swe < 1e-9) swe = 0.0;
                _snowLutSweMeters[b, c] = swe;
                if (Math.Abs(swe - sweOld) > 1e-10)
                    anySnowChanged = true;

                actualMeltMWeighted += meltedM * ChannelWeights[c];
            }

            double actualMeltMmH = stepDt > 1e-9 ? actualMeltMWeighted * (1000.0 * SecondsPerHour / stepDt) : 0.0;
            _routedMeltMmPerHour[b] += routeAlpha * (actualMeltMmH - _routedMeltMmPerHour[b]);
            _routedRainMmPerHour[b] += routeAlpha * (rainMmH - _routedRainMmPerHour[b]);
        }

        return anySnowChanged;
    }
}
