using System;
using System.Collections.Generic;

namespace MikeSurvival.Model;

/// <summary>
/// Pure unit-typed physical kernels for the Tier-1 Unified Multi-Rate Watershed History Engine:
/// - Tetens / Clausius-Clapeyron saturation vapor pressure &amp; slope
/// - Integrated Green-Ampt infiltration (Rawls et al. 1983)
/// - Dupuit-Forchheimer Darcy lateral drainage (Padé [2/2] for x &lt;= 0.5)
/// - Leopold-Maddock / Hey-Thorne / Rickenmann-Recking (2011) steep-stream hydraulics
/// - Todini (2007) storage-consistent reach-aggregated Muskingum-Cunge routing
/// - USGS Oct-1 Water Year spin-up anchor calculation
/// </summary>
public static class WatershedHydrologyPhysics
{
    public static readonly Fraction GravityMps2 = Fraction.Of(9.80665);
    public static readonly Fraction DdfMmPerDayC = Fraction.Of(4.5);               // Hock (1999)
    public static readonly Fraction ASnowMeltMmPerDayCWPerM2 = Fraction.Of(0.008); // Hock (1999)
    public static readonly Fraction SublimBaseMmPerDayKpa = Fraction.Of(0.95);     // Hood et al. (1999)
    public static readonly Fraction SublimWindCoeffPerMps = Fraction.Of(0.45);     // Hood et al. (1999)
    public static readonly Fraction SublimMaxMmPerDay = Fraction.Of(2.2);          // Hood et al. (1999)

    // Sandy-loam alpine regolith parameters (Rawls et al. 1983: theta_e = 0.412, theta_fc = 0.207 -> S_fc = 0.502)
    public static readonly SpeedMps SoilKsMps = SpeedMps.Mps(Fraction.Of(0.0109 / 3600.0));
    public static readonly Fraction SoilEffectivePorosity = Fraction.Of(0.412);
    public static readonly Fraction SoilFieldCapacityFrac = Fraction.Of(0.502);
    public static readonly Meter SoilSuctionHeadMeters = Meter.Create(0.1101);
    public static readonly SpeedMps SoilKLatMps = SpeedMps.Mps(Fraction.Of(1.0 / 3600.0));
    public static readonly WorldSeconds WettingFrontRedistTauSec = WorldSeconds.Seconds(12.0 * 3600.0);
    public static readonly WorldSeconds GwBaseflowRecessionTauSec = WorldSeconds.Seconds(45.0 * 86400.0);

    public static readonly Meter CobbleD84Meters = Meter.Create(0.14); // Jarrett (1984)

    private static readonly Fraction HalfFrac = Fraction.Of(0.5);
    private static readonly Fraction TwoFrac = Fraction.Of(2.0);
    private static readonly Fraction ThreeFrac = Fraction.Of(3.0);
    private static readonly Fraction EightFrac = Fraction.Of(8.0);
    private static readonly Fraction OneTwelfthFrac = Fraction.Of(1.0 / 12.0);
    private static readonly Fraction FiveThirdsFrac = Fraction.Of(5.0 / 3.0);
    private static readonly Fraction SixteenFrac = Fraction.Of(16.0);

    private static readonly Fraction TetensE0Kpa = Fraction.Of(0.6108);
    private static readonly Fraction TetensWaterA = Fraction.Of(17.27);
    private static readonly Fraction TetensWaterB = Fraction.Of(237.3);
    private static readonly Fraction TetensWaterSlopeNum = Fraction.Of(4098.0);
    private static readonly Fraction TetensIceA = Fraction.Of(21.875);
    private static readonly Fraction TetensIceB = Fraction.Of(265.5);
    private static readonly Fraction MinVaporKpa = Fraction.Of(1e-6);

    private static readonly Fraction MinGreenAmptPsiM = Fraction.Of(1e-12);
    private static readonly Fraction GreenAmptTol = Fraction.Of(1e-13);

    private static readonly Fraction MinHydraulicsQ = Fraction.Of(1e-4);
    private static readonly Fraction MinHydraulicsSlope = Fraction.Of(1e-4);
    private static readonly Fraction WidthCoeff = Fraction.Of(2.73); // Hey & Thorne (1986) Type III
    private static readonly Fraction RrCoeff = Fraction.Of(1.443);
    private static readonly Fraction RrExp1 = Fraction.Of(0.6);
    private static readonly Fraction RrDiv = Fraction.Of(43.78);
    private static readonly Fraction RrExp2 = Fraction.Of(0.8214);
    private static readonly Fraction RrExp3 = Fraction.Of(-0.2435);
    private static readonly Fraction MinVelocityMps = Fraction.Of(0.05);

    private static readonly Fraction MinMcQRef = Fraction.Of(0.02);
    private static readonly Fraction MaxMcX = Fraction.Of(0.49);
    private static readonly Fraction MinMcKSec = Fraction.Of(1e-6);
    private static readonly Fraction McStabilityEps = Fraction.Of(1e-9);
    private static readonly Fraction CobbleD84M = CobbleD84Meters.Meters();
    private static readonly Fraction CobbleD84Cubed = CobbleD84M * CobbleD84M * CobbleD84M;

    /// <summary>Tetens saturation vapor pressure over liquid water (kPa).</summary>
    public static PressureKpa ComputeSaturationVaporPressureWaterKpa(TempC tempC)
    {
        Fraction tc = tempC.Celsius();
        Fraction es = TetensE0Kpa * (TetensWaterA * tc / (tc + TetensWaterB)).Exp();
        return PressureKpa.Kpa(Fraction.Max(MinVaporKpa, es));
    }

    /// <summary>Slope of liquid-water saturation vapor pressure curve Delta = de_s/dT (kPa/C).</summary>
    public static VaporPressureSlopeKpaPerC ComputeVaporPressureSlopeKpaPerC(TempC tempC, PressureKpa esWaterKpa)
    {
        Fraction denom = tempC.Celsius() + TetensWaterB;
        Fraction delta = TetensWaterSlopeNum * esWaterKpa.Kpa() / (denom * denom);
        return VaporPressureSlopeKpaPerC.KpaPerC(Fraction.Max(MinVaporKpa, delta));
    }

