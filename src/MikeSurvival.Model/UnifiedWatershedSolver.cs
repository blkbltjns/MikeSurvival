using System;

namespace MikeSurvival.Model;

/// <summary>
/// Canonical meteorological forcing bundle for a single vertical step of the unified 2 m watershed solver.
/// Mirrors <c>VertParamsBuf</c> in <c>godot/Shaders/watershed_2m_vertical.glsl</c> field-for-field.
/// </summary>
public readonly struct UnifiedWatershedForcing
{
    private static readonly Fraction MmPerHourToMpsDivisor = Fraction.Of(3_600_000.0);
    private static readonly Fraction SecondsPerDay = Fraction.Of(86_400.0);
    private static readonly Fraction HoursPerDay = Fraction.Of(24.0);
    private static readonly Fraction DaysPerYear = Fraction.Of(365.0);
    private static readonly Fraction TwoPi = Fraction.Of(6.2831853071795865);
    private static readonly Fraction DegToRad = Fraction.Of(0.017453292519943295);
    private static readonly Fraction RockiesLatitudeRad = Fraction.Of(40.0 * 0.017453292519943295);
    private static readonly Fraction AxialTiltRad = Fraction.Of(23.44 * 0.017453292519943295);
    private static readonly Fraction SpringEquinoxDoy = Fraction.Of(81.0);
    private static readonly Fraction SolarNoonHour = Fraction.Of(12.0);
    private static readonly Fraction FifteenDegRad = Fraction.Of(15.0 * 0.017453292519943295);
    private static readonly Fraction MinNormSq = Fraction.Of(1.0e-12);

    public SpeedMps PrecipRateMps { get; }
    public TempC TempRefC { get; }
    public Meter RefElevAslMeters { get; }
    public IrradianceWPerM2 SolarIrradianceWPerM2 { get; }
    public Fraction SunDirX { get; }
    public Fraction SunDirY { get; }
    public Fraction SunDirZ { get; }
    public SpeedMps WindSpeedMps { get; }
    public PressureKpa VpdKpa { get; }

    public UnifiedWatershedForcing(
        SpeedMps precipRateMps,
        TempC tempRefC,
        Meter refElevAslMeters,
        IrradianceWPerM2 solarIrradianceWPerM2,
        Fraction sunDirX,
        Fraction sunDirY,
        Fraction sunDirZ,
        SpeedMps windSpeedMps,
        PressureKpa vpdKpa)
    {
        PrecipRateMps = precipRateMps;
        TempRefC = tempRefC;
        RefElevAslMeters = refElevAslMeters;
        SolarIrradianceWPerM2 = solarIrradianceWPerM2;
        SunDirX = sunDirX;
        SunDirY = sunDirY;
        SunDirZ = sunDirZ;
        WindSpeedMps = windSpeedMps;
        VpdKpa = vpdKpa;
    }

    public static UnifiedWatershedForcing FromPrecipMmPerHour(
        PrecipRateMmPerHour precipRateMmPerHour,
        TempC tempRefC,
        Meter refElevAslMeters,
        IrradianceWPerM2 solarIrradianceWPerM2,
        Fraction sunDirX,
        Fraction sunDirY,
        Fraction sunDirZ,
        SpeedMps windSpeedMps,
        PressureKpa vpdKpa)
    {
        SpeedMps precipMps = SpeedMps.Mps(precipRateMmPerHour.MmPerHour() / MmPerHourToMpsDivisor);
        return new UnifiedWatershedForcing(
            precipMps, tempRefC, refElevAslMeters, solarIrradianceWPerM2,
            sunDirX, sunDirY, sunDirZ, windSpeedMps, vpdKpa);
    }

    /// <summary>
    /// Stateless, observer-invariant forcing extraction from <see cref="RockiesWeatherModel"/> at any
    /// signed world timestamp (including negative pre-Day-0 water-year timestamps).
    /// </summary>
    public static UnifiedWatershedForcing FromRockiesWeather(
        RockiesWeatherModel weather,
        Meter sampleXMeters,
        Meter sampleZMeters,
        Meter refElevAslMeters,
        WorldTimeSeconds worldTime,
        int day0DayOfYear = 121)
    {
        if (weather is null)
            throw new ArgumentNullException(nameof(weather));

        RockiesWeatherSample sample = weather.SampleAt(sampleXMeters, sampleZMeters, refElevAslMeters, worldTime);
        SpeedMps precipMps = SpeedMps.Mps(Fraction.Max(Fraction.Zero, sample.PrecipRateMmPerHour) / MmPerHourToMpsDivisor);
        IrradianceWPerM2 solar = IrradianceWPerM2.WPerM2(Fraction.Max(Fraction.Zero, sample.SolarRadiationWPerM2));
        PressureKpa esKpa = RockiesWeatherModel.ComputeSaturationVaporPressureWaterKpa(sample.AirTempC);
        Fraction deficit = (Fraction.One - sample.RelativeHumidityFrac.Limit01()).Limit01();
        PressureKpa vpdKpa = PressureKpa.Kpa(esKpa.Kpa() * deficit);

        ComputeSolarUnitDirection40N(worldTime, day0DayOfYear, out Fraction sx, out Fraction sy, out Fraction sz);

        return new UnifiedWatershedForcing(
            precipRateMps: precipMps,
            tempRefC: sample.AirTempC,
            refElevAslMeters: refElevAslMeters,
            solarIrradianceWPerM2: solar,
            sunDirX: sx,
            sunDirY: sy,
            sunDirZ: sz,
            windSpeedMps: sample.WindSpeedMps,
            vpdKpa: vpdKpa);
    }

    /// <summary>
    /// Deterministic 40 deg N Colorado Front Range solar unit direction vector (+X east, +Y up, +Z south)
    /// for any signed world timestamp.
    /// </summary>
    public static void ComputeSolarUnitDirection40N(
        WorldTimeSeconds worldTime,
        int day0DayOfYear,
        out Fraction sunDirX,
        out Fraction sunDirY,
        out Fraction sunDirZ)
    {
        Fraction worldDays = worldTime.Seconds() / SecondsPerDay;
        Fraction dayFloor = worldDays.Floor();
        Fraction hourOfDay = (worldDays - dayFloor) * HoursPerDay;

        Fraction rawDoy = Fraction.Of(day0DayOfYear) + dayFloor;
        Fraction doy = rawDoy - (rawDoy / DaysPerYear).Floor() * DaysPerYear;

        Fraction decl = AxialTiltRad * (TwoPi * (doy - SpringEquinoxDoy) / DaysPerYear).Sin();
        Fraction hourAngle = (hourOfDay - SolarNoonHour) * FifteenDegRad;

        Fraction sinLat = RockiesLatitudeRad.Sin();
        Fraction cosLat = RockiesLatitudeRad.Cos();
        Fraction sinDecl = decl.Sin();
        Fraction cosDecl = decl.Cos();
        Fraction cosHa = hourAngle.Cos();
        Fraction sinHa = hourAngle.Sin();

        // Standard ENU solar vector (+X east, +Y up, +Z south):
        // east = -cos(decl)*sin(ha), up = sin(lat)*sin(decl) + cos(lat)*cos(decl)*cos(ha),
        // south = cos(lat)*sin(decl) - sin(lat)*cos(decl)*cos(ha) -> negated for +Z south when sun is south
        Fraction sy = sinLat * sinDecl + cosLat * cosDecl * cosHa;
        Fraction sx = -(cosDecl * sinHa);
        Fraction sz = -(cosLat * sinDecl - sinLat * cosDecl * cosHa);

        Fraction normSq = sx * sx + sy * sy + sz * sz;
        if (normSq > MinNormSq)
        {
            Fraction inv = Fraction.One / normSq.Sqrt();
            sunDirX = sx * inv;
            sunDirY = sy * inv;
            sunDirZ = sz * inv;
        }
        else
        {
            sunDirX = Fraction.Zero;
            sunDirY = Fraction.One;
            sunDirZ = Fraction.Zero;
        }
    }
}

