using System;

namespace MikeSurvival.Model;

/// <summary>
/// Dynamic closed-basin / alpine tarn / player-dammed pond hypsometric stage-storage-spill state V(h)
/// with monotone analytical-derivative Newton mass-balance solve and continuous Ashton (1986, 1989) /
/// Bilello (1980) ice thermodynamics.
/// Persisted player modifications (<see cref="PlayerSillDeltaMeters"/>, <see cref="DamGapAreaM2"/>)
/// survive backward time-jump resets cleanly while volatile stage/volume/ice state resets.
/// </summary>
public sealed class BasinStageStorageState
{
    private static readonly Fraction GravityMps2 = Fraction.Of(9.80665);
    private static readonly Fraction SqrtGravity = GravityMps2.Sqrt();
    private static readonly Fraction SqrtTwoGravity = (Fraction.Of(2.0) * GravityMps2).Sqrt();
    private static readonly Fraction BroadCrestedWeirCw = Fraction.Of(0.54); // Chow (1959)
    private static readonly Fraction LakebedSeepageMps = Fraction.Of(6.0 * 0.001 / 86400.0); // Rosenberry et al. (2015): 6 mm/d
    private static readonly Fraction ShallowSeepageTaperDepthM = Fraction.Of(0.15); // [D]
    private static readonly Fraction ScaleHeightM = Fraction.Of(8434.5);
    private static readonly Fraction SeaLevelPressureKpa = Fraction.Of(101.325);
    private static readonly Fraction PsychrometricCoeffPerC = Fraction.Of(0.000665);

    private static readonly Fraction IceDensityKgPerM3 = Fraction.Of(917.0);
    private static readonly Fraction IceLatentHeatJPerKg = Fraction.Of(334000.0);
    private static readonly Fraction IceVolumetricLatentJPerM3 = IceDensityKgPerM3 * IceLatentHeatJPerKg;
    private static readonly Fraction IceConductivityWPerMK = Fraction.Of(2.21);
    private static readonly Fraction SnowOnIceConductivityWPerMK = Fraction.Of(0.22);
    private static readonly Fraction SnowDepthPerSweRatio = Fraction.Of(3.2);
    private static readonly Fraction MaxIceThicknessM = Fraction.Of(0.85);
    private static readonly Fraction IceSealThresholdM = Fraction.Of(0.005); // [D]
    private static readonly Fraction MinWaterDepthForIceM = Fraction.Of(0.002);
    private static readonly Fraction BilelloMeltMetersPerDayPerC = Fraction.Of(0.010);
    private static readonly Fraction DdfSnowOnIceMmPerDayC = Fraction.Of(4.5);
    private static readonly Fraction ASnowOnIceMeltMmPerDayCWPerM2 = Fraction.Of(0.008);
    private static readonly Fraction SublimBaseMmPerDayKpa = Fraction.Of(0.95);
    private static readonly Fraction SublimWindCoeffPerMps = Fraction.Of(0.45);
    private static readonly Fraction SublimMaxMmPerDay = Fraction.Of(2.2);
    private static readonly Fraction TinyRainRateMps = Fraction.Of(1e-9);

    private static readonly Fraction HalfFrac = Fraction.Of(0.5);
    private static readonly Fraction TwoFrac = Fraction.Of(2.0);
    private static readonly Fraction OnePointFiveFrac = Fraction.Of(1.5);
    private static readonly Fraction EpsSmall = Fraction.Of(1e-12);
    private static readonly Fraction EpsNewton = Fraction.Of(1e-11);
    private static readonly Fraction EpsSlope = Fraction.Of(1e-9);
    private static readonly Fraction EpsSqrtGuard = Fraction.Of(1e-6);

    private readonly Fraction _bedElevM;
    private readonly Fraction _baseSillElevM;
    private readonly Fraction _baseAreaM2;
    private readonly Fraction _slopeAreaPerMeter;
    private readonly Fraction _weirK;

    public int PartitionId { get; }
    public Meter BedElevMeters { get; }
    public Meter BaseSillElevMeters { get; }
    public Meter SillWidthMeters { get; }
    public AreaM2 BaseAreaM2 { get; }
    public AreaM2 RimAreaM2 { get; }
    public Meter ElevationAslMeters { get; }
    public int SpillTargetReachId { get; }
    public int ExitSubCellLocalIdx { get; }
    public VolumeM3 InitialVolume { get; set; }

