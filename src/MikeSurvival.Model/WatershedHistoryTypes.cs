using System;
using System.Runtime.CompilerServices;

namespace MikeSurvival.Model;

/// <summary>
/// Canonical spatial and temporal discretization constants for the Tier-1 Unified Multi-Rate
/// Watershed History Engine (<see cref="WatershedHydrologyHistory"/>).
/// Uses the locked centered power-of-two grid ([-512, +512) 1,024 m macro-cells of 16 x 16 = 256
/// unified 64 m sub-cells) and canonical USGS Oct-1 Water Year / fixed sub-daily clock grid.
/// </summary>
public static class WatershedHistoryConstants
{
    public const int SubCellsPerMacroAxis = 16;
    public const int SubCellsPerMacroCell = SubCellsPerMacroAxis * SubCellsPerMacroAxis; // 256
    public const int CenteredSubOffset = SubCellsPerMacroAxis / 2; // 8 -> sub0 = cell * 16 - 8

    public const int DefaultHourlyRingCapacity = 336;   // 14 days [D]
    public const int ExtendedHourlyRingCapacity = 720;  // 30 days [D]
    public const int DefaultDailyRingCapacity = 365;    // 1 year [D]
    public const int ExtendedDailyRingCapacity = 730;   // 2 years [D]

    public const long DefaultSubDailyStartDay = -14;    // Canonical sub-daily cutoff [D]
    public const int UsgsWaterYearStartDayOfYear = 274; // October 1 (non-leap year)

    public static readonly Meter SubCellSizeMeters = Meter.Create(64.0);
    public static readonly Meter MacroCellSizeMeters = Meter.Create(1024.0);
    public static readonly AreaM2 SubCellAreaM2 = AreaM2.SquareMeters(4096.0);

    public static readonly WorldSeconds SecondsPerHour = WorldSeconds.Seconds(3600.0);
    public static readonly WorldSeconds SecondsPerDay = WorldSeconds.Seconds(86400.0);
    public static readonly Fraction DaysPerYearFrac = Fraction.Of(365.0);
    public static readonly Fraction HoursPerDayFrac = Fraction.Of(24.0);
    public static readonly Fraction SecondsPerHourFrac = Fraction.Of(3600.0);
    public static readonly Fraction SecondsPerDayFrac = Fraction.Of(86400.0);

    private static readonly Fraction HalfFrac = Fraction.Of(0.5);

    /// <summary>Euclidean integer floor division safe for negative coordinates and pre-Day-0 epochs.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long FloorDiv(long a, long b)
    {
        long q = a / b;
        long r = a % b;
        if (r != 0 && ((a ^ b) < 0))
            q--;
        return q;
    }

    /// <summary>Euclidean integer floor division for 32-bit signed coordinates.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int FloorDiv(int a, int b)
    {
        int q = a / b;
        int r = a % b;
        if (r != 0 && ((a ^ b) < 0))
            q--;
        return q;
    }

    /// <summary>Maps a world coordinate (m) to its 0-aligned 64 m unified sub-cell index.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int WorldToSubCoord(Meter worldCoordMeters)
        => (worldCoordMeters / SubCellSizeMeters).FloorToInt();

    /// <summary>Maps a 64 m unified sub-cell index to its centered [-512, +512) 1,024 m macro-cell index.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int SubToMacroCoord(int worldSubCoord)
        => FloorDiv(worldSubCoord + CenteredSubOffset, SubCellsPerMacroAxis);

    /// <summary>First 64 m world sub-cell index along an axis inside <paramref name="macroCellCoord"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int MacroToSub0(int macroCellCoord)
        => macroCellCoord * SubCellsPerMacroAxis - CenteredSubOffset;

    /// <summary>Local [0..15] index within its owning centered 1,024 m macro-cell.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int WorldSubToLocalCoord(int worldSubCoord)
    {
        int macro = SubToMacroCoord(worldSubCoord);
        return worldSubCoord - MacroToSub0(macro);
    }

    /// <summary>World center coordinate (m) of a 64 m unified sub-cell.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Meter SubToWorldCenterMeters(int worldSubCoord)
        => SubCellSizeMeters * (Fraction.Of(worldSubCoord) + HalfFrac);
}

/// <summary>Signed global coordinate of a 64 m unified sub-cell with canonical (WorldSubZ, WorldSubX) ordering.</summary>
public readonly struct SubCellCoord : IEquatable<SubCellCoord>, IComparable<SubCellCoord>
{
    public int WorldSubX { get; }
    public int WorldSubZ { get; }

    public SubCellCoord(int worldSubX, int worldSubZ)
    {
        WorldSubX = worldSubX;
        WorldSubZ = worldSubZ;
    }

    public MacroCellCoord MacroCell => new(
        WatershedHistoryConstants.SubToMacroCoord(WorldSubX),
        WatershedHistoryConstants.SubToMacroCoord(WorldSubZ));

    public int LocalSubX => WatershedHistoryConstants.WorldSubToLocalCoord(WorldSubX);
    public int LocalSubZ => WatershedHistoryConstants.WorldSubToLocalCoord(WorldSubZ);
    public int LocalSubIndex => LocalSubZ * WatershedHistoryConstants.SubCellsPerMacroAxis + LocalSubX;

    public int CompareTo(SubCellCoord other)
    {
        int cz = WorldSubZ.CompareTo(other.WorldSubZ);
        return cz != 0 ? cz : WorldSubX.CompareTo(other.WorldSubX);
    }

    public bool Equals(SubCellCoord other) => WorldSubX == other.WorldSubX && WorldSubZ == other.WorldSubZ;
    public override bool Equals(object? obj) => obj is SubCellCoord other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(WorldSubX, WorldSubZ);
    public static bool operator ==(SubCellCoord a, SubCellCoord b) => a.Equals(b);
    public static bool operator !=(SubCellCoord a, SubCellCoord b) => !a.Equals(b);
    public override string ToString() => $"Sub({WorldSubX},{WorldSubZ})";
}

/// <summary>Signed coordinate of a centered 1,024 m macro-cell with canonical (CellZ, CellX) ordering.</summary>
public readonly struct MacroCellCoord : IEquatable<MacroCellCoord>, IComparable<MacroCellCoord>
{
    public int CellX { get; }
    public int CellZ { get; }

    public MacroCellCoord(int cellX, int cellZ)
    {
        CellX = cellX;
        CellZ = cellZ;
    }

    public int CompareTo(MacroCellCoord other)
    {
        int cz = CellZ.CompareTo(other.CellZ);
        return cz != 0 ? cz : CellX.CompareTo(other.CellX);
    }

    public bool Equals(MacroCellCoord other) => CellX == other.CellX && CellZ == other.CellZ;
    public override bool Equals(object? obj) => obj is MacroCellCoord other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(CellX, CellZ);
    public static bool operator ==(MacroCellCoord a, MacroCellCoord b) => a.Equals(b);
    public static bool operator !=(MacroCellCoord a, MacroCellCoord b) => !a.Equals(b);
    public override string ToString() => $"Macro({CellX},{CellZ})";
}