    /// <summary>Tetens saturation vapor pressure over ice (kPa).</summary>
    public static PressureKpa ComputeSaturationVaporPressureIceKpa(TempC tempC)
    {
        Fraction tc = tempC.Celsius();
        Fraction es = TetensE0Kpa * (TetensIceA * tc / (tc + TetensIceB)).Exp();
        return PressureKpa.Kpa(Fraction.Max(MinVaporKpa, es));
    }

    /// <summary>
    /// Computes the canonical USGS Water Year spin-up start day (Oct 1, DOY 274) relative to Day 0.
    /// </summary>
    public static long ComputeWaterYearStartDay(Fraction day0DayOfYear, bool requireFullPriorWaterYear = false)
    {
        int doy0 = day0DayOfYear.FloorToInt();
        int daysSinceLastOct1 = doy0 >= WatershedHistoryConstants.UsgsWaterYearStartDayOfYear
            ? (doy0 - WatershedHistoryConstants.UsgsWaterYearStartDayOfYear)
            : (doy0 + 365 - WatershedHistoryConstants.UsgsWaterYearStartDayOfYear);

        if (requireFullPriorWaterYear)
            return -(daysSinceLastOct1 + 365);

        return daysSinceLastOct1 < 120 ? -(daysSinceLastOct1 + 365) : -daysSinceLastOct1;
    }

    /// <summary>
    /// Implicit analytical-Newton solution of the integrated Green-Ampt equation
    /// dF - psi*dTheta * ln((F0 + dF + psi*dTheta) / (F0 + psi*dTheta)) = Ks * dt.
    /// </summary>
    public static Meter SolveIntegratedGreenAmptStep(Meter cumInfilF0, Meter psiDelta, Meter ksDt)
    {
        Fraction ksDtM = ksDt.Meters();
        if (ksDtM <= Fraction.Zero)
            return Meter.Zero;

        Fraction psiM = psiDelta.Meters();
        if (psiM <= MinGreenAmptPsiM)
            return ksDt;

        Fraction f0M = Fraction.Max(Fraction.Zero, cumInfilF0.Meters());
        Fraction a = f0M + psiM;
        Fraction disc = ksDtM * ksDtM + EightFrac * ksDtM * psiM;
        Fraction df = ksDtM + HalfFrac * (disc.Sqrt() - ksDtM) * (psiM / a);
        if (df < ksDtM)
            df = ksDtM;

        for (int it = 0; it < 5; it++)
        {
            Fraction f1 = f0M + df;
            Fraction g = df - psiM * ((f1 + psiM) / a).Log() - ksDtM;
            Fraction dg = Fraction.One - psiM / (f1 + psiM);
            if (dg <= MinGreenAmptPsiM)
                break;

            Fraction step = g / dg;
            df = df - step;
            if (df < ksDtM)
                df = ksDtM;
            if (step.Abs() <= GreenAmptTol * (Fraction.One + df))
                break;
        }

        return Meter.Meters(df);
    }

    /// <summary>
    /// Unconditionally stable Dupuit-Forchheimer Darcy lateral drainage using Padé [2/2]
    /// for 1 - exp(-x) when x &lt;= 0.5 (exact to &lt; 1e-6, strictly in [0, 1)).
    /// </summary>
    public static Meter ComputeDarcyLateralOutflow(
        Meter soilWater,
        Meter soilCap,
        Meter soilFieldCap,
        Fraction darcyBaseLambdaPerSec,
        WorldSeconds dt)
    {
        Fraction swM = soilWater.Meters();
        Fraction capM = soilCap.Meters();
        Fraction mobM = swM - soilFieldCap.Meters();
        if (mobM <= Fraction.Zero || darcyBaseLambdaPerSec <= Fraction.Zero || capM <= Fraction.Zero)
            return Meter.Zero;

        Fraction sat = (swM / capM).Limit01();
        Fraction x = darcyBaseLambdaPerSec * (Fraction.One + ThreeFrac * sat * sat) * dt.Seconds();
        Fraction drainFrac = x <= HalfFrac
            ? x / (Fraction.One + HalfFrac * x + OneTwelfthFrac * x * x)
            : (Fraction.One - (-x).Exp());

        return Meter.Meters(mobM * drainFrac);
    }

    /// <summary>
    /// Closed-form mountain open-channel hydraulics:
    /// Leopold-Maddock / Hey-Thorne width W = 2.73 * Q^0.5, Rickenmann-Recking (2011) velocity V,
    /// continuity depth D = Q / (W * V), and kinematic flood-wave celerity c_k = (5/3) * V.
    /// </summary>
    public static MountainHydraulicsSample SolveMountainHydraulics(
        DischargeM3PerSec discharge,
        ChannelSlope bedSlope)
    {
        Fraction q = Fraction.Max(discharge.CubicMetersPerSec(), MinHydraulicsQ);
        Fraction s = Fraction.Max(bedSlope.RiseOverRun(), MinHydraulicsSlope);

        Fraction widthM = WidthCoeff * q.Sqrt();
        Fraction unitQ = q / widthM;
        Fraction qStarStar = unitQ / (GravityMps2 * s * CobbleD84Cubed).Sqrt();
        Fraction uStarStar = RrCoeff * qStarStar.Pow(RrExp1)
            * (Fraction.One + (qStarStar / RrDiv).Pow(RrExp2)).Pow(RrExp3);

        Fraction velMps = Fraction.Max(MinVelocityMps, uStarStar * (GravityMps2 * s * CobbleD84M).Sqrt());
        Fraction depthM = unitQ / velMps;
        Fraction celerityMps = FiveThirdsFrac * velMps;

        return new MountainHydraulicsSample(
            Meter.Meters(widthM),
            Meter.Meters(depthM),
            SpeedMps.Mps(velMps),
            SpeedMps.Mps(celerityMps));
    }