    // Persisted player modifications (preserved across backward time-jump volatile resets).
    public Meter PlayerSillDeltaMeters { get; set; }
    public AreaM2 DamGapAreaM2 { get; set; }
    public Fraction DamGapDischargeCoeff { get; set; } = Fraction.Of(0.60);

    // Mutable volatile hydrological state.
    public VolumeM3 Volume { get; private set; }
    public VolumeM3 SnowOnIceVolume { get; private set; }
    public Meter SnowOnIceSweMeters { get; private set; }
    public Meter StageMeters { get; private set; }
    public Meter IceThicknessMeters { get; private set; }
    public DischargeM3PerSec LastSpillQ { get; private set; }

    /// <summary>Total water equivalent stored in this basin (liquid water + snowpack resting on lake ice).</summary>
    public VolumeM3 TotalStoredVolume => Volume + SnowOnIceVolume;

    public Meter RimDepthMeters => Meter.Max(Meter.Create(0.05), BaseSillElevMeters - BedElevMeters);

    public Meter EffectiveSillElevMeters => Meter.Max(BedElevMeters, BaseSillElevMeters + PlayerSillDeltaMeters);

    public BasinStageStorageState(
        int partitionId,
        Meter bedElevMeters,
        Meter baseSillElevMeters,
        Meter sillWidthMeters,
        AreaM2 baseAreaM2,
        AreaM2 rimAreaM2,
        Meter? elevationAslMeters = null,
        int spillTargetReachId = -1,
        int exitSubCellLocalIdx = -1,
        VolumeM3? initialVolume = null)
    {
        if (partitionId < 0)
            throw new ArgumentOutOfRangeException(nameof(partitionId), "PartitionId must be non-negative.");

        PartitionId = partitionId;
        BedElevMeters = bedElevMeters;
        BaseSillElevMeters = baseSillElevMeters;
        SillWidthMeters = Meter.Max(Meter.Create(0.5), sillWidthMeters);
        BaseAreaM2 = AreaM2.Max(AreaM2.SquareMeters(1.0), baseAreaM2);
        RimAreaM2 = AreaM2.Max(BaseAreaM2, rimAreaM2);
        ElevationAslMeters = elevationAslMeters ?? baseSillElevMeters;
        SpillTargetReachId = spillTargetReachId;
        ExitSubCellLocalIdx = exitSubCellLocalIdx;
        InitialVolume = initialVolume ?? VolumeM3.Zero;

        _bedElevM = BedElevMeters.Meters();
        _baseSillElevM = BaseSillElevMeters.Meters();
        _baseAreaM2 = BaseAreaM2.SquareMeters();
        Fraction rimDepthM = RimDepthMeters.Meters();
        _slopeAreaPerMeter = (RimAreaM2.SquareMeters() - _baseAreaM2) / rimDepthM;
        _weirK = BroadCrestedWeirCw * SillWidthMeters.Meters() * SqrtGravity;

        PlayerSillDeltaMeters = Meter.Zero;
        DamGapAreaM2 = AreaM2.Zero;
        ResetVolatile();
    }

    /// <summary>
    /// Resets volatile stage, volume, ice, and spill state to the water-year anchor while
    /// preserving persisted player dam/trench edits (<see cref="PlayerSillDeltaMeters"/>, <see cref="DamGapAreaM2"/>).
    /// </summary>
    public void ResetVolatile()
    {
        Volume = InitialVolume;
        SnowOnIceVolume = VolumeM3.Zero;
        SnowOnIceSweMeters = Meter.Zero;
        StageMeters = StageAtVolume(Volume);
        IceThicknessMeters = Meter.Zero;
        LastSpillQ = DischargeM3PerSec.Zero;
    }

    /// <summary>Wetted surface area A(h) at stage elevation <paramref name="stageMeters"/>.</summary>
    public AreaM2 AreaAtStage(Meter stageMeters)
    {
        Fraction d = stageMeters.Meters() - _bedElevM;
        if (d <= Fraction.Zero)
            return AreaM2.Zero;
        return AreaM2.SquareMeters(_baseAreaM2 + _slopeAreaPerMeter * d);
    }

    /// <summary>Stored water volume V(h) at stage elevation <paramref name="stageMeters"/>.</summary>
    public VolumeM3 VolumeAtStage(Meter stageMeters)
    {
        Fraction d = stageMeters.Meters() - _bedElevM;
        if (d <= Fraction.Zero)
            return VolumeM3.Zero;
        return VolumeM3.CubicMeters(_baseAreaM2 * d + HalfFrac * _slopeAreaPerMeter * d * d);
    }