/// <summary>
/// Vegetation-to-hydrology coupling state for a single 64 m sub-cell.
/// Drives canopy rain/snow interception, Beer-Lambert snowmelt shading, separated bare-soil
/// Ritchie/Priestley-Taylor evaporation, and LAI-driven Jarvis-Stewart / Penman-Monteith transpiration
/// so <c>EcohydrologyField</c> plugs directly into <see cref="WatershedHydrologyHistory"/>.
/// </summary>
public readonly struct SubCellVegetationCoupling
{
    private static readonly Fraction DefaultBeerK = Fraction.Of(0.50);
    private static readonly Fraction WindAttenCoeff = Fraction.Of(0.65);
    private static readonly Meter RainCapPerLaiMeters = Meter.Create(0.0002); // Rutter et al. (1971): 0.2 mm / LAI
    private static readonly Meter SnowCapPerOverstoryLaiMeters = Meter.Create(0.0030); // Conifer canopy snow storage [D]

    public LeafAreaIndex OverstoryLai { get; }
    public LeafAreaIndex UnderstoryLai { get; }
    public LeafAreaIndex ActiveTranspirationLai { get; }
    public Fraction OverstoryCoverFrac { get; }
    public Fraction CanopyInterceptionFrac { get; }
    public Fraction CanopyTransmittance { get; }
    public Fraction GroundWindMultiplier { get; }
    public Fraction BareGroundFrac { get; }
    public Meter RainInterceptionCapacityMeters { get; }
    public Meter SnowInterceptionCapacityMeters { get; }
    public ConductanceMps CanopyConductanceMps { get; }
    public Fraction DaysSinceRain { get; }

    public SubCellVegetationCoupling(
        LeafAreaIndex overstoryLai,
        LeafAreaIndex understoryLai,
        LeafAreaIndex activeTranspirationLai,
        Fraction overstoryCoverFrac,
        Fraction canopyInterceptionFrac,
        Fraction canopyTransmittance,
        Fraction groundWindMultiplier,
        Fraction bareGroundFrac,
        Meter rainInterceptionCapacityMeters,
        Meter snowInterceptionCapacityMeters,
        ConductanceMps canopyConductanceMps,
        Fraction daysSinceRain)
    {
        OverstoryLai = overstoryLai;
        UnderstoryLai = understoryLai;
        ActiveTranspirationLai = activeTranspirationLai;
        OverstoryCoverFrac = overstoryCoverFrac.Limit01();
        CanopyInterceptionFrac = canopyInterceptionFrac.Limit01();
        CanopyTransmittance = canopyTransmittance.Limit01();
        GroundWindMultiplier = groundWindMultiplier.Limit01();
        BareGroundFrac = bareGroundFrac.Limit01();
        RainInterceptionCapacityMeters = Meter.Max(Meter.Zero, rainInterceptionCapacityMeters);
        SnowInterceptionCapacityMeters = Meter.Max(Meter.Zero, snowInterceptionCapacityMeters);
        CanopyConductanceMps = canopyConductanceMps;
        DaysSinceRain = Fraction.Max(Fraction.Zero, daysSinceRain);
    }

    /// <summary>Completely bare / cleared patch with zero canopy interception and full solar exposure.</summary>
    public static SubCellVegetationCoupling Bare { get; } = FromLai(LeafAreaIndex.Zero, LeafAreaIndex.Zero);

    /// <summary>
    /// Builds a consistent Beer-Lambert vegetation coupling view from overstory and understory LAI.
    /// </summary>
    public static SubCellVegetationCoupling FromLai(
        LeafAreaIndex overstoryLai,
        LeafAreaIndex understoryLai,
        Fraction? extinctionK = null,
        LeafAreaIndex? activeTranspirationLai = null,
        ConductanceMps? canopyConductanceMps = null,
        Fraction? daysSinceRain = null)
    {
        Fraction k = extinctionK ?? DefaultBeerK;
        LeafAreaIndex totalLai = overstoryLai + understoryLai;
        LeafAreaIndex activeLai = activeTranspirationLai ?? totalLai;

        Fraction overstoryTrans = (-(k * overstoryLai.Index())).Exp().Limit01();
        Fraction overstoryCover = (Fraction.One - overstoryTrans).Limit01();
        Fraction totalTrans = (-(k * totalLai.Index())).Exp().Limit01();
        Fraction totalInterception = (Fraction.One - totalTrans).Limit01();
        Fraction windMult = (Fraction.One - WindAttenCoeff * overstoryCover).Limit01();

        Meter rainCap = RainCapPerLaiMeters * totalLai.Index();
        Meter snowCap = SnowCapPerOverstoryLaiMeters * overstoryLai.Index();

        return new SubCellVegetationCoupling(
            overstoryLai: overstoryLai,
            understoryLai: understoryLai,
            activeTranspirationLai: activeLai,
            overstoryCoverFrac: overstoryCover,
            canopyInterceptionFrac: totalInterception,
            canopyTransmittance: overstoryTrans,
            groundWindMultiplier: windMult,
            bareGroundFrac: totalTrans,
            rainInterceptionCapacityMeters: rainCap,
            snowInterceptionCapacityMeters: snowCap,
            canopyConductanceMps: canopyConductanceMps ?? ConductanceMps.Zero,
            daysSinceRain: daysSinceRain ?? Fraction.Zero);
    }
}

/// <summary>
/// Dynamic per-sub-cell vegetation coupling provider allowing <c>EcohydrologyField</c>
/// (or scenario fixtures) to supply live phenology, LAI, transmittance, and drying state
/// on each canonical hydrology tick.
/// </summary>
public delegate SubCellVegetationCoupling SubCellVegetationCouplingProvider(
    int worldSubX,
    int worldSubZ,
    WorldTimeSeconds tickStartTime,
    Fraction soilSaturationFrac);