    /// <summary>
    /// Todini (2007) storage-consistent variable-parameter Muskingum-Cunge reach routing.
    /// Carries explicit channel storage V_c, enforces strict positivity (2 K X &lt;= subDt &lt;= 2 K (1 - X))
    /// via adaptive sub-stepping (equilibrium storage on daily/quasi-steady ticks), guarantees zero
    /// negative discharge ringing, and records exact step-mean Q_bar = V_out / dt closing mass to ~1e-15.
    /// </summary>
    public static void StepMuskingumCungeExact(
        Meter reachLength,
        ChannelSlope bedSlope,
        WorldSeconds dt,
        bool isDailyQuasiSteady,
        DischargeM3PerSec qInStepMean,
        DischargeM3PerSec qLatStepMean,
        ref DischargeM3PerSec qOutInst,
        ref VolumeM3 channelStorage,
        out DischargeM3PerSec qOutStepMean,
        out int subStepsUsed,
        out Fraction minWeightObserved)
    {
        Fraction dtSec = dt.Seconds();
        Fraction totalInRate = qInStepMean.CubicMetersPerSec() + qLatStepMean.CubicMetersPerSec();
        Fraction qPrevInst = qOutInst.CubicMetersPerSec();
        Fraction storageM3 = channelStorage.CubicMeters();

        Fraction qRef = Fraction.Max(MinMcQRef, HalfFrac * (totalInRate + qPrevInst));
        MountainHydraulicsSample hyd = SolveMountainHydraulics(DischargeM3PerSec.M3PerSec(qRef), bedSlope);
        Fraction widthM = hyd.WidthMeters.Meters();
        Fraction celerityMps = Fraction.Max(MinVelocityMps, hyd.CelerityMps.Mps());

        Fraction lengthM = reachLength.Meters();
        Fraction kSec = lengthM / celerityMps;
        Fraction s0 = Fraction.Max(bedSlope.RiseOverRun(), MinHydraulicsSlope);

        if (isDailyQuasiSteady || dtSec > SixteenFrac * kSec)
        {
            Fraction vAvail = storageM3 + totalInRate * dtSec;
            Fraction vTarget = Fraction.Min(vAvail, kSec * totalInRate);
            Fraction vOut = Fraction.Max(Fraction.Zero, vAvail - vTarget);
            channelStorage = VolumeM3.CubicMeters(vTarget);
            qOutStepMean = DischargeM3PerSec.M3PerSec(vOut / dtSec);
            qOutInst = qOutStepMean;
            subStepsUsed = 1;
            minWeightObserved = Fraction.Zero;
            return;
        }

        Fraction xRaw = HalfFrac * (Fraction.One - qRef / (widthM * s0 * celerityMps * Fraction.Max(Fraction.One, lengthM)));
        Fraction xBase = xRaw.LimitTo(Fraction.Zero, MaxMcX);

        Fraction maxStableDt = Fraction.Max(Fraction.One, TwoFrac * kSec * (Fraction.One - xBase));
        int nSub = ModelMath.CeilingSubsteps(dtSec / maxStableDt, maxSubsteps: 128);
        Fraction subDt = dtSec / Fraction.Of(nSub);

        Fraction xUpper = Fraction.Min(MaxMcX, subDt / (TwoFrac * Fraction.Max(MinMcKSec, kSec)));
        Fraction x = xBase.LimitTo(Fraction.Zero, xUpper);

        if (subDt > TwoFrac * kSec * (Fraction.One - x) + McStabilityEps)
        {
            Fraction vAvail = storageM3 + totalInRate * dtSec;
            Fraction vTarget = Fraction.Min(vAvail, kSec * totalInRate);
            Fraction vOut = Fraction.Max(Fraction.Zero, vAvail - vTarget);
            channelStorage = VolumeM3.CubicMeters(vTarget);
            qOutStepMean = DischargeM3PerSec.M3PerSec(vOut / dtSec);
            qOutInst = qOutStepMean;
            subStepsUsed = 1;
            minWeightObserved = Fraction.Zero;
            return;
        }

        Fraction twoKx = TwoFrac * kSec * x;
        Fraction twoKOneMinusX = TwoFrac * kSec * (Fraction.One - x);
        Fraction denom = twoKOneMinusX + subDt;
        Fraction c0 = (subDt - twoKx) / denom;
        Fraction c1 = (subDt + twoKx) / denom;
        Fraction c2 = (twoKOneMinusX - subDt) / denom;
        minWeightObserved = Fraction.Min(c0, Fraction.Min(c1, c2));

        Fraction totalVolOut = Fraction.Zero;
        Fraction vInSub = totalInRate * subDt;
        Fraction invDenom = Fraction.One / denom;

        for (int step = 0; step < nSub; step++)
        {
            Fraction rhs = TwoFrac * storageM3 + TwoFrac * vInSub - subDt * qPrevInst - twoKx * totalInRate;
            Fraction qNext = rhs > Fraction.Zero ? rhs * invDenom : Fraction.Zero;

            Fraction vOutSub = HalfFrac * (qPrevInst + qNext) * subDt;
            Fraction vAvailSub = storageM3 + vInSub;
            if (vOutSub > vAvailSub)
            {
                vOutSub = vAvailSub;
                qNext = Fraction.Max(Fraction.Zero, (TwoFrac * vOutSub / subDt) - qPrevInst);
                if (HalfFrac * (qPrevInst + qNext) * subDt > vAvailSub)
                {
                    vOutSub = vAvailSub;
                    qNext = vAvailSub / subDt;
                }
            }

            storageM3 = Fraction.Max(Fraction.Zero, vAvailSub - vOutSub);
            qPrevInst = qNext;
            totalVolOut = totalVolOut + vOutSub;
        }

        channelStorage = VolumeM3.CubicMeters(storageM3);
        qOutInst = DischargeM3PerSec.M3PerSec(qPrevInst);
        qOutStepMean = DischargeM3PerSec.M3PerSec(totalVolOut / dtSec);
        subStepsUsed = nSub;
    }
}