/// <summary>
/// Single-source-of-truth physical parameter bundle shared with <c>godot/Shaders/watershed_2m_*.glsl</c>.
/// </summary>
public readonly struct UnifiedWatershedPhysicsParams
{
    private static readonly Fraction MmPerDayToMpsDivisor = Fraction.Of(86_400_000.0);

    public SpeedMps KSatVertMps { get; }
    public SpeedMps KSatLatMps { get; }
    public Meter PsiFMeters { get; }
    public Fraction ThetaE { get; }
    public Fraction SFc { get; }
    public Fraction SWp { get; }
    public Fraction LapseCPerM { get; }
    public Fraction HockTempFactorMpsPerC { get; }
    public Fraction HockRadFactorMpsPerCWm2 { get; }
    public Fraction HoodSublimBaseCoeff { get; }
    public Fraction HoodSublimWindCoeff { get; }
    public SpeedMps HoodSublimMaxRateMps { get; }
    public Fraction HoodSublimRateCoeff => HoodSublimBaseCoeff / MmPerDayToMpsDivisor;
    public ManningRoughness ManningN { get; }
    public Fraction GravityMps2 { get; }

    public UnifiedWatershedPhysicsParams(
        SpeedMps kSatVertMps,
        SpeedMps kSatLatMps,
        Meter psiFMeters,
        Fraction thetaE,
        Fraction sFc,
        Fraction sWp,
        Fraction lapseCPerM,
        Fraction hockTempFactorMpsPerC,
        Fraction hockRadFactorMpsPerCWm2,
        Fraction hoodSublimBaseCoeff,
        Fraction hoodSublimWindCoeff,
        SpeedMps hoodSublimMaxRateMps,
        ManningRoughness manningN,
        Fraction gravityMps2)
    {
        KSatVertMps = kSatVertMps;
        KSatLatMps = kSatLatMps;
        PsiFMeters = Meter.Max(Meter.Zero, psiFMeters);
        ThetaE = thetaE.LimitTo(Fraction.Of(0.05), Fraction.Of(0.85));
        SFc = sFc.LimitTo(Fraction.Of(0.10), Fraction.Of(0.95));
        SWp = sWp.LimitTo(Fraction.Of(0.01), SFc);
        LapseCPerM = Fraction.Max(Fraction.Zero, lapseCPerM);
        HockTempFactorMpsPerC = Fraction.Max(Fraction.Zero, hockTempFactorMpsPerC);
        HockRadFactorMpsPerCWm2 = Fraction.Max(Fraction.Zero, hockRadFactorMpsPerCWm2);
        HoodSublimBaseCoeff = Fraction.Max(Fraction.Zero, hoodSublimBaseCoeff);
        HoodSublimWindCoeff = Fraction.Max(Fraction.Zero, hoodSublimWindCoeff);
        HoodSublimMaxRateMps = SpeedMps.Max(SpeedMps.Zero, hoodSublimMaxRateMps);
        ManningN = manningN;
        GravityMps2 = Fraction.Max(Fraction.Of(0.1), gravityMps2);
    }

    public static UnifiedWatershedPhysicsParams Default { get; } = new(
        kSatVertMps: UnifiedWatershedConstants.KsMps,
        kSatLatMps: UnifiedWatershedConstants.DarcyLateralK,
        psiFMeters: UnifiedWatershedConstants.PsiF,
        thetaE: UnifiedWatershedConstants.ThetaE,
        sFc: UnifiedWatershedConstants.SFc,
        sWp: UnifiedWatershedConstants.SWp,
        lapseCPerM: Fraction.Of(0.0065),
        hockTempFactorMpsPerC: UnifiedWatershedConstants.HockMeltFactor / MmPerDayToMpsDivisor,
        hockRadFactorMpsPerCWm2: UnifiedWatershedConstants.HockRadiationMeltFactor / MmPerDayToMpsDivisor,
        hoodSublimBaseCoeff: UnifiedWatershedConstants.HoodSublimCoeff,
        hoodSublimWindCoeff: UnifiedWatershedConstants.HoodSublimWindCoeff,
        hoodSublimMaxRateMps: SpeedMps.Mps(UnifiedWatershedConstants.HoodSublimMaxMmPerDay / MmPerDayToMpsDivisor),
        manningN: UnifiedWatershedConstants.ManningN,
        gravityMps2: UnifiedWatershedConstants.GravityMps2);
}