/// <summary>Instantaneous meteorological forcing for a 64 m sub-cell or basin pond.</summary>
public readonly struct WatershedWeatherForcing
{
    private static readonly Fraction MmPerHourToMps = Fraction.Of(0.001 / 3600.0);

    public TempC AirTempC { get; }
    public Fraction RelativeHumidityFrac { get; }
    public IrradianceWPerM2 SolarIrradianceWPerM2 { get; }
    public SpeedMps RainRateMps { get; }
    public SpeedMps SnowSweRateMps { get; }
    public SpeedMps WindSpeedMps { get; }
    public Fraction CloudCoverFrac { get; }

    public WatershedWeatherForcing(
        TempC airTempC,
        Fraction relativeHumidityFrac,
        IrradianceWPerM2 solarIrradianceWPerM2,
        SpeedMps rainRateMps,
        SpeedMps snowSweRateMps,
        SpeedMps windSpeedMps,
        Fraction cloudCoverFrac)
    {
        AirTempC = airTempC;
        RelativeHumidityFrac = relativeHumidityFrac.Limit01();
        SolarIrradianceWPerM2 = solarIrradianceWPerM2;
        RainRateMps = rainRateMps;
        SnowSweRateMps = snowSweRateMps;
        WindSpeedMps = windSpeedMps;
        CloudCoverFrac = cloudCoverFrac.Limit01();
    }

    /// <summary>Converts a stateless <see cref="RockiesWeatherSample"/> into SI watershed forcing.</summary>
    public static WatershedWeatherForcing FromRockiesSample(in RockiesWeatherSample sample)
    {
        IrradianceWPerM2 solar = IrradianceWPerM2.WPerM2(Fraction.Max(Fraction.Zero, sample.SolarRadiationWPerM2));
        SpeedMps rain = SpeedMps.Mps(Fraction.Max(Fraction.Zero, sample.RainRateMmPerHour) * MmPerHourToMps);
        SpeedMps snow = SpeedMps.Mps(Fraction.Max(Fraction.Zero, sample.SnowSweRateMmPerHour + sample.GraupelRateMmPerHour) * MmPerHourToMps);

        return new WatershedWeatherForcing(
            airTempC: sample.AirTempC,
            relativeHumidityFrac: sample.RelativeHumidityFrac,
            solarIrradianceWPerM2: solar,
            rainRateMps: rain,
            snowSweRateMps: snow,
            windSpeedMps: sample.WindSpeedMps,
            cloudCoverFrac: sample.CloudCoverFrac);
    }
}

/// <summary>Pure deterministic weather sampler evaluated at signed <see cref="WorldTimeSeconds"/>.</summary>
public delegate WatershedWeatherForcing WatershedWeatherSampler(
    Meter xMeters,
    Meter zMeters,
    Meter elevAslMeters,
    WorldTimeSeconds worldTime,
    Fraction normalXFrac,
    Fraction normalYFrac,
    Fraction normalZFrac);