/// <summary>
/// Tier-1 Unified Multi-Rate Watershed History Engine (<see cref="AdvanceUpstreamWatershedTo"/>).
/// Advances strictly disjoint upstream 64 m sub-basin partitions in lockstep per canonical
/// USGS Water Year daily (&lt; Day -14) and fixed sub-daily (&gt;= Day -14) tick using pure
/// deterministic <see cref="RockiesWeatherModel"/> forcing, lazy pooled async-frontier
/// <see cref="OutflowHydrographRing"/> buffers, epoch-range lockstep replay guard, and
/// bit-exact backward time-jump reversibility.
/// </summary>
public sealed class WatershedHydrologyHistory
{
    private static readonly Fraction TinyTimeTolSec = Fraction.Of(1e-6);

    private readonly List<MacroCellHydrologyState> _allCells = new();
    private readonly Dictionary<MacroCellCoord, MacroCellHydrologyState> _cellLookup = new();
    private WatershedTickWeatherFrameBuilder _tickFrameBuilder;
    private int _waterStageRevision;

    public WatershedWeatherSampler WeatherSampler { get; private set; }
    public SubCellVegetationCouplingProvider? VegetationProvider { get; set; }
    public Action<MacroCellHydrologyState, int, WorldTimeSeconds, WatershedTickWeatherFrame>? OnPartitionMidnightTick { get; set; }
    public Action<MacroCellHydrologyState, int>? OnPartitionReset { get; set; }
    public OutflowHydrographRingPool RingPool { get; }

    public long WaterYearStartDay { get; private set; }
    public long SubDailyStartDay { get; }
    public int SubDailyStepHours { get; }
    public int SubDailySlotsPerDay => 24 / SubDailyStepHours;
    public WorldSeconds SubDailyStepDuration => WorldSeconds.Seconds(Fraction.Of(SubDailyStepHours) * WatershedHistoryConstants.SecondsPerHourFrac);
    public WorldTimeSeconds WaterYearStartTime => WorldTimeSeconds.FromDays(Fraction.Of(WaterYearStartDay));
    public WorldTimeSeconds SubDailyStartTime => WorldTimeSeconds.FromDays(Fraction.Of(SubDailyStartDay));

    public int WaterStageRevision => _waterStageRevision;
    public int RingEvictionReplayCount { get; private set; }
    public int ActiveAsyncRingCount => RingPool.ActiveAllocatedCount;
    public int PooledRingCount => RingPool.PooledCount;
    public int ActiveAsyncRingBytes => RingPool.ActiveMemoryBytes;

    public IReadOnlyList<MacroCellHydrologyState> AllCells => _allCells;

    public WatershedHydrologyHistory(
        RockiesWeatherModel weatherModel,
        bool requireFullPriorWaterYear = false,
        long subDailyStartDay = WatershedHistoryConstants.DefaultSubDailyStartDay,
        int subDailyStepHours = 1,
        int hourlyRingCapacity = WatershedHistoryConstants.DefaultHourlyRingCapacity,
        int dailyRingCapacity = WatershedHistoryConstants.DefaultDailyRingCapacity,
        SubCellVegetationCouplingProvider? vegetationProvider = null)
        : this(
            WatershedWeatherSamplers.FromRockiesModel(weatherModel ?? throw new ArgumentNullException(nameof(weatherModel))),
            WatershedWeatherSamplers.ComputeImmutableStartDayOfYear(weatherModel),
            requireFullPriorWaterYear,
            subDailyStartDay,
            subDailyStepHours,
            hourlyRingCapacity,
            dailyRingCapacity,
            vegetationProvider,
            WatershedWeatherSamplers.CreateRockiesTickFrameBuilder(weatherModel))
    {
    }

    public WatershedHydrologyHistory(
        WatershedWeatherSampler weatherSampler,
        Fraction day0DayOfYear,
        bool requireFullPriorWaterYear = false,
        long subDailyStartDay = WatershedHistoryConstants.DefaultSubDailyStartDay,
        int subDailyStepHours = 1,
        int hourlyRingCapacity = WatershedHistoryConstants.DefaultHourlyRingCapacity,
        int dailyRingCapacity = WatershedHistoryConstants.DefaultDailyRingCapacity,
        SubCellVegetationCouplingProvider? vegetationProvider = null,
        WatershedTickWeatherFrameBuilder? tickFrameBuilder = null)
    {
        WeatherSampler = weatherSampler ?? throw new ArgumentNullException(nameof(weatherSampler));
        if (subDailyStepHours <= 0 || 24 % subDailyStepHours != 0)
            throw new ArgumentOutOfRangeException(nameof(subDailyStepHours), "SubDailyStepHours must divide 24 evenly (e.g. 1, 2, 3, 4, 6).");

        WaterYearStartDay = WatershedHydrologyPhysics.ComputeWaterYearStartDay(day0DayOfYear, requireFullPriorWaterYear);
        SubDailyStartDay = subDailyStartDay;
        SubDailyStepHours = subDailyStepHours;
        RingPool = new OutflowHydrographRingPool(hourlyRingCapacity, dailyRingCapacity);
        VegetationProvider = vegetationProvider;
        _tickFrameBuilder = tickFrameBuilder ?? ((t0, dt, isDaily) => WatershedTickWeatherFrame.FromCustomSampler(WeatherSampler, t0, dt, isDaily));
    }

    public void RegisterCell(MacroCellHydrologyState cell, bool openWorldBorderExitsByDefault = false)
    {
        if (cell is null)
            throw new ArgumentNullException(nameof(cell));
        if (_cellLookup.ContainsKey(cell.Coord))
            throw new InvalidOperationException($"Macro-cell {cell.Coord} is already registered.");

        cell.PrecomputePartitionsAndTopology(openWorldBorderExitsByDefault);
        _cellLookup.Add(cell.Coord, cell);
        _allCells.Add(cell);
        _allCells.Sort((a, b) => a.Coord.CompareTo(b.Coord));
    }

    public bool TryGetCell(MacroCellCoord coord, out MacroCellHydrologyState? cell)
        => _cellLookup.TryGetValue(coord, out cell);