    /// <summary>Inverse stage h(V) for stored water volume <paramref name="volume"/>.</summary>
    public Meter StageAtVolume(VolumeM3 volume)
        => Meter.Meters(StageAtVolumeMetersFrac(volume.CubicMeters()));

    /// <summary>
    /// Penman (1948) / Shuttleworth (1993) open-water evaporation rate (m/s),
    /// sealed to zero below 0 C or under ice thicker than 5 mm.
    /// </summary>
    public static SpeedMps ComputePenmanOpenWaterEvapMps(
        in WatershedWeatherForcing forcing,
        Meter elevAslMeters,
        Meter iceThicknessMeters)
    {
        Fraction tc = forcing.AirTempC.Celsius();
        if (tc <= Fraction.Zero || iceThicknessMeters.Meters() > IceSealThresholdM)
            return SpeedMps.Zero;

        Fraction denomT = tc + Fraction.Of(237.3);
        Fraction es = Fraction.Of(0.6108) * (Fraction.Of(17.27) * tc / denomT).Exp();
        Fraction delta = Fraction.Of(4098.0) * es / (denomT * denomT);
        Fraction vpd = es * Fraction.Max(Fraction.Zero, Fraction.One - forcing.RelativeHumidityFrac);

        Fraction pKpa = SeaLevelPressureKpa * (-(elevAslMeters.Meters() / ScaleHeightM)).Exp();
        Fraction gamma = PsychrometricCoeffPerC * pKpa;

        Fraction rnMjPerM2Day = Fraction.Max(
            Fraction.Zero,
            Fraction.Of(0.68 * 0.0864) * forcing.SolarIrradianceWPerM2.WPerM2());
        Fraction windTerm = Fraction.Of(6.43) * (Fraction.One + Fraction.Of(0.536) * forcing.WindSpeedMps.Mps());
        Fraction e0MmPerDay = (delta * rnMjPerM2Day + gamma * windTerm * vpd)
                            / (Fraction.Of(2.45) * (delta + gamma));

        Fraction mps = Fraction.Max(Fraction.Zero, e0MmPerDay) * (Fraction.Of(0.001) / WatershedHistoryConstants.SecondsPerDayFrac);
        return SpeedMps.Mps(mps);
    }

    /// <summary>
    /// Continuous Ashton (1986, 1989) thin-ice thermal resistance growth and Bilello (1980) +
    /// shortwave radiative spring decay.
    /// </summary>
    public static void StepLakeIceThickness(
        in WatershedWeatherForcing forcing,
        WorldSeconds dt,
        Meter waterDepthMeters,
        Meter snowOnIceSweMeters,
        ref Meter iceThicknessMeters)
    {
        Fraction depthM = waterDepthMeters.Meters();
        if (depthM <= MinWaterDepthForIceM)
        {
            iceThicknessMeters = Meter.Zero;
            return;
        }

        Fraction tc = forcing.AirTempC.Celsius();
        Fraction dtSec = dt.Seconds();
        Fraction iceM = iceThicknessMeters.Meters();

        if (tc < Fraction.Zero)
        {
            Fraction hIa = (Fraction.Of(10.0) + Fraction.Of(2.2) * forcing.WindSpeedMps.Mps())
                .LimitTo(Fraction.Of(10.0), Fraction.Of(30.0));
            Fraction snowDepthM = Fraction.Max(Fraction.Zero, snowOnIceSweMeters.Meters()) * SnowDepthPerSweRatio;
            Fraction rTotal = (Fraction.One / hIa)
                            + (snowDepthM / SnowOnIceConductivityWPerMK)
                            + (iceM / IceConductivityWPerMK);
            Fraction dIceDt = (-tc) / (IceVolumetricLatentJPerM3 * rTotal);
            Fraction maxIce = Fraction.Min(MaxIceThicknessM, depthM);
            iceM = Fraction.Min(maxIce, iceM + dIceDt * dtSec);
            iceThicknessMeters = Meter.Meters(iceM);
        }
        else if (iceM > Fraction.Zero)
        {
            Fraction albedo = snowOnIceSweMeters.Meters() > IceSealThresholdM
                ? Fraction.Of(0.78)
                : Fraction.Of(0.30);
            Fraction swMeltMps = (Fraction.One - albedo) * forcing.SolarIrradianceWPerM2.WPerM2()
                               / IceVolumetricLatentJPerM3;
            Fraction bilelloMps = BilelloMeltMetersPerDayPerC * tc / WatershedHistoryConstants.SecondsPerDayFrac;
            iceM = Fraction.Max(Fraction.Zero, iceM - (bilelloMps + swMeltMps) * dtSec);
            iceThicknessMeters = Meter.Meters(iceM);
        }
    }