/// <summary>
/// Hoisted per-instant synoptic weather snapshot built once per canonical tick from
/// <see cref="RockiesWeatherModel"/> (2 probes total per instant instead of 256 per macro-cell).
/// Evaluates exact temperature lapse, wind elevation scaling, humidity-dependent rain/snow
/// phase partitioning, and 40°N slope-aspect irradiance per sub-cell with zero Propp-Wilson work.
/// </summary>
public readonly struct WatershedSynopticInstant
{
    private static readonly PressureKpa StandardSeaLevelPressureKpa = PressureKpa.Kpa(Fraction.Of(101.325));
    private static readonly Fraction LatitudeRad = Fraction.Of(40.0 * Math.PI / 180.0);
    private static readonly Fraction SinLat = LatitudeRad.Sin();
    private static readonly Fraction CosLat = LatitudeRad.Cos();
    private static readonly Fraction SolarConstantWPerM2 = Fraction.Of(1361.0);
    private static readonly Fraction ClearSkyTransmittance = Fraction.Of(0.75);
    private static readonly Fraction MmPerHourToMps = Fraction.Of(0.001 / 3600.0);
    private static readonly Fraction MinSinSun = Fraction.Of(0.08);
    private static readonly Fraction HalfFrac = Fraction.Of(0.5);

    public Meter BaseElevAslMeters { get; }
    public TempC BaseAirTempC { get; }
    public Fraction LapseRateCPerKm { get; }
    public Fraction RelativeHumidityFrac { get; }
    public Fraction CloudCoverFrac { get; }
    public SpeedMps BaseWindSpeedMps { get; }
    public SpeedMps TotalPrecipRateMps { get; }
    public Fraction RainT50LowC { get; }
    public Fraction RainT50HighC { get; }
    public PressureKpa SeaLevelPressureKpa { get; }
    public Fraction GraupelFrac { get; }

    public bool SunIsUp { get; }
    public Fraction SunDirX { get; }
    public Fraction SunDirY { get; }
    public Fraction SunDirZ { get; }
    public Fraction SolarEccentricity { get; }
    public Fraction CloudTransmittance { get; }
    public Fraction DiffuseMultiplier { get; }

    public WatershedSynopticInstant(
        Meter baseElevAslMeters,
        TempC baseAirTempC,
        Fraction lapseRateCPerKm,
        Fraction relativeHumidityFrac,
        Fraction cloudCoverFrac,
        SpeedMps baseWindSpeedMps,
        SpeedMps totalPrecipRateMps,
        bool sunIsUp,
        Fraction sunDirX,
        Fraction sunDirY,
        Fraction sunDirZ,
        Fraction solarEccentricity,
        Fraction cloudTransmittance,
        Fraction diffuseMultiplier,
        PressureKpa? seaLevelPressureKpa = null,
        Fraction? graupelFrac = null)
    {
        BaseElevAslMeters = baseElevAslMeters;
        BaseAirTempC = baseAirTempC;
        LapseRateCPerKm = lapseRateCPerKm;
        RelativeHumidityFrac = relativeHumidityFrac.Limit01();
        CloudCoverFrac = cloudCoverFrac.Limit01();
        BaseWindSpeedMps = baseWindSpeedMps;
        TotalPrecipRateMps = totalPrecipRateMps;
        SeaLevelPressureKpa = seaLevelPressureKpa ?? StandardSeaLevelPressureKpa;
        GraupelFrac = (graupelFrac ?? Fraction.Zero).Limit01();

        // Jennings et al. (2018) continental humidity-dependent rain/snow phase transition.
        Fraction t50 = (Fraction.Of(2.2) + (Fraction.Of(0.65) - RelativeHumidityFrac) * Fraction.Of(2.5))
            .LimitTo(Fraction.Of(0.6), Fraction.Of(3.4));
        RainT50LowC = t50 - Fraction.Of(1.2);
        RainT50HighC = t50 + Fraction.Of(1.2);

        SunIsUp = sunIsUp;
        SunDirX = sunDirX;
        SunDirY = sunDirY;
        SunDirZ = sunDirZ;
        SolarEccentricity = solarEccentricity;
        CloudTransmittance = cloudTransmittance;
        DiffuseMultiplier = diffuseMultiplier;
    }

    /// <summary>
    /// Builds an exact synoptic instant frame from <paramref name="weatherModel"/> at <paramref name="worldTime"/>
    /// using 2 stateless <see cref="RockiesWeatherModel.SampleAt(Meter, Meter, Meter, WorldTimeSeconds)"/> probes.
    /// </summary>
    public static WatershedSynopticInstant BuildFromRockiesModel(
        RockiesWeatherModel weatherModel,
        Fraction immutableStartTotalDays,
        WorldTimeSeconds worldTime)
    {
        Meter elev0 = weatherModel.BaseElevAslMeters;
        Meter elev1 = elev0 + Meter.Create(1000.0);

        RockiesWeatherSample s0 = weatherModel.SampleAt(Meter.Zero, Meter.Zero, elev0, worldTime);
        RockiesWeatherSample s1 = weatherModel.SampleAt(Meter.Zero, Meter.Zero, elev1, worldTime);

        Fraction lapseCPerKm = s0.AirTempC - s1.AirTempC;
        Fraction windScale0 = RockiesWeatherModel.ComputeAltitudeWindScale(elev0);
        SpeedMps baseWind = SpeedMps.Mps(s0.WindSpeedMps.Mps() / windScale0);
        SpeedMps totalPrecipMps = SpeedMps.Mps(Fraction.Max(Fraction.Zero, s0.PrecipRateMmPerHour) * MmPerHourToMps);

        // Exact 40°N solar geometry matching RockiesWeatherModel.ComputeSlopeSolarFrac.
        Fraction absDays = immutableStartTotalDays + worldTime.Seconds() / WatershedHistoryConstants.SecondsPerDayFrac;
        long yearIdx = (absDays / WatershedHistoryConstants.DaysPerYearFrac).FloorToLong();
        Fraction daysInYear = absDays - Fraction.Of(yearIdx) * WatershedHistoryConstants.DaysPerYearFrac;
        Fraction doy = Fraction.One + daysInYear;
        if (doy >= Fraction.Of(366.0))
            doy = Fraction.One;
        Fraction hour = (daysInYear - daysInYear.Floor()) * WatershedHistoryConstants.HoursPerDayFrac;
        if (hour >= WatershedHistoryConstants.HoursPerDayFrac || hour < Fraction.Zero)
            hour = Fraction.Zero;

        Fraction degToRad = Fraction.Pi / Fraction.Of(180.0);
        Fraction twoPi = Fraction.Of(2.0) * Fraction.Pi;
        Fraction declDeg = Fraction.Of(23.44) * (twoPi * (Fraction.Of(284.0) + doy) / WatershedHistoryConstants.DaysPerYearFrac).Sin();
        Fraction declRad = declDeg * degToRad;
        Fraction haRad = (hour - Fraction.Of(12.0)) * Fraction.Of(15.0) * degToRad;

        Fraction sinDec = declRad.Sin();
        Fraction cosDec = declRad.Cos();
        Fraction sinHa = haRad.Sin();
        Fraction cosHa = haRad.Cos();

        Fraction sx = -(cosDec * sinHa);
        Fraction sy = SinLat * sinDec + CosLat * cosDec * cosHa;
        Fraction sz = SinLat * cosDec * cosHa - CosLat * sinDec;

        Fraction invLen = Fraction.One / (sx * sx + sy * sy + sz * sz).Sqrt();
        Fraction sunX = sx * invLen;
        Fraction sunY = sy * invLen;
        Fraction sunZ = sz * invLen;
        bool sunUp = sunY > Fraction.Zero;

        Fraction cloud = s0.CloudCoverFrac.Limit01();
        Fraction ecc = Fraction.Zero;
        Fraction cloudTrans = Fraction.Zero;
        Fraction diffMult = Fraction.Zero;
        if (sunUp)
        {
            ecc = Fraction.One + Fraction.Of(0.033) * (twoPi * doy / WatershedHistoryConstants.DaysPerYearFrac).Cos();
            cloudTrans = Fraction.One - Fraction.Of(0.74) * cloud.Pow(Fraction.Of(1.5));
            diffMult = sunY * (Fraction.Of(0.14) * (Fraction.One - Fraction.Of(0.35) * cloud)
                     + Fraction.Of(0.22) * cloud * cloudTrans);
        }

        return new WatershedSynopticInstant(
            baseElevAslMeters: elev0,
            baseAirTempC: s0.AirTempC,
            lapseRateCPerKm: lapseCPerKm,
            relativeHumidityFrac: s0.RelativeHumidityFrac,
            cloudCoverFrac: cloud,
            baseWindSpeedMps: baseWind,
            totalPrecipRateMps: totalPrecipMps,
            sunIsUp: sunUp,
            sunDirX: sunX,
            sunDirY: sunY,
            sunDirZ: sunZ,
            solarEccentricity: ecc,
            cloudTransmittance: cloudTrans,
            diffuseMultiplier: diffMult,
            seaLevelPressureKpa: s0.SeaLevelPressureKpa,
            graupelFrac: s0.GraupelFrac);
    }

    /// <summary>Evaluates exact local meteorological forcing at (<paramref name="elevAslMeters"/>, normal).</summary>
    public WatershedWeatherForcing EvaluateAt(
        Meter elevAslMeters,
        Fraction normalXFrac,
        Fraction normalYFrac,
        Fraction normalZFrac)
    {
        Fraction elevM = elevAslMeters.Meters();
        Fraction elevDiffKm = (elevM - BaseElevAslMeters.Meters()) * Fraction.Of(0.001);
        TempC airTempC = TempC.C(BaseAirTempC.Celsius() - LapseRateCPerKm * elevDiffKm);

        SpeedMps rainMps = SpeedMps.Zero;
        SpeedMps snowMps = SpeedMps.Zero;
        if (TotalPrecipRateMps.Mps() > Fraction.Zero)
        {
            Fraction rainFrac = RockiesWeatherModel.ComputeRainFrac(airTempC, RelativeHumidityFrac);
            Fraction localGraupelFrac = RockiesWeatherModel.ScaleGraupelFracForTemperature(
                GraupelFrac, BaseAirTempC, airTempC);
            Fraction liquidFrac = (Fraction.One - localGraupelFrac) * rainFrac;
            rainMps = TotalPrecipRateMps * liquidFrac;
            snowMps = TotalPrecipRateMps - rainMps;
        }

        IrradianceWPerM2 solar = IrradianceWPerM2.Zero;
        if (SunIsUp)
        {
            Fraction nx = normalXFrac;
            Fraction ny = normalYFrac;
            Fraction nz = normalZFrac;
            Fraction lenSq = nx * nx + ny * ny + nz * nz;
            if (lenSq > Fraction.Of(1e-12))
            {
                if ((lenSq - Fraction.One).Abs() > Fraction.Of(1e-4))
                {
                    Fraction invLen = Fraction.One / lenSq.Sqrt();
                    nx = nx * invLen;
                    ny = ny * invLen;
                    nz = nz * invLen;
                }

                PressureKpa stationP = RockiesWeatherModel.ComputeStationPressureKpa(SeaLevelPressureKpa, elevAslMeters, airTempC);
                Fraction pressureRatio = (stationP.Kpa() / StandardSeaLevelPressureKpa.Kpa())
                    .LimitTo(Fraction.Of(0.20), Fraction.Of(1.15));
                Fraction airMass = pressureRatio / Fraction.Max(MinSinSun, SunDirY);
                Fraction clearDirect = SolarConstantWPerM2 * SolarEccentricity * ClearSkyTransmittance.Pow(airMass);
                Fraction directNormal = clearDirect * CloudTransmittance;
                Fraction cosInc = Fraction.Max(Fraction.Zero, nx * SunDirX + ny * SunDirY + nz * SunDirZ);
                Fraction skyView = HalfFrac * (Fraction.One + ny.LimitTo(Fraction.Of(-1.0), Fraction.One));
                Fraction totalW = directNormal * cosInc + clearDirect * DiffuseMultiplier * skyView;
                solar = IrradianceWPerM2.WPerM2(Fraction.Max(Fraction.Zero, totalW));
            }
        }

        SpeedMps windMps = BaseWindSpeedMps * RockiesWeatherModel.ComputeAltitudeWindScale(elevAslMeters);

        return new WatershedWeatherForcing(
            airTempC: airTempC,
            relativeHumidityFrac: RelativeHumidityFrac,
            solarIrradianceWPerM2: solar,
            rainRateMps: rainMps,
            snowSweRateMps: snowMps,
            windSpeedMps: windMps,
            cloudCoverFrac: CloudCoverFrac);
    }
}