    /// <summary>Builds a hoisted 24-hour diurnal weather frame for <paramref name="dayStartTime"/>.</summary>
    internal WatershedTickWeatherFrame BuildDailyWeatherFrame(WorldTimeSeconds dayStartTime)
        => _tickFrameBuilder(dayStartTime, WatershedHistoryConstants.SecondsPerDay, isDailyTick: true);

    /// <summary>Replaces a registered macro-cell only if none of its partitions have been initialized yet.</summary>
    internal bool TryReplaceUninitializedCell(MacroCellHydrologyState replacement, bool openWorldBorderExitsByDefault = false)
    {
        if (replacement is null)
            throw new ArgumentNullException(nameof(replacement));
        if (!_cellLookup.TryGetValue(replacement.Coord, out MacroCellHydrologyState? existing) || existing is null)
            return false;

        for (int p = 0; p < existing.PartitionCount; p++)
        {
            if (existing.IsPartitionInitialized(p))
                return false;
        }

        replacement.PrecomputePartitionsAndTopology(openWorldBorderExitsByDefault);
        _cellLookup[replacement.Coord] = replacement;
        for (int i = 0; i < _allCells.Count; i++)
        {
            if (_allCells[i].Coord == replacement.Coord)
            {
                _allCells[i] = replacement;
                break;
            }
        }
        return true;
    }

    public MacroCellHydrologyState GetCell(int cellX, int cellZ)
        => _cellLookup[new MacroCellCoord(cellX, cellZ)];

    /// <summary>Registers a directed hydrologic link between an upstream partition exit and a downstream partition.</summary>
    public void ConnectPartitions(in SubBasinPartitionLink link)
    {
        link.SourceCell.RegisterOutgoingLink(in link);
        link.TargetCell.RegisterIncomingLink(in link);
    }

    /// <summary>First-class queryable soil saturation fraction [0, 1] at global 64 m sub-cell coordinates.</summary>
    public Fraction SampleSoilSaturationFrac(int worldSubX, int worldSubZ)
    {
        var coord = new SubCellCoord(worldSubX, worldSubZ);
        if (!_cellLookup.TryGetValue(coord.MacroCell, out MacroCellHydrologyState? cell) || cell is null)
            return Fraction.Zero;
        return cell.SampleSoilSaturationFrac(coord.LocalSubX, coord.LocalSubZ);
    }

    /// <summary>
    /// Returns the local macro-cell water-stage revision owning global 64 m sub-cell
    /// (<paramref name="worldSubX"/>, <paramref name="worldSubZ"/>), or 0 if that macro-cell is not yet loaded.
    /// Allows near-field dynamic blocks to react strictly to their own watershed partition rather than global focus.
    /// </summary>
    public int GetSubCellWaterStageRevision(int worldSubX, int worldSubZ)
    {
        var coord = new SubCellCoord(worldSubX, worldSubZ);
        if (!_cellLookup.TryGetValue(coord.MacroCell, out MacroCellHydrologyState? cell) || cell is null)
            return 0;
        return cell.WaterStageRevision;
    }

    /// <summary>
    /// Re-anchors this watershed history engine to an updated or calendar-reset
    /// <see cref="RockiesWeatherModel"/>, resetting all volatile partition water state back to the
    /// new USGS Oct-1 Water Year anchor while preserving all registered topology and persisted
    /// player dam/trench modifications.
    /// </summary>
    public void ReanchorWeather(RockiesWeatherModel weatherModel, bool requireFullPriorWaterYear = false)
    {
        if (weatherModel is null)
            throw new ArgumentNullException(nameof(weatherModel));

        WeatherSampler = WatershedWeatherSamplers.FromRockiesModel(weatherModel);
        _tickFrameBuilder = WatershedWeatherSamplers.CreateRockiesTickFrameBuilder(weatherModel);
        WaterYearStartDay = WatershedHydrologyPhysics.ComputeWaterYearStartDay(
            WatershedWeatherSamplers.ComputeImmutableStartDayOfYear(weatherModel),
            requireFullPriorWaterYear);

        for (int c = 0; c < _allCells.Count; c++)
        {
            MacroCellHydrologyState cell = _allCells[c];
            for (int p = 0; p < cell.PartitionCount; p++)
            {
                if (cell.IsPartitionInitialized(p))
                {
                    cell.ResetPartitionVolatileToWaterYearAnchor(p, WaterYearStartTime, RingPool);
                    OnPartitionReset?.Invoke(cell, p);
                }
            }
        }
        _waterStageRevision++;
    }

    /// <summary>Non-throwing O(1) hydrological snapshot lookup for global 64 m sub-cell coordinates.</summary>
    public bool TryGetSubCellSnapshot(int worldSubX, int worldSubZ, out SubCellHydrologySnapshot snapshot)
    {
        var coord = new SubCellCoord(worldSubX, worldSubZ);
        if (!_cellLookup.TryGetValue(coord.MacroCell, out MacroCellHydrologyState? cell) || cell is null)
        {
            snapshot = default;
            return false;
        }
        snapshot = cell.GetSubCellSnapshot(coord.LocalSubX, coord.LocalSubZ);
        return snapshot.IsInitialized;
    }

    /// <summary>
    /// Propagates a player log/boulder dam or trench modification into the owning macro-cell
    /// partition's <see cref="BasinStageStorageState"/> so water backs up or drains genuinely off-screen.
    /// </summary>
    public bool ApplyPlayerHydraulicEdit(int worldSubX, int worldSubZ, Meter sillDeltaMeters, AreaM2 damGapAreaM2)
    {
        var coord = new SubCellCoord(worldSubX, worldSubZ);
        if (!_cellLookup.TryGetValue(coord.MacroCell, out MacroCellHydrologyState? cell) || cell is null)
            return false;

        if (!cell.ApplyPlayerHydraulicEdit(coord.LocalSubIndex, sillDeltaMeters, damGapAreaM2))
            return false;

        _waterStageRevision++;
        return true;
    }