    /// <summary>
    /// Advances basin volume, snow-on-ice SWE, stage, ice thickness, and spill outflow across <paramref name="dt"/>
    /// using analytical-derivative bracketed Newton on the strictly monotone implicit mass balance
    /// F(h) = V(h) + (E_0 + S_bed(h))*A(h)*dt + (Q_weir(h) + Q_gap(h))*dt - V_rhs = 0.
    /// Closes liquid + snow-on-ice water volume conservation to machine precision (~1e-15).
    /// </summary>
    public void StepMassBalance(
        in WatershedWeatherForcing forcing,
        WorldSeconds dt,
        DischargeM3PerSec qIn,
        DischargeM3PerSec qGw,
        out VolumeM3 directPrecipVol,
        out VolumeM3 evapVol,
        out VolumeM3 seepageVol,
        out VolumeM3 spillVol)
    {
        StepMassBalance(
            in forcing, dt, qIn, qGw,
            out directPrecipVol, out evapVol, out VolumeM3 snowSublimVol, out seepageVol, out spillVol);
        evapVol += snowSublimVol;
    }

    /// <summary>
    /// Advances basin volume, snow-on-ice SWE, stage, ice thickness, and spill outflow across <paramref name="dt"/>,
    /// separating snow-on-ice aerodynamic sublimation (<paramref name="snowSublimVol"/>) from open-water evaporation.
    /// </summary>
    public void StepMassBalance(
        in WatershedWeatherForcing forcing,
        WorldSeconds dt,
        DischargeM3PerSec qIn,
        DischargeM3PerSec qGw,
        out VolumeM3 directPrecipVol,
        out VolumeM3 evapVol,
        out VolumeM3 snowSublimVol,
        out VolumeM3 seepageVol,
        out VolumeM3 spillVol)
    {
        Fraction dtSec = dt.Seconds();
        Fraction vol0M3 = Volume.CubicMeters();
        Fraction h0M = StageAtVolumeMetersFrac(vol0M3);
        Fraction a0M2 = h0M > _bedElevM ? AreaAtStageM2Frac(h0M) : _baseAreaM2;
        Fraction meanDepth0M = vol0M3 > Fraction.Zero
            ? vol0M3 / Fraction.Max(Fraction.One, a0M2)
            : Fraction.Zero;

        // 1. Update snowpack resting on lake ice (insulates Ashton ice growth & governs 0.78 vs 0.30 albedo).
        Fraction snowVolM3 = SnowOnIceVolume.CubicMeters();
        Fraction rainVolM3 = forcing.RainRateMps.Mps() * a0M2 * dtSec;
        Fraction snowFallVolM3 = forcing.SnowSweRateMps.Mps() * a0M2 * dtSec;
        directPrecipVol = VolumeM3.CubicMeters(rainVolM3 + snowFallVolM3);

        Fraction liquidPrecipInM3 = rainVolM3;
        Fraction snowSublimM3 = Fraction.Zero;
        Fraction mmPerDayToMeters = (Fraction.Of(0.001) / WatershedHistoryConstants.SecondsPerDayFrac) * dtSec;
        bool hasIceCover = IceThicknessMeters.Meters() > IceSealThresholdM;

        if (hasIceCover)
        {
            snowVolM3 = snowVolM3 + snowFallVolM3;
            Fraction tc = forcing.AirTempC.Celsius();
            if (snowVolM3 > Fraction.Zero)
            {
                if (tc > Fraction.Zero)
                {
                    Fraction meltM = (DdfSnowOnIceMmPerDayC
                        + ASnowOnIceMeltMmPerDayCWPerM2 * forcing.SolarIrradianceWPerM2.WPerM2())
                        * tc * mmPerDayToMeters;
                    Fraction meltVolM3 = Fraction.Min(snowVolM3, Fraction.Max(Fraction.Zero, meltM) * a0M2);
                    snowVolM3 = snowVolM3 - meltVolM3;
                    liquidPrecipInM3 = liquidPrecipInM3 + meltVolM3;
                }
                else if (forcing.RainRateMps.Mps() <= TinyRainRateMps)
                {
                    Fraction esW = WatershedHydrologyPhysics.ComputeSaturationVaporPressureWaterKpa(forcing.AirTempC).Kpa();
                    Fraction esI = WatershedHydrologyPhysics.ComputeSaturationVaporPressureIceKpa(forcing.AirTempC).Kpa();
                    Fraction vpdIce = esI - forcing.RelativeHumidityFrac * esW;
                    if (vpdIce > Fraction.Zero)
                    {
                        Fraction subMmD = SublimBaseMmPerDayKpa
                            * (Fraction.One + SublimWindCoeffPerMps * forcing.WindSpeedMps.Mps())
                            * vpdIce;
                        if (subMmD > SublimMaxMmPerDay)
                            subMmD = SublimMaxMmPerDay;
                        Fraction subVolM3 = Fraction.Min(snowVolM3, subMmD * mmPerDayToMeters * a0M2);
                        snowVolM3 = snowVolM3 - subVolM3;
                        snowSublimM3 = subVolM3;
                    }
                }
            }
        }
        else
        {
            // Open water melts snowfall and any residual slush immediately into the liquid pond volume.
            liquidPrecipInM3 = liquidPrecipInM3 + snowFallVolM3 + snowVolM3;
            snowVolM3 = Fraction.Zero;
        }

        Meter snowSweForIce = a0M2 > Fraction.Zero ? Meter.Meters(snowVolM3 / a0M2) : Meter.Zero;

        Meter ice = IceThicknessMeters;
        StepLakeIceThickness(in forcing, dt, Meter.Meters(meanDepth0M), snowSweForIce, ref ice);
        IceThicknessMeters = ice;

        // If ice melted away during this step, release any remaining snow-on-ice cleanly into liquid volume.
        if (ice.Meters() <= IceSealThresholdM && snowVolM3 > Fraction.Zero)
        {
            liquidPrecipInM3 = liquidPrecipInM3 + snowVolM3;
            snowVolM3 = Fraction.Zero;
        }

        SnowOnIceVolume = VolumeM3.CubicMeters(snowVolM3);
        SnowOnIceSweMeters = a0M2 > Fraction.Zero ? Meter.Meters(snowVolM3 / a0M2) : Meter.Zero;
        snowSublimVol = VolumeM3.CubicMeters(snowSublimM3);

        Fraction e0Mps = ComputePenmanOpenWaterEvapMps(in forcing, ElevationAslMeters, ice).Mps();

        Fraction vRhsM3 = vol0M3 + (qIn.CubicMetersPerSec() + qGw.CubicMetersPerSec()) * dtSec + liquidPrecipInM3;
        if (vRhsM3 <= Fraction.Zero)
        {
            Volume = VolumeM3.Zero;
            StageMeters = BedElevMeters;
            LastSpillQ = DischargeM3PerSec.Zero;
            evapVol = VolumeM3.Zero;
            seepageVol = VolumeM3.Zero;
            spillVol = VolumeM3.Zero;
            return;
        }

        Fraction effSillM = EffectiveSillElevMeters.Meters();
        Fraction playerDeltaM = PlayerSillDeltaMeters.Meters();
        Fraction gapAreaM2 = DamGapAreaM2.SquareMeters();
        Fraction gapK = (playerDeltaM > Fraction.Zero && gapAreaM2 > Fraction.Zero)
            ? DamGapDischargeCoeff * gapAreaM2 * SqrtTwoGravity
            : Fraction.Zero;

        Fraction lo = _bedElevM;
        Fraction hi = StageAtVolumeMetersFrac(vRhsM3);
        Fraction minHi = effSillM + Fraction.Of(0.01);
        if (hi < minHi)
            hi = minHi;

        EvalResidualAndDerivative(hi, dtSec, e0Mps, effSillM, gapK, vRhsM3,
            out Fraction fHi, out _, out _, out _, out _);
        while (fHi < Fraction.Zero)
        {
            hi = hi + Fraction.Max(Fraction.One, hi - _bedElevM);
            EvalResidualAndDerivative(hi, dtSec, e0Mps, effSillM, gapK, vRhsM3,
                out fHi, out _, out _, out _, out _);
        }

        Fraction h = h0M.LimitTo(lo, hi);
        Fraction tolF = EpsNewton * (Fraction.One + vRhsM3);

        for (int it = 0; it < 12; it++)
        {
            EvalResidualAndDerivative(h, dtSec, e0Mps, effSillM, gapK, vRhsM3,
                out Fraction f, out Fraction df, out _, out _, out _);

            if (f.Abs() <= tolF || (hi - lo) <= EpsSmall)
                break;

            if (f > Fraction.Zero)
                hi = h;
            else
                lo = h;

            Fraction hNext = df > EpsSmall ? (h - f / df) : (HalfFrac * (lo + hi));
            if (hNext <= lo || hNext >= hi)
                hNext = HalfFrac * (lo + hi);
            h = hNext;
        }

        EvalResidualAndDerivative(h, dtSec, e0Mps, effSillM, gapK, vRhsM3,
            out _, out _, out Fraction evapM3, out Fraction seepM3, out Fraction spillM3);

        Fraction totalOutM3 = evapM3 + seepM3 + spillM3;
        if (totalOutM3 > vRhsM3)
        {
            Fraction scale = vRhsM3 / totalOutM3;
            evapM3 = evapM3 * scale;
            seepM3 = seepM3 * scale;
            spillM3 = spillM3 * scale;
            Volume = VolumeM3.Zero;
            StageMeters = BedElevMeters;
        }
        else
        {
            Fraction newVolM3 = Fraction.Max(Fraction.Zero, vRhsM3 - totalOutM3);
            Volume = VolumeM3.CubicMeters(newVolM3);
            StageMeters = Meter.Meters(StageAtVolumeMetersFrac(newVolM3));
        }

        evapVol = VolumeM3.CubicMeters(evapM3);
        seepageVol = VolumeM3.CubicMeters(seepM3);
        spillVol = VolumeM3.CubicMeters(spillM3);
        LastSpillQ = spillVol / dt;
    }