/// <summary>
/// Per-tick immutable weather frame hoisted once per canonical tick outside all sub-cell loops.
/// Either evaluates fast hoisted <see cref="WatershedSynopticInstant"/> frames (1 for sub-daily,
/// 4 diurnal quadrature instants for daily) or delegates to a custom <see cref="WatershedWeatherSampler"/>.
/// </summary>
public readonly struct WatershedTickWeatherFrame
{
    private static readonly Fraction HalfFrac = Fraction.Of(0.5);
    private static readonly Fraction QuarterFrac = Fraction.Of(0.25);

    private readonly bool _useHoistedSynoptic;
    private readonly bool _isDaily;
    private readonly WatershedSynopticInstant _q0;
    private readonly WatershedSynopticInstant _q1;
    private readonly WatershedSynopticInstant _q2;
    private readonly WatershedSynopticInstant _q3;
    private readonly WatershedWeatherSampler? _customSampler;
    private readonly WorldTimeSeconds _tickStartTime;
    private readonly WorldSeconds _dt;

    public static WatershedTickWeatherFrame FromHoistedSubDaily(in WatershedSynopticInstant instant)
        => new(useHoisted: true, isDaily: false, in instant, default, default, default, null, WorldTimeSeconds.Zero, WorldSeconds.Zero);

    public static WatershedTickWeatherFrame FromHoistedDaily(
        in WatershedSynopticInstant q0,
        in WatershedSynopticInstant q1,
        in WatershedSynopticInstant q2,
        in WatershedSynopticInstant q3)
        => new(useHoisted: true, isDaily: true, in q0, in q1, in q2, in q3, null, WorldTimeSeconds.Zero, WorldSeconds.Zero);

    public static WatershedTickWeatherFrame FromCustomSampler(
        WatershedWeatherSampler sampler,
        WorldTimeSeconds tickStartTime,
        WorldSeconds dt,
        bool isDaily)
        => new(useHoisted: false, isDaily: isDaily, default, default, default, default, sampler, tickStartTime, dt);

    private WatershedTickWeatherFrame(
        bool useHoisted,
        bool isDaily,
        in WatershedSynopticInstant q0,
        in WatershedSynopticInstant q1,
        in WatershedSynopticInstant q2,
        in WatershedSynopticInstant q3,
        WatershedWeatherSampler? customSampler,
        WorldTimeSeconds tickStartTime,
        WorldSeconds dt)
    {
        _useHoistedSynoptic = useHoisted;
        _isDaily = isDaily;
        _q0 = q0;
        _q1 = q1;
        _q2 = q2;
        _q3 = q3;
        _customSampler = customSampler;
        _tickStartTime = tickStartTime;
        _dt = dt;
    }

    public WatershedWeatherForcing EvaluateAt(
        Meter wx,
        Meter wz,
        Meter elevAslMeters,
        Fraction nx,
        Fraction ny,
        Fraction nz)
    {
        if (_useHoistedSynoptic)
        {
            if (!_isDaily)
                return _q0.EvaluateAt(elevAslMeters, nx, ny, nz);

            WatershedWeatherForcing f0 = _q0.EvaluateAt(elevAslMeters, nx, ny, nz);
            WatershedWeatherForcing f1 = _q1.EvaluateAt(elevAslMeters, nx, ny, nz);
            WatershedWeatherForcing f2 = _q2.EvaluateAt(elevAslMeters, nx, ny, nz);
            WatershedWeatherForcing f3 = _q3.EvaluateAt(elevAslMeters, nx, ny, nz);
            return AverageFourQuarters(in f0, in f1, in f2, in f3);
        }

        WatershedWeatherSampler sampler = _customSampler!;
        if (!_isDaily)
            return sampler(wx, wz, elevAslMeters, _tickStartTime + _dt * HalfFrac, nx, ny, nz);

        WorldSeconds qDt = _dt * QuarterFrac;
        WatershedWeatherForcing q0 = sampler(wx, wz, elevAslMeters, _tickStartTime + qDt * HalfFrac, nx, ny, nz);
        WatershedWeatherForcing q1 = sampler(wx, wz, elevAslMeters, _tickStartTime + qDt * Fraction.Of(1.5), nx, ny, nz);
        WatershedWeatherForcing q2 = sampler(wx, wz, elevAslMeters, _tickStartTime + qDt * Fraction.Of(2.5), nx, ny, nz);
        WatershedWeatherForcing q3 = sampler(wx, wz, elevAslMeters, _tickStartTime + qDt * Fraction.Of(3.5), nx, ny, nz);
        return AverageFourQuarters(in q0, in q1, in q2, in q3);
    }

    private static WatershedWeatherForcing AverageFourQuarters(
        in WatershedWeatherForcing q0,
        in WatershedWeatherForcing q1,
        in WatershedWeatherForcing q2,
        in WatershedWeatherForcing q3)
    {
        TempC meanT = TempC.C(QuarterFrac * (q0.AirTempC.Celsius() + q1.AirTempC.Celsius() + q2.AirTempC.Celsius() + q3.AirTempC.Celsius()));
        Fraction meanRh = QuarterFrac * (q0.RelativeHumidityFrac + q1.RelativeHumidityFrac + q2.RelativeHumidityFrac + q3.RelativeHumidityFrac);
        IrradianceWPerM2 meanSol = IrradianceWPerM2.WPerM2(QuarterFrac * (q0.SolarIrradianceWPerM2.WPerM2() + q1.SolarIrradianceWPerM2.WPerM2() + q2.SolarIrradianceWPerM2.WPerM2() + q3.SolarIrradianceWPerM2.WPerM2()));
        SpeedMps meanRain = SpeedMps.Mps(QuarterFrac * (q0.RainRateMps.Mps() + q1.RainRateMps.Mps() + q2.RainRateMps.Mps() + q3.RainRateMps.Mps()));
        SpeedMps meanSnow = SpeedMps.Mps(QuarterFrac * (q0.SnowSweRateMps.Mps() + q1.SnowSweRateMps.Mps() + q2.SnowSweRateMps.Mps() + q3.SnowSweRateMps.Mps()));
        SpeedMps meanWind = SpeedMps.Mps(QuarterFrac * (q0.WindSpeedMps.Mps() + q1.WindSpeedMps.Mps() + q2.WindSpeedMps.Mps() + q3.WindSpeedMps.Mps()));
        Fraction meanCloud = QuarterFrac * (q0.CloudCoverFrac + q1.CloudCoverFrac + q2.CloudCoverFrac + q3.CloudCoverFrac);
        return new WatershedWeatherForcing(meanT, meanRh, meanSol, meanRain, meanSnow, meanWind, meanCloud);
    }
}