    /// <summary>Reads a point-in-time hydrological snapshot for global 64 m sub-cell coordinates.</summary>
    public SubCellHydrologySnapshot SampleSubCell(int worldSubX, int worldSubZ)
    {
        var coord = new SubCellCoord(worldSubX, worldSubZ);
        MacroCellHydrologyState cell = _cellLookup[coord.MacroCell];
        return cell.GetSubCellSnapshot(coord.LocalSubX, coord.LocalSubZ);
    }

    /// <summary>
    /// Advances strictly the disjoint upstream 64 m sub-basin watershed draining to global 64 m sub-cell
    /// (<paramref name="worldSubX"/>, <paramref name="worldSubZ"/>) up to <paramref name="targetWorldTime"/>.
    /// Sub-cells on the opposite side of a ridge divide inside the same 1,024 m macro-cell stay untouched.
    /// </summary>
    public void AdvanceUpstreamWatershedTo(int worldSubX, int worldSubZ, WorldTimeSeconds targetWorldTime)
    {
        var subCoord = new SubCellCoord(worldSubX, worldSubZ);
        MacroCellHydrologyState cell = _cellLookup[subCoord.MacroCell];
        int partitionId = cell.SubToPartitionId[subCoord.LocalSubIndex];
        AdvanceUpstreamWatershedTo(cell, partitionId, targetWorldTime);
    }

    /// <summary>Advances all disjoint partitions owned by <paramref name="targetCell"/> in canonical partition order.</summary>
    public void AdvanceUpstreamWatershedTo(MacroCellHydrologyState targetCell, WorldTimeSeconds targetWorldTime)
    {
        if (targetCell is null)
            throw new ArgumentNullException(nameof(targetCell));
        for (int p = 0; p < targetCell.PartitionCount; p++)
            AdvanceUpstreamWatershedTo(targetCell, p, targetWorldTime);
    }