/// <summary>
/// Upstream tributary inflow injection applied at a specific 2 m entry cell during an SWE substep.
/// Mirrors <c>EntryInflow</c> in <c>godot/Shaders/watershed_2m_surface_swe.glsl</c>.
/// </summary>
public readonly struct UnifiedUpstreamEntryInflow
{
    public int CellX { get; }
    public int CellZ { get; }
    public Meter AddDepthMeters { get; }

    public UnifiedUpstreamEntryInflow(int cellX, int cellZ, Meter addDepthMeters)
    {
        CellX = cellX;
        CellZ = cellZ;
        AddDepthMeters = Meter.Max(Meter.Zero, addDepthMeters);
    }

    public static UnifiedUpstreamEntryInflow FromDischarge(
        int cellX,
        int cellZ,
        DischargeM3PerSec discharge,
        WorldSeconds subStepDuration,
        AreaM2 cellAreaM2)
    {
        VolumeM3 vol = discharge * subStepDuration;
        Meter depth = vol / cellAreaM2;
        return new UnifiedUpstreamEntryInflow(cellX, cellZ, depth);
    }
}

/// <summary>
/// Exact SI volumetric water-budget audit across all in-basin 2 m cells of a sub-basin.
/// </summary>
public readonly struct UnifiedBasinMassAudit
{
    public VolumeM3 SweVolumeM3 { get; }
    public VolumeM3 SoilWaterVolumeM3 { get; }
    public VolumeM3 SurfaceWaterVolumeM3 { get; }
    public VolumeM3 CanopyStoreVolumeM3 { get; }
    public VolumeM3 TotalStoredVolumeM3 { get; }
    public VolumeM3 CumulativeLossVolumeM3 { get; }
    public VolumeM3 TotalAccountedVolumeM3 { get; }
    public VolumeM3 CumulativeMouthOutflowVolumeM3 { get; }
    public VolumeM3 InitialStoredVolumeM3 { get; }
    public VolumeM3 CumulativeEffectiveInputVolumeM3 { get; }
    public VolumeM3 CumulativeUpstreamInflowVolumeM3 { get; }
    public VolumeM3 AbsoluteResidualVolumeM3 { get; }
    public Fraction RelativeMassErrorFrac { get; }

    public UnifiedBasinMassAudit(
        VolumeM3 sweVolumeM3,
        VolumeM3 soilWaterVolumeM3,
        VolumeM3 surfaceWaterVolumeM3,
        VolumeM3 canopyStoreVolumeM3,
        VolumeM3 cumulativeLossVolumeM3,
        VolumeM3 cumulativeMouthOutflowVolumeM3,
        VolumeM3 initialStoredVolumeM3,
        VolumeM3 cumulativeEffectiveInputVolumeM3,
        VolumeM3 cumulativeUpstreamInflowVolumeM3)
    {
        SweVolumeM3 = sweVolumeM3;
        SoilWaterVolumeM3 = soilWaterVolumeM3;
        SurfaceWaterVolumeM3 = surfaceWaterVolumeM3;
        CanopyStoreVolumeM3 = canopyStoreVolumeM3;
        TotalStoredVolumeM3 = sweVolumeM3 + soilWaterVolumeM3 + surfaceWaterVolumeM3 + canopyStoreVolumeM3;
        CumulativeLossVolumeM3 = cumulativeLossVolumeM3;
        TotalAccountedVolumeM3 = TotalStoredVolumeM3 + cumulativeLossVolumeM3;
        CumulativeMouthOutflowVolumeM3 = cumulativeMouthOutflowVolumeM3;
        InitialStoredVolumeM3 = initialStoredVolumeM3;
        CumulativeEffectiveInputVolumeM3 = cumulativeEffectiveInputVolumeM3;
        CumulativeUpstreamInflowVolumeM3 = cumulativeUpstreamInflowVolumeM3;

        Fraction expected = (initialStoredVolumeM3 + cumulativeEffectiveInputVolumeM3 + cumulativeUpstreamInflowVolumeM3).CubicMeters();
        Fraction actual = TotalAccountedVolumeM3.CubicMeters();
        Fraction absDiff = (actual - expected).Abs();
        AbsoluteResidualVolumeM3 = VolumeM3.CubicMeters(absDiff);
        Fraction denom = Fraction.Max(expected, Fraction.Of(1.0e-9));
        RelativeMassErrorFrac = absDiff / denom;
    }
}