/// <summary>Per-tick weather frame builder hoisted outside sub-cell stepping loops.</summary>
public delegate WatershedTickWeatherFrame WatershedTickWeatherFrameBuilder(
    WorldTimeSeconds tickStartTime,
    WorldSeconds dt,
    bool isDailyTick);

/// <summary>Standard pure deterministic weather sampler adapters.</summary>
public static class WatershedWeatherSamplers
{
    private static readonly Fraction HalfFrac = Fraction.Of(0.5);
    private static readonly Fraction QuarterFrac = Fraction.Of(0.25);

    /// <summary>
    /// Back-computes the immutable Day-0 epoch offset in days within [0, 365) from
    /// <see cref="RockiesWeatherModel.DayOfYear"/> and <see cref="RockiesWeatherModel.SimTimeSeconds"/>,
    /// eliminating drift when constructing watershed history after the weather model has already advanced.
    /// </summary>
    public static Fraction ComputeImmutableStartTotalDays(RockiesWeatherModel weatherModel)
    {
        if (weatherModel is null)
            throw new ArgumentNullException(nameof(weatherModel));

        int currentDayInt = Fraction.Of(weatherModel.DayOfYear).FloorToInt();
        Fraction currentDaysInYear = Fraction.Of(currentDayInt - 1)
            + weatherModel.HourOfDay.Hours() / WatershedHistoryConstants.HoursPerDayFrac;
        Fraction elapsedDays = weatherModel.SimTimeSeconds.Seconds() / WatershedHistoryConstants.SecondsPerDayFrac;
        Fraction rawStartDays = currentDaysInYear - elapsedDays;
        long wrapYears = (rawStartDays / WatershedHistoryConstants.DaysPerYearFrac).FloorToLong();
        return rawStartDays - Fraction.Of(wrapYears) * WatershedHistoryConstants.DaysPerYearFrac;
    }

    /// <summary>Immutable Day-0 day-of-year in [1, 366) recovered from <paramref name="weatherModel"/>.</summary>
    public static Fraction ComputeImmutableStartDayOfYear(RockiesWeatherModel weatherModel)
        => Fraction.One + ComputeImmutableStartTotalDays(weatherModel);

    /// <summary>
    /// Wraps <see cref="RockiesWeatherModel.SampleAt(Meter, Meter, Meter, WorldTimeSeconds, Fraction, Fraction, Fraction)"/>
    /// as a stateless, thread-safe <see cref="WatershedWeatherSampler"/> supporting unclamped negative pre-Day-0 timestamps
    /// and spatially resolved storm cells.
    /// </summary>
    public static WatershedWeatherSampler FromRockiesModel(RockiesWeatherModel weatherModel)
    {
        if (weatherModel is null)
            throw new ArgumentNullException(nameof(weatherModel));

        return (x, z, elev, worldTime, nx, ny, nz) =>
        {
            RockiesWeatherSample sample = weatherModel.SampleAt(x, z, elev, worldTime, nx, ny, nz);
            return WatershedWeatherForcing.FromRockiesSample(in sample);
        };
    }

    /// <summary>
    /// Wraps <see cref="RockiesWeatherModel.SampleAt(Meter, Meter, Meter, WorldTimeSeconds, Fraction, Fraction, Fraction, Fraction, Fraction)"/>
    /// with an optional mesoscale slope gradient sampler for Smith-Barstad (2004) orographic enhancement and rain shadow.
    /// </summary>
    public static WatershedWeatherSampler FromRockiesModel(
        RockiesWeatherModel weatherModel,
        Func<Meter, Meter, (Fraction DhDx, Fraction DhDz)>? mesoscaleSlopeSampler)
    {
        if (weatherModel is null)
            throw new ArgumentNullException(nameof(weatherModel));
        if (mesoscaleSlopeSampler is null)
            return FromRockiesModel(weatherModel);

        return (x, z, elev, worldTime, nx, ny, nz) =>
        {
            (Fraction dhdx, Fraction dhdz) = mesoscaleSlopeSampler(x, z);
            RockiesWeatherSample sample = weatherModel.SampleAt(x, z, elev, worldTime, nx, ny, nz, dhdx, dhdz);
            return WatershedWeatherForcing.FromRockiesSample(in sample);
        };
    }