    /// <summary>
    /// Core lockstep watershed-batch advancement for a single disjoint sub-basin partition
    /// (<paramref name="targetCell"/>, <paramref name="targetPartitionId"/>) to <paramref name="targetWorldTime"/>.
    /// </summary>
    public void AdvanceUpstreamWatershedTo(
        MacroCellHydrologyState targetCell,
        int targetPartitionId,
        WorldTimeSeconds targetWorldTime)
    {
        if (targetCell is null)
            throw new ArgumentNullException(nameof(targetCell));
        if ((uint)targetPartitionId >= (uint)targetCell.PartitionCount)
            throw new ArgumentOutOfRangeException(nameof(targetPartitionId));

        WorldSeconds subDt = SubDailyStepDuration;
        Fraction subDtSec = subDt.Seconds();
        WorldTimeSeconds alignedTarget;
        long targetSlot;

        if (targetWorldTime < SubDailyStartTime)
        {
            // Pre-sub-daily regime steps strictly on canonical midnight daily boundaries.
            long targetDaySnap = (targetWorldTime.Seconds() / WatershedHistoryConstants.SecondsPerDayFrac).FloorToLong();
            alignedTarget = WorldTimeSeconds.FromDays(Fraction.Of(targetDaySnap));
            if (alignedTarget < WaterYearStartTime)
                alignedTarget = WaterYearStartTime;
            targetSlot = (alignedTarget.Seconds() / subDtSec).FloorToLong();
        }
        else
        {
            targetSlot = (targetWorldTime.Seconds() / subDtSec).FloorToLong();
            alignedTarget = WorldTimeSeconds.Seconds(Fraction.Of(targetSlot) * subDtSec);
            if (alignedTarget < WaterYearStartTime)
            {
                alignedTarget = WaterYearStartTime;
                targetSlot = (alignedTarget.Seconds() / subDtSec).FloorToLong();
            }
        }

        // 1. Collect strictly disjoint upstream sub-basin partitions in canonical topological order (ridge -> outlet).
        List<(MacroCellHydrologyState Cell, int PartitionId)> upstreamPartitions =
            CollectUpstreamPartitionsTopological(targetCell, targetPartitionId);

        // 2. Backward-jump subgraph reset (preserving persisted player dams/trenches).
        var resetNodes = new HashSet<(MacroCellHydrologyState Cell, int PartitionId)>();
        for (int i = 0; i < upstreamPartitions.Count; i++)
        {
            var node = upstreamPartitions[i];
            bool ancestorReset = HasResetAncestor(node.Cell, node.PartitionId, resetNodes);
            if (node.Cell.IsPartitionInitialized(node.PartitionId)
                && (node.Cell.GetPartitionLastUpdatedTime(node.PartitionId) > alignedTarget || ancestorReset))
            {
                node.Cell.ResetPartitionVolatileToWaterYearAnchor(node.PartitionId, WaterYearStartTime, RingPool);
                OnPartitionReset?.Invoke(node.Cell, node.PartitionId);
                resetNodes.Add(node);
            }
        }

        // 3. Lazy initialization of newly discovered partitions to USGS Oct-1 Water Year anchor.
        for (int i = 0; i < upstreamPartitions.Count; i++)
        {
            var node = upstreamPartitions[i];
            if (!node.Cell.IsPartitionInitialized(node.PartitionId))
                node.Cell.ResetPartitionVolatileToWaterYearAnchor(node.PartitionId, WaterYearStartTime, RingPool);
        }

        // 4. Epoch-range deterministic lockstep replay guard when a lagging receiver's needed slots were evicted.
        EnsureUpstreamRingAvailability(upstreamPartitions, alignedTarget, subDtSec);

        // 5. Determine minimum clock across the upstream batch.
        WorldTimeSeconds minTime = alignedTarget;
        for (int i = 0; i < upstreamPartitions.Count; i++)
        {
            var node = upstreamPartitions[i];
            WorldTimeSeconds t = node.Cell.GetPartitionLastUpdatedTime(node.PartitionId);
            if (t < minTime)
                minTime = t;
        }

        if (minTime >= alignedTarget)
        {
            ReleaseCaughtUpRingsForBatch(upstreamPartitions);
            return;
        }

        // 6. Lazily rent async-frontier rings ONLY on exits whose downstream receiver lags outside this batch.
        var batchSet = new HashSet<(MacroCellHydrologyState Cell, int PartitionId)>(upstreamPartitions);
        for (int i = 0; i < upstreamPartitions.Count; i++)
        {
            var node = upstreamPartitions[i];
            node.Cell.EnsurePartitionAsyncRings(node.PartitionId, alignedTarget, batchSet, RingPool);
        }

        // 7. Lockstep watershed-batch integration: Regime 2 daily ticks (< SubDailyStartDay).
        long startDay = (minTime.Seconds() / WatershedHistoryConstants.SecondsPerDayFrac).FloorToLong();
        long targetDay = (alignedTarget.Seconds() / WatershedHistoryConstants.SecondsPerDayFrac).FloorToLong();
        long dailyEndDay = Math.Min(SubDailyStartDay, targetDay);

        for (long d = startDay; d < dailyEndDay; d++)
        {
            WorldTimeSeconds t0 = WorldTimeSeconds.FromDays(Fraction.Of(d));
            WorldTimeSeconds tEnd = t0 + WatershedHistoryConstants.SecondsPerDay;
            WatershedTickWeatherFrame dayFrame = _tickFrameBuilder(t0, WatershedHistoryConstants.SecondsPerDay, isDailyTick: true);
            for (int i = 0; i < upstreamPartitions.Count; i++)
            {
                var node = upstreamPartitions[i];
                if (node.Cell.GetPartitionLastUpdatedTime(node.PartitionId).Seconds() <= t0.Seconds() + TinyTimeTolSec)
                {
                    int prevRev = node.Cell.WaterStageRevision;
                    node.Cell.StepPartitionCanonicalTick(
                        node.PartitionId,
                        t0,
                        WatershedHistoryConstants.SecondsPerDay,
                        isDailyTick: true,
                        canonicalSlotIndex: d,
                        SubDailySlotsPerDay,
                        in dayFrame,
                        VegetationProvider);
                    if (node.Cell.WaterStageRevision != prevRev)
                        _waterStageRevision++;
                    OnPartitionMidnightTick?.Invoke(node.Cell, node.PartitionId, tEnd, dayFrame);
                }
            }
        }

        // 8. Lockstep watershed-batch integration: Regime 2/3 fixed sub-daily ticks (>= SubDailyStartDay).
        long subDailyAnchorSlot = SubDailyStartDay * SubDailySlotsPerDay;
        long minSubSlot = (minTime.Seconds() / subDtSec).FloorToLong();
        long startSubSlot = Math.Max(subDailyAnchorSlot, minSubSlot);
        int slotsPerDay = SubDailySlotsPerDay;

        for (long s = startSubSlot; s < targetSlot; s++)
        {
            WorldTimeSeconds t0 = WorldTimeSeconds.Seconds(Fraction.Of(s) * subDtSec);
            WorldTimeSeconds tEnd = t0 + subDt;
            WatershedTickWeatherFrame subFrame = _tickFrameBuilder(t0, subDt, isDailyTick: false);
            bool landsOnMidnight = (((s + 1) % slotsPerDay) + slotsPerDay) % slotsPerDay == 0;
            WatershedTickWeatherFrame midnightDayFrame = default;
            bool hasMidnightDayFrame = false;
            if (landsOnMidnight && OnPartitionMidnightTick is not null)
            {
                midnightDayFrame = _tickFrameBuilder(
                    tEnd - WatershedHistoryConstants.SecondsPerDay,
                    WatershedHistoryConstants.SecondsPerDay,
                    isDailyTick: true);
                hasMidnightDayFrame = true;
            }

            for (int i = 0; i < upstreamPartitions.Count; i++)
            {
                var node = upstreamPartitions[i];
                if (node.Cell.GetPartitionLastUpdatedTime(node.PartitionId).Seconds() <= t0.Seconds() + TinyTimeTolSec)
                {
                    int prevRev = node.Cell.WaterStageRevision;
                    node.Cell.StepPartitionCanonicalTick(
                        node.PartitionId,
                        t0,
                        subDt,
                        isDailyTick: false,
                        canonicalSlotIndex: s,
                        slotsPerDay,
                        in subFrame,
                        VegetationProvider);
                    if (node.Cell.WaterStageRevision != prevRev)
                        _waterStageRevision++;
                    if (hasMidnightDayFrame)
                        OnPartitionMidnightTick!.Invoke(node.Cell, node.PartitionId, tEnd, midnightDayFrame);
                }
            }
        }

        // 9. Automatically release async rings back to the pool for every exit whose receivers rejoined lockstep.
        ReleaseCaughtUpRingsForBatch(upstreamPartitions);
    }