    private Fraction AreaAtStageM2Frac(Fraction hM)
    {
        Fraction d = hM - _bedElevM;
        return d <= Fraction.Zero ? Fraction.Zero : _baseAreaM2 + _slopeAreaPerMeter * d;
    }

    private Fraction StageAtVolumeMetersFrac(Fraction volM3)
    {
        if (volM3 <= Fraction.Zero)
            return _bedElevM;
        if (_slopeAreaPerMeter <= EpsSlope)
            return _bedElevM + volM3 / _baseAreaM2;

        Fraction disc = _baseAreaM2 * _baseAreaM2 + TwoFrac * _slopeAreaPerMeter * volM3;
        return _bedElevM + (-_baseAreaM2 + Fraction.Max(Fraction.Zero, disc).Sqrt()) / _slopeAreaPerMeter;
    }

    private void EvalResidualAndDerivative(
        Fraction hM,
        Fraction dtSec,
        Fraction e0Mps,
        Fraction effSillM,
        Fraction gapK,
        Fraction vRhsM3,
        out Fraction f,
        out Fraction df,
        out Fraction evapM3,
        out Fraction seepM3,
        out Fraction spillM3)
    {
        Fraction d = hM > _bedElevM ? hM - _bedElevM : Fraction.Zero;
        Fraction a = d > Fraction.Zero ? _baseAreaM2 + _slopeAreaPerMeter * d : Fraction.Zero;
        Fraction v = _baseAreaM2 * d + HalfFrac * _slopeAreaPerMeter * d * d;

        Fraction dMean = a > Fraction.Zero ? v / a : Fraction.Zero;
        Fraction seepRate = dMean >= ShallowSeepageTaperDepthM
            ? LakebedSeepageMps
            : LakebedSeepageMps * (dMean / ShallowSeepageTaperDepthM);

        evapM3 = e0Mps * a * dtSec;
        seepM3 = seepRate * a * dtSec;

        Fraction qSpill = Fraction.Zero;
        Fraction dqSpillDh = Fraction.Zero;

        Fraction headOver = hM - effSillM;
        if (headOver > Fraction.Zero)
        {
            Fraction sq = headOver.Sqrt();
            qSpill = qSpill + _weirK * headOver * sq;
            dqSpillDh = dqSpillDh + OnePointFiveFrac * _weirK * sq;
        }

        if (gapK > Fraction.Zero && hM > _baseSillElevM)
        {
            Fraction gh = hM - _baseSillElevM;
            Fraction sqg = gh.Sqrt();
            qSpill = qSpill + gapK * sqg;
            dqSpillDh = dqSpillDh + HalfFrac * gapK / Fraction.Max(EpsSqrtGuard, sqg);
        }

        spillM3 = qSpill * dtSec;
        f = v + evapM3 + seepM3 + spillM3 - vRhsM3;
        df = a + ((e0Mps + seepRate) * _slopeAreaPerMeter + dqSpillDh) * dtSec;
    }
}