    /// <summary>
    /// Builds a per-tick weather frame builder backed by <paramref name="weatherModel"/>.
    /// Uses the fast 2-probe hoisted <see cref="WatershedSynopticInstant"/> path on dry uniform ticks,
    /// and automatically resolves each 64 m sub-cell spatially (including advected convective storm cells,
    /// sweeping baroclinic cold fronts, elevation-dependent graupel, and optional Smith-Barstad mesoscale
    /// orographics) whenever active storm/frontal variation or a <paramref name="mesoscaleSlopeSampler"/> is present.
    /// </summary>
    public static WatershedTickWeatherFrameBuilder CreateRockiesTickFrameBuilder(
        RockiesWeatherModel weatherModel,
        Func<Meter, Meter, (Fraction DhDx, Fraction DhDz)>? mesoscaleSlopeSampler = null)
    {
        if (weatherModel is null)
            throw new ArgumentNullException(nameof(weatherModel));

        Fraction startTotalDays = ComputeImmutableStartTotalDays(weatherModel);
        WatershedWeatherSampler spatialSampler = FromRockiesModel(weatherModel, mesoscaleSlopeSampler);

        return (tickStartTime, dt, isDailyTick) =>
        {
            if (mesoscaleSlopeSampler is not null)
                return WatershedTickWeatherFrame.FromCustomSampler(spatialSampler, tickStartTime, dt, isDailyTick);

            if (!isDailyTick)
            {
                WorldTimeSeconds midTime = tickStartTime + dt * HalfFrac;
                if (weatherModel.HasSpatialVariationAt(midTime))
                    return WatershedTickWeatherFrame.FromCustomSampler(spatialSampler, tickStartTime, dt, false);

                WatershedSynopticInstant inst = WatershedSynopticInstant.BuildFromRockiesModel(
                    weatherModel, startTotalDays, midTime);
                return WatershedTickWeatherFrame.FromHoistedSubDaily(in inst);
            }

            WorldSeconds qDt = dt * QuarterFrac;
            WatershedSynopticInstant q0 = WatershedSynopticInstant.BuildFromRockiesModel(
                weatherModel, startTotalDays, tickStartTime + qDt * HalfFrac);
            WatershedSynopticInstant q1 = WatershedSynopticInstant.BuildFromRockiesModel(
                weatherModel, startTotalDays, tickStartTime + qDt * Fraction.Of(1.5));
            WatershedSynopticInstant q2 = WatershedSynopticInstant.BuildFromRockiesModel(
                weatherModel, startTotalDays, tickStartTime + qDt * Fraction.Of(2.5));
            WatershedSynopticInstant q3 = WatershedSynopticInstant.BuildFromRockiesModel(
                weatherModel, startTotalDays, tickStartTime + qDt * Fraction.Of(3.5));
            return WatershedTickWeatherFrame.FromHoistedDaily(in q0, in q1, in q2, in q3);
        };
    }
}

/// <summary>Open-channel hydraulic geometry solved from discharge and bed slope.</summary>
public readonly struct MountainHydraulicsSample
{
    public Meter WidthMeters { get; }
    public Meter DepthMeters { get; }
    public SpeedMps VelocityMps { get; }
    public SpeedMps CelerityMps { get; }

    public MountainHydraulicsSample(
        Meter widthMeters,
        Meter depthMeters,
        SpeedMps velocityMps,
        SpeedMps celerityMps)
    {
        WidthMeters = widthMeters;
        DepthMeters = depthMeters;
        VelocityMps = velocityMps;
        CelerityMps = celerityMps;
    }
}

/// <summary>
/// Reach-aggregated channel state for Todini (2007) storage-consistent Muskingum-Cunge flood-wave routing.
/// Owned strictly by one disjoint watershed sub-basin partition inside a 1,024 m macro-cell so reach
/// length L remains discovery-order invariant.
/// </summary>
public sealed class ChannelReachState
{
    public int ReachId { get; }
    public int PartitionId { get; }
    public Meter LengthMeters { get; }
    public ChannelSlope BedSlope { get; }
    public int DownstreamReachId { get; }
    public bool DrainsToPond { get; }
    public int PondIndex { get; }
    public int ExitSubCellLocalIdx { get; }

    public DischargeM3PerSec QOutInst { get; internal set; }
    public VolumeM3 ChannelStorage { get; internal set; }
    public DischargeM3PerSec LastStepMeanQ { get; internal set; }
    public SedimentFluxM3PerSec LastStepMeanQs { get; internal set; }
    public Fraction LastStepMinMuskingumWeight { get; internal set; }
    public int LastSubStepsUsed { get; internal set; }

    public ChannelReachState(
        int reachId,
        int partitionId,
        Meter lengthMeters,
        ChannelSlope bedSlope,
        int downstreamReachId = -1,
        bool drainsToPond = false,
        int pondIndex = -1,
        int exitSubCellLocalIdx = -1)
    {
        if (reachId < 0)
            throw new ArgumentOutOfRangeException(nameof(reachId), "ReachId must be non-negative.");
        if (partitionId < 0)
            throw new ArgumentOutOfRangeException(nameof(partitionId), "PartitionId must be non-negative.");
        if (lengthMeters <= Meter.Zero)
            throw new ArgumentOutOfRangeException(nameof(lengthMeters), "Reach length must be positive.");

        ReachId = reachId;
        PartitionId = partitionId;
        LengthMeters = lengthMeters;
        BedSlope = bedSlope;
        DownstreamReachId = downstreamReachId;
        DrainsToPond = drainsToPond;
        PondIndex = pondIndex;
        ExitSubCellLocalIdx = exitSubCellLocalIdx;
        LastStepMinMuskingumWeight = Fraction.One;
    }

    public void ResetVolatile()
    {
        QOutInst = DischargeM3PerSec.Zero;
        ChannelStorage = VolumeM3.Zero;
        LastStepMeanQ = DischargeM3PerSec.Zero;
        LastStepMeanQs = SedimentFluxM3PerSec.Zero;
        LastStepMinMuskingumWeight = Fraction.One;
        LastSubStepsUsed = 0;
    }
}

/// <summary>
/// Directed hydrologic link from a fixed exit sub-cell of an upstream disjoint sub-basin partition
/// into a downstream receiving partition (either across a 1,024 m macro-cell border or an internal
/// confluence boundary). Carries surface Q_out, lateral Darcy Q_sub,out, and sediment Q_s,out.
/// </summary>
public readonly struct SubBasinPartitionLink
{
    public MacroCellHydrologyState SourceCell { get; }
    public int SourcePartitionId { get; }
    public int SourceExitSubLocalIdx { get; }

    public MacroCellHydrologyState TargetCell { get; }
    public int TargetPartitionId { get; }
    public int TargetReachId { get; }
    public int TargetPondIndex { get; }
    public int TargetReceiveSubLocalIdx { get; }

    public bool IntoPondDirectly => TargetPondIndex >= 0;

    public SubBasinPartitionLink(
        MacroCellHydrologyState sourceCell,
        int sourcePartitionId,
        int sourceExitSubLocalIdx,
        MacroCellHydrologyState targetCell,
        int targetPartitionId,
        int targetReachId = -1,
        int targetPondIndex = -1,
        int targetReceiveSubLocalIdx = -1)
    {
        SourceCell = sourceCell ?? throw new ArgumentNullException(nameof(sourceCell));
        SourcePartitionId = sourcePartitionId;
        SourceExitSubLocalIdx = sourceExitSubLocalIdx;
        TargetCell = targetCell ?? throw new ArgumentNullException(nameof(targetCell));
        TargetPartitionId = targetPartitionId;
        TargetReachId = targetReachId;
        TargetPondIndex = targetPondIndex;
        TargetReceiveSubLocalIdx = targetReceiveSubLocalIdx;
    }
}