    /// <summary>Computes exact domain-wide water volume conservation across all initialized partitions.</summary>
    public WatershedMassBalanceReport ComputeDomainMassBalance()
    {
        VolumeM3 initV = VolumeM3.Zero;
        VolumeM3 finalV = VolumeM3.Zero;
        VolumeM3 precip = VolumeM3.Zero;
        VolumeM3 canEvap = VolumeM3.Zero;
        VolumeM3 bareEvap = VolumeM3.Zero;
        VolumeM3 transp = VolumeM3.Zero;
        VolumeM3 pondEvap = VolumeM3.Zero;
        VolumeM3 sublim = VolumeM3.Zero;
        VolumeM3 seep = VolumeM3.Zero;
        VolumeM3 sumIn = VolumeM3.Zero;
        VolumeM3 sumOut = VolumeM3.Zero;

        for (int c = 0; c < _allCells.Count; c++)
        {
            MacroCellHydrologyState cell = _allCells[c];
            for (int p = 0; p < cell.PartitionCount; p++)
            {
                if (!cell.IsPartitionInitialized(p)) continue;
                WatershedMassLedger l = cell.GetPartitionLedger(p);
                initV += l.InitialStorage;
                finalV += cell.GetPartitionStoredWaterVolume(p);
                precip += l.TotalPrecip;
                canEvap += l.TotalCanopyEvapSublim;
                bareEvap += l.TotalBareSoilEvap;
                transp += l.TotalTranspiration;
                pondEvap += l.TotalPondEvap;
                sublim += l.TotalSnowSublim;
                seep += l.TotalBedSeepage;
                sumIn += l.TotalUpstreamInflow;
                sumOut += l.TotalExitOutflow;
            }
        }

        Fraction netOutFrac = sumOut.CubicMeters() - sumIn.CubicMeters();
        VolumeM3 domainOutflow = VolumeM3.CubicMeters(Fraction.Max(Fraction.Zero, netOutFrac));
        VolumeM3 totalEt = canEvap + bareEvap + transp + pondEvap;

        Fraction deltaStorage = finalV.CubicMeters() - initV.CubicMeters();
        Fraction netFlux = precip.CubicMeters()
            - totalEt.CubicMeters()
            - sublim.CubicMeters()
            - seep.CubicMeters()
            - netOutFrac;

        Fraction absResFrac = (deltaStorage - netFlux).Abs();
        Fraction denom = Fraction.Max(Fraction.One, precip.CubicMeters() + initV.CubicMeters());
        Fraction relErr = absResFrac / denom;

        return new WatershedMassBalanceReport(
            initialStorage: initV,
            finalStorage: finalV,
            totalPrecip: precip,
            totalCanopyEvapSublim: canEvap,
            totalBareSoilEvap: bareEvap,
            totalTranspiration: transp,
            totalPondEvap: pondEvap,
            totalSnowSublim: sublim,
            totalBedSeepage: seep,
            totalDomainOutflow: domainOutflow,
            absResidual: VolumeM3.CubicMeters(absResFrac),
            relativeError: relErr);
    }

    private void EnsureUpstreamRingAvailability(
        List<(MacroCellHydrologyState Cell, int PartitionId)> topoPartitions,
        WorldTimeSeconds targetTime,
        Fraction subDtSec)
    {
        long subDailyAnchorSlot = SubDailyStartDay * SubDailySlotsPerDay;
        bool changed;
        do
        {
            changed = false;
            for (int i = topoPartitions.Count - 1; i >= 0; i--)
            {
                var child = topoPartitions[i];
                WorldTimeSeconds childTime = child.Cell.GetPartitionLastUpdatedTime(child.PartitionId);
                if (childTime >= targetTime) continue;

                long childDailyStart = (childTime.Seconds() / WatershedHistoryConstants.SecondsPerDayFrac).FloorToLong();
                long childSubStart = Math.Max(subDailyAnchorSlot, (childTime.Seconds() / subDtSec).FloorToLong());

                IReadOnlyList<SubBasinPartitionLink> incoming = child.Cell.GetPartitionIncomingLinks(child.PartitionId);
                for (int u = 0; u < incoming.Count; u++)
                {
                    SubBasinPartitionLink link = incoming[u];
                    WorldTimeSeconds parentTime = link.SourceCell.GetPartitionLastUpdatedTime(link.SourcePartitionId);
                    if (parentTime <= childTime) continue;

                    MacroCellHydrologyState.PartitionExitSlot? exitSlot =
                        link.SourceCell.FindExitSlot(link.SourcePartitionId, link.SourceExitSubLocalIdx);
                    OutflowHydrographRing? ring = exitSlot?.AsyncRing;

                    bool missing = ring is null;
                    if (!missing)
                    {
                        long parentDailyEnd = Math.Min(
                            SubDailyStartDay,
                            (parentTime.Seconds() / WatershedHistoryConstants.SecondsPerDayFrac).FloorToLong());
                        if (childDailyStart < parentDailyEnd && !ring!.HasDailyCoverage(childDailyStart, parentDailyEnd))
                            missing = true;

                        long parentSubEnd = (parentTime.Seconds() / subDtSec).FloorToLong();
                        if (!missing && childSubStart < parentSubEnd && !ring!.HasSubDailyCoverage(childSubStart, parentSubEnd))
                            missing = true;
                    }

                    if (missing)
                    {
                        link.SourceCell.ResetPartitionVolatileToWaterYearAnchor(link.SourcePartitionId, WaterYearStartTime, RingPool);
                        RingEvictionReplayCount++;
                        changed = true;
                    }
                }
            }
        } while (changed);
    }

    private void ReleaseCaughtUpRingsForBatch(List<(MacroCellHydrologyState Cell, int PartitionId)> batch)
    {
        for (int i = 0; i < batch.Count; i++)
        {
            var node = batch[i];
            node.Cell.ReleaseCaughtUpRings(node.PartitionId, RingPool);
        }
    }

    private static bool HasResetAncestor(
        MacroCellHydrologyState cell,
        int partitionId,
        HashSet<(MacroCellHydrologyState Cell, int PartitionId)> resetNodes)
    {
        if (resetNodes.Count == 0)
            return false;

        IReadOnlyList<SubBasinPartitionLink> incoming = cell.GetPartitionIncomingLinks(partitionId);
        for (int i = 0; i < incoming.Count; i++)
        {
            if (resetNodes.Contains((incoming[i].SourceCell, incoming[i].SourcePartitionId)))
                return true;
        }
        return false;
    }

    private static List<(MacroCellHydrologyState Cell, int PartitionId)> CollectUpstreamPartitionsTopological(
        MacroCellHydrologyState targetCell,
        int targetPartitionId)
    {
        var visited = new HashSet<(MacroCellHydrologyState Cell, int PartitionId)>();
        var result = new List<(MacroCellHydrologyState Cell, int PartitionId)>();

        void Dfs(MacroCellHydrologyState cell, int partitionId)
        {
            var key = (cell, partitionId);
            if (!visited.Add(key))
                return;

            // Incoming links are already sorted in canonical (SourceCellZ, SourceCellX, SourcePartitionId) order.
            IReadOnlyList<SubBasinPartitionLink> incoming = cell.GetPartitionIncomingLinks(partitionId);
            for (int i = 0; i < incoming.Count; i++)
                Dfs(incoming[i].SourceCell, incoming[i].SourcePartitionId);

            result.Add(key);
        }

        Dfs(targetCell, targetPartitionId);
        return result;
    }
}