/// <summary>Exact cumulative water-volume conservation ledger for a partition or macro-cell.</summary>
public struct WatershedMassLedger
{
    public VolumeM3 InitialStorage;
    public VolumeM3 TotalPrecip;
    public VolumeM3 TotalCanopyEvapSublim;
    public VolumeM3 TotalBareSoilEvap;
    public VolumeM3 TotalTranspiration;
    public VolumeM3 TotalPondEvap;
    public VolumeM3 TotalSnowSublim;
    public VolumeM3 TotalBedSeepage;
    public VolumeM3 TotalUpstreamInflow;
    public VolumeM3 TotalExitOutflow;

    public VolumeM3 TotalEtAndEvap =>
        TotalCanopyEvapSublim + TotalBareSoilEvap + TotalTranspiration + TotalPondEvap;

    public void Reset()
    {
        InitialStorage = VolumeM3.Zero;
        TotalPrecip = VolumeM3.Zero;
        TotalCanopyEvapSublim = VolumeM3.Zero;
        TotalBareSoilEvap = VolumeM3.Zero;
        TotalTranspiration = VolumeM3.Zero;
        TotalPondEvap = VolumeM3.Zero;
        TotalSnowSublim = VolumeM3.Zero;
        TotalBedSeepage = VolumeM3.Zero;
        TotalUpstreamInflow = VolumeM3.Zero;
        TotalExitOutflow = VolumeM3.Zero;
    }
}

/// <summary>Aggregated domain water mass-conservation verification report.</summary>
public readonly struct WatershedMassBalanceReport
{
    public VolumeM3 InitialStorage { get; }
    public VolumeM3 FinalStorage { get; }
    public VolumeM3 TotalPrecip { get; }
    public VolumeM3 TotalCanopyEvapSublim { get; }
    public VolumeM3 TotalBareSoilEvap { get; }
    public VolumeM3 TotalTranspiration { get; }
    public VolumeM3 TotalPondEvap { get; }
    public VolumeM3 TotalEtAndEvap { get; }
    public VolumeM3 TotalSnowSublim { get; }
    public VolumeM3 TotalBedSeepage { get; }
    public VolumeM3 TotalDomainOutflow { get; }
    public VolumeM3 AbsResidual { get; }
    public Fraction RelativeError { get; }

    public WatershedMassBalanceReport(
        VolumeM3 initialStorage,
        VolumeM3 finalStorage,
        VolumeM3 totalPrecip,
        VolumeM3 totalCanopyEvapSublim,
        VolumeM3 totalBareSoilEvap,
        VolumeM3 totalTranspiration,
        VolumeM3 totalPondEvap,
        VolumeM3 totalSnowSublim,
        VolumeM3 totalBedSeepage,
        VolumeM3 totalDomainOutflow,
        VolumeM3 absResidual,
        Fraction relativeError)
    {
        InitialStorage = initialStorage;
        FinalStorage = finalStorage;
        TotalPrecip = totalPrecip;
        TotalCanopyEvapSublim = totalCanopyEvapSublim;
        TotalBareSoilEvap = totalBareSoilEvap;
        TotalTranspiration = totalTranspiration;
        TotalPondEvap = totalPondEvap;
        TotalEtAndEvap = totalCanopyEvapSublim + totalBareSoilEvap + totalTranspiration + totalPondEvap;
        TotalSnowSublim = totalSnowSublim;
        TotalBedSeepage = totalBedSeepage;
        TotalDomainOutflow = totalDomainOutflow;
        AbsResidual = absResidual;
        RelativeError = relativeError;
    }
}

/// <summary>Read-only point-in-time hydrological snapshot for a single 64 m unified sub-cell.</summary>
public readonly struct SubCellHydrologySnapshot
{
    public SubCellCoord Coord { get; }
    public int PartitionId { get; }
    public bool IsInitialized { get; }
    public WorldTimeSeconds LastUpdatedWorldTime { get; }
    public Meter CanopyWaterMeters { get; }
    public Meter SnowSweMeters { get; }
    public Meter SoilWaterMeters { get; }
    public Meter CumulativeInfiltrationMeters { get; }
    public Meter GroundwaterMeters { get; }
    public Fraction SoilSaturationFrac { get; }
    public Meter WaterTableDepthMeters { get; }
    public DischargeM3PerSec ReachDischargeM3PerSec { get; }
    public Meter PondStageMeters { get; }
    public Meter PondIceThicknessMeters { get; }
    public VolumeM3 PondVolumeM3 { get; }

    public SubCellHydrologySnapshot(
        SubCellCoord coord,
        int partitionId,
        bool isInitialized,
        WorldTimeSeconds lastUpdatedWorldTime,
        Meter canopyWaterMeters,
        Meter snowSweMeters,
        Meter soilWaterMeters,
        Meter cumulativeInfiltrationMeters,
        Meter groundwaterMeters,
        Fraction soilSaturationFrac,
        Meter waterTableDepthMeters,
        DischargeM3PerSec reachDischargeM3PerSec,
        Meter pondStageMeters,
        Meter pondIceThicknessMeters,
        VolumeM3 pondVolumeM3)
    {
        Coord = coord;
        PartitionId = partitionId;
        IsInitialized = isInitialized;
        LastUpdatedWorldTime = lastUpdatedWorldTime;
        CanopyWaterMeters = canopyWaterMeters;
        SnowSweMeters = snowSweMeters;
        SoilWaterMeters = soilWaterMeters;
        CumulativeInfiltrationMeters = cumulativeInfiltrationMeters;
        GroundwaterMeters = groundwaterMeters;
        SoilSaturationFrac = soilSaturationFrac;
        WaterTableDepthMeters = waterTableDepthMeters;
        ReachDischargeM3PerSec = reachDischargeM3PerSec;
        PondStageMeters = pondStageMeters;
        PondIceThicknessMeters = pondIceThicknessMeters;
        PondVolumeM3 = pondVolumeM3;
    }
}
