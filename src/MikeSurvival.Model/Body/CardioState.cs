namespace MikeSurvival.Model;

/// <summary>
/// Aerobic &amp; cardiovascular readouts: heart rate (with onset/recovery kinetics,
/// thermal drift, and dehydration/blood-volume drift), biphasic breathing rate
/// across the ventilatory threshold, and tunnel vision near the intensity ceiling.
/// </summary>
internal sealed class CardioState
{
    /// <summary>[D] Resting awake heart rate: 60 bpm.</summary>
    public static readonly RateBpm RestingHrBpm = RateBpm.Bpm(60.0);
    /// <summary>[V] Sleeping resting heart rate (~8 bpm nocturnal vagal drop): 52 bpm.</summary>
    public static readonly RateBpm SleepHrBpm = RateBpm.Bpm(52.0);
    /// <summary>[V] Max heart rate (~30 yr adult; Tanaka 2001: 208 - 0.7*26): 190 bpm.</summary>
    public static readonly RateBpm MaxHrBpm = RateBpm.Bpm(190.0);
    /// <summary>[V] Resting awake breathing rate (breaths/min): 14 (normal 12-16).</summary>
    public static readonly BreathingRatePerMin RestBreathsPerMin = BreathingRatePerMin.BreathsPerMin(14.0);
    /// <summary>[V] Sleeping breathing rate (breaths/min): 12.</summary>
    public static readonly BreathingRatePerMin SleepBreathsPerMin = BreathingRatePerMin.BreathsPerMin(12.0);
    /// <summary>[V] Peak exercise breathing rate (breaths/min): 56.</summary>
    public static readonly BreathingRatePerMin MaxBreathsPerMin = BreathingRatePerMin.BreathsPerMin(56.0);
    /// <summary>[V] Ventilatory threshold as a fraction of effective VO2max: 0.65.</summary>
    public static readonly Fraction VentilatoryThresholdFrac = Fraction.Of(0.65);

    /// <summary>[V] Bi-exponential heart rate and breathing recovery kinetics
    /// for a baseline healthy adult (Imai et al. 1994 PMID 7930286, Cole et al.
    /// 1999, Pierpont &amp; Voth 2004, Peçanha et al. 2014 PMID 24494748, Short
    /// &amp; Sedlock 1997, Whipp &amp; Ward 1990, Nicolò et al. 2017/2020): fast HR
    /// rise (30 s) and vagal/early-sympathetic recovery (85 s) over a slow
    /// sympathetic / post-exercise oxygen debt (EPOC) elevation (up to +52 bpm,
    /// rise 45 s, fall 420 s) coupled to anaerobic reserve debt; breathing
    /// follows Phase II ventilatory kinetics (50 s rise, 65 s fall) over an
    /// EPOC + anaerobic reserve (W') oxygen-debt tail.</summary>
    public static readonly WorldSeconds HrRiseTauSec = WorldSeconds.Seconds(30.0);
    public static readonly WorldSeconds HrFallTauSec = WorldSeconds.Seconds(85.0);
    public static readonly WorldSeconds PostExerciseHrRiseTauSec = WorldSeconds.Seconds(45.0);
    public static readonly WorldSeconds PostExerciseHrFallTauSec = WorldSeconds.Seconds(420.0);
    public static readonly RateBpm MaxPostExerciseHrTailBpm = RateBpm.Bpm(52.0);
    public static readonly WorldSeconds BreathRiseTauSec = WorldSeconds.Seconds(50.0);
    public static readonly WorldSeconds BreathFallTauSec = WorldSeconds.Seconds(65.0);
    /// <summary>[D] Tunnel vision smoothing time constant (seconds): 25 s.</summary>
    public static readonly WorldSeconds VisionTauSec = WorldSeconds.Seconds(25.0);
    /// <summary>[V] Barometric pressure threshold (~1,500 m ASL) below which acute
    /// high-altitude low-oxygen (hypoxic) ventilatory drive elevates breathing rate (kPa): 84.5.</summary>
    public static readonly PressureKpa HypoxicVentDriveThresholdKpa = PressureKpa.Kpa(84.5);

    private static readonly WorldSeconds MaxSubstepSec = WorldSeconds.Seconds(5.0);
    private static readonly Fraction RateConvergenceEps = Fraction.Of(1e-4);
    private static readonly Fraction VisionConvergenceEps = Fraction.Of(1e-6);

    // --- persisted state
    public RateBpm HeartRateBpm { get; internal set; } = RestingHrBpm;
    /// <summary>Slow sympathetic / catecholamine / post-exercise oxygen debt (EPOC)
    /// heart-rate elevation (bpm) that builds during sustained exertion and withdraws
    /// slowly post-exercise.</summary>
    public RateBpm PostExerciseHrTailBpm { get; internal set; } = RateBpm.Zero;
    public BreathingRatePerMin BreathingRateBreathsPerMin { get; internal set; } = RestBreathsPerMin;
    /// <summary>Tunnel vision severity in [0, 1] (0 clear, 1 graying out).</summary>
    public Fraction TunnelVisionFrac { get; internal set; } = Fraction.Zero;

    /// <summary>Integrates heart rate, breathing rate, and tunnel vision using
    /// &lt;= 5 s internal substeps with steady-state convergence early-exit so
    /// coupled bi-exponential recovery stays step-size invariant across 0.25 s,
    /// 60 s, 1 h, and 8 h ticks.</summary>
    public void Step(
        PowerW totalMetabolicWatts,
        PowerW basalAwakeWatts,
        PowerW freshVo2maxWatts,
        bool sleeping,
        TempC coreTempC,
        PctPoints dehydrationPct,
        ConcentrationMmolL plasmaSodiumMmolL,
        ReserveTankPct legsTankPct,
        ReserveTankPct legsTankCeilingPct,
        WorldHours walkedSinceSleepHours,
        WorldHours elapsedWorldHours,
        TempC? skinTempC = null,
        Meter? elevationAslMeters = null,
        PressureKpa? stationPressureKpa = null)
    {
        WorldSeconds totalSec = elapsedWorldHours.ToWorldSeconds();
        if (totalSec <= WorldSeconds.Zero) return;

        TempC skinC = skinTempC ?? ThermalState.NeutralSkinTempC;
        Meter elevAsl = elevationAslMeters ?? Meter.Zero;
        PressureKpa stationP = stationPressureKpa
            ?? (elevAsl == Meter.Zero
                ? EnvironmentState.StandardSeaLevelPressureKpa
                : EnvironmentState.StandardBarometricPressureAtAsl(elevAsl));
        Fraction hypoxiaScale = BodyState.HypoxiaAerobicMultiplierFor(elevAsl);
        PowerW altitudeVo2maxWatts = freshVo2maxWatts * hypoxiaScale;

        // Base aerobic intensity against altitude-adjusted fresh (lean-scaled) VO2max so heat and
        // dehydration drift enter once via thermalDrift + dehyDrift without double-counting.
        PowerW spanW = PowerW.Max(PowerW.W(Fraction.Of(200.0)), altitudeVo2maxWatts - basalAwakeWatts);
        Fraction intensity = ((totalMetabolicWatts - basalAwakeWatts) / spanW)
            .LimitTo(Fraction.Zero, Fraction.Of(1.15));

        Fraction legsPct = legsTankPct.Percent();
        Fraction legsCeil = legsTankCeilingPct.Percent().Max(Fraction.Of(20.0));
        // Acute anaerobic reserve (W') oxygen debt is deficit below the tank's current ceiling.
        Fraction legsDebtFrac = ((legsCeil - legsPct) / legsCeil).Limit01();

        Fraction postExerciseDrive = (((intensity - Fraction.Of(0.18)) / Fraction.Of(0.78)).Limit01())
            .Max(Fraction.Of(0.70) * legsDebtFrac);
        RateBpm targetTail = MaxPostExerciseHrTailBpm * postExerciseDrive;
        RateBpm baseHr = sleeping ? SleepHrBpm : RestingHrBpm;
        Fraction thermalDrift = Fraction.Of(8.5) * (coreTempC - TempC.C(37.0)).Max(Fraction.Zero);
        Fraction dehyDrift = Fraction.Of(5.5) * dehydrationPct.Points();
        Fraction dayDrift = Fraction.Of(0.5) * walkedSinceSleepHours.Hours().Min(Fraction.Of(12.0));
        Fraction coldSlow = Fraction.Of(10.0) * (TempC.C(34.5) - coreTempC).Max(Fraction.Zero);
        // Acute peripheral cold-stress sympathetic activation (Tipton 1989 / Castellani & Young 2016),
        // fading out as hypothermic slowed heart rate dominates below 34.5 C core.
        Fraction coldCoreGate = ((coreTempC - TempC.C(33.5)) / Fraction.Of(1.5)).Limit01();
        Fraction coldSkinDrop = (TempC.C(30.5) - skinC).Max(Fraction.Zero);
        Fraction coldSkinHr = sleeping
            ? Fraction.Zero
            : (Fraction.Of(1.5) * coldSkinDrop).Min(Fraction.Of(15.0)) * coldCoreGate;
        Fraction coldSkinBreath = sleeping
            ? Fraction.Zero
            : (Fraction.Of(0.35) * coldSkinDrop).Min(Fraction.Of(4.0)) * coldCoreGate;

        // Acute hypoxic ventilatory drive below 84.5 kPa (~1,500 m ASL;
        // Schoene et al. 1984 / West 2012): ~+9% at 2,400 m up to ~+25% at 4,200 m.
        Fraction hypoxicVentDriveScale = stationP < HypoxicVentDriveThresholdKpa
            ? Fraction.One + Fraction.Of(0.85)
                * ((HypoxicVentDriveThresholdKpa.Kpa() - stationP.Kpa()) / HypoxicVentDriveThresholdKpa.Kpa())
                    .Limit01()
            : Fraction.One;

        Fraction baseBreath = (sleeping ? SleepBreathsPerMin : RestBreathsPerMin).BreathsPerMin();
        Fraction vt = VentilatoryThresholdFrac;
        Fraction maxBreath = MaxBreathsPerMin.BreathsPerMin();
        Fraction aerobicIntensity = intensity.Min(Fraction.One);
        Fraction effortBreath = aerobicIntensity <= vt
            ? baseBreath + (Fraction.Of(30.0) - baseBreath) * (aerobicIntensity / vt)
            : Fraction.Of(30.0) + (maxBreath - Fraction.Of(30.0))
                * ((aerobicIntensity - vt) / (Fraction.One - vt));
        Fraction breathThermal = Fraction.Of(3.0) * (coreTempC - TempC.C(38.0)).Max(Fraction.Zero)
            - Fraction.Of(4.0) * (TempC.C(33.5) - coreTempC).Max(Fraction.Zero);

        // Exertional tunnel vision only develops near anaerobic exhaustion (legsPct < 35%)
        // at peak intensity — never 30 seconds into fresh exertion.
        Fraction highEffort = ((intensity - Fraction.Of(0.88)) / Fraction.Of(0.22)).Limit01();
        Fraction exhaustionDrive = ((Fraction.Of(35.0) - legsPct) / Fraction.Of(30.0)).Limit01();
        Fraction heatVision = ((coreTempC - TempC.C(39.0)) / Fraction.Of(1.5)).Limit01();
        Fraction dehyVision = ((dehydrationPct.Points() - Fraction.Of(5.0)) / Fraction.Of(5.0)).Limit01();
        Fraction naMmolL = plasmaSodiumMmolL.MmolPerL();
        Fraction naVision = (((Fraction.Of(132.0) - naMmolL) / Fraction.Of(8.0)).Limit01())
            .Max(((naMmolL - Fraction.Of(150.0)) / Fraction.Of(12.0)).Limit01());
        Fraction visionTarget = (Fraction.Of(0.75) * highEffort * exhaustionDrive)
            .Max(Fraction.Of(0.75) * heatVision)
            .Max((Fraction.Of(0.55) * dehyVision).Max(Fraction.Of(0.65) * naVision))
            .Limit01();

        RateBpm curTail = PostExerciseHrTailBpm;
        RateBpm curHr = HeartRateBpm;
        BreathingRatePerMin curBreath = BreathingRateBreathsPerMin;
        Fraction curVis = TunnelVisionFrac;
        Fraction hrSpanBpm = (MaxHrBpm - RestingHrBpm).PerMin();

        RateBpm ComputeTargetHr(RateBpm tail)
        {
            Fraction effortHr = (hrSpanBpm * intensity).Max(tail.PerMin());
            return RateBpm.Bpm(
                (baseHr.PerMin() + effortHr + thermalDrift + dehyDrift + dayDrift + coldSkinHr - coldSlow)
                    .LimitTo(Fraction.Of(30.0), MaxHrBpm.PerMin()));
        }

        BreathingRatePerMin ComputeTargetBreath(RateBpm tail)
        {
            Fraction postExerciseBreath = (Fraction.Of(0.24) * tail.PerMin())
                .Max(Fraction.Of(10.0) * legsDebtFrac);
            return BreathingRatePerMin.BreathsPerMin(
                ((effortBreath.Max(baseBreath + postExerciseBreath) + breathThermal + coldSkinBreath) * hypoxicVentDriveScale)
                    .LimitTo(Fraction.Of(8.0), Fraction.Of(62.0)));
        }

        WorldSeconds remainingSec = totalSec;
        while (remainingSec > WorldSeconds.Zero)
        {
            WorldSeconds dtSec;
            if (remainingSec <= MaxSubstepSec)
            {
                dtSec = remainingSec;
                remainingSec = WorldSeconds.Zero;
            }
            else
            {
                dtSec = MaxSubstepSec;
                remainingSec -= MaxSubstepSec;
            }

            curTail = RelaxBpm(curTail, targetTail, dtSec,
                targetTail > curTail ? PostExerciseHrRiseTauSec : PostExerciseHrFallTauSec);
            RateBpm targetHr = ComputeTargetHr(curTail);
            curHr = RelaxBpm(curHr, targetHr, dtSec,
                targetHr > curHr ? HrRiseTauSec : HrFallTauSec);

            BreathingRatePerMin breathTarget = ComputeTargetBreath(curTail);
            curBreath = RelaxBreathingRate(curBreath, breathTarget, dtSec,
                breathTarget > curBreath ? BreathRiseTauSec : BreathFallTauSec);

            curVis = RelaxFrac(curVis, visionTarget, dtSec, VisionTauSec);

            if (remainingSec > WorldSeconds.Zero
                && (curTail.PerMin() - targetTail.PerMin()).Abs() < RateConvergenceEps
                && (curHr.PerMin() - targetHr.PerMin()).Abs() < RateConvergenceEps
                && (curBreath.BreathsPerMin() - breathTarget.BreathsPerMin()).Abs() < RateConvergenceEps
                && (curVis - visionTarget).Abs() < VisionConvergenceEps)
            {
                curTail = targetTail;
                curHr = ComputeTargetHr(targetTail);
                curBreath = ComputeTargetBreath(targetTail);
                curVis = visionTarget;
                break;
            }
        }

        PostExerciseHrTailBpm = curTail;
        HeartRateBpm = curHr;
        BreathingRateBreathsPerMin = curBreath;
        TunnelVisionFrac = curVis;
    }

    private static RateBpm RelaxBpm(RateBpm current, RateBpm target, WorldSeconds dtSec, WorldSeconds tauSec)
        => RateBpm.Bpm(RelaxFrac(current.PerMin(), target.PerMin(), dtSec, tauSec));

    private static BreathingRatePerMin RelaxBreathingRate(
        BreathingRatePerMin current, BreathingRatePerMin target, WorldSeconds dtSec, WorldSeconds tauSec)
        => BreathingRatePerMin.BreathsPerMin(RelaxFrac(current.BreathsPerMin(), target.BreathsPerMin(), dtSec, tauSec));

    private static Fraction RelaxFrac(Fraction current, Fraction target, WorldSeconds dtSec, WorldSeconds tauSec)
    {
        Fraction diff = target - current;
        if (diff.Abs() < Fraction.Of(1e-7)) return target;
        return current + diff * (Fraction.One - (-(dtSec / tauSec)).Exp());
    }

    /// <summary>Plain-English cardiovascular / breathing readout when elevated, or null at ease.</summary>
    public string? CardioFeltWord()
    {
        if (TunnelVisionFrac >= Fraction.Of(0.45))
            return HeartRateBpm >= RateBpm.Bpm(150.0)
                ? "tunnel vision — pulse hammering"
                : "tunnel vision — lightheaded";

        string? hrCue = HeartRateBpm >= RateBpm.Bpm(172.0) ? "heart hammering"
            : HeartRateBpm >= RateBpm.Bpm(148.0) ? "pulse racing"
            : HeartRateBpm >= RateBpm.Bpm(122.0) ? "heart working hard"
            : null;

        string? breathCue = BreathingRateBreathsPerMin >= BreathingRatePerMin.BreathsPerMin(42.0) ? "gasping"
            : BreathingRateBreathsPerMin >= BreathingRatePerMin.BreathsPerMin(30.0) ? "breathing hard"
            : BreathingRateBreathsPerMin >= BreathingRatePerMin.BreathsPerMin(24.0) ? "breathing deeper"
            : null;

        if (hrCue is not null && breathCue is not null)
            return $"{hrCue}, {breathCue}";
        return hrCue ?? breathCue;
    }

    public void CopyFrom(CardioState other)
    {
        HeartRateBpm = other.HeartRateBpm;
        PostExerciseHrTailBpm = other.PostExerciseHrTailBpm;
        BreathingRateBreathsPerMin = other.BreathingRateBreathsPerMin;
        TunnelVisionFrac = other.TunnelVisionFrac;
    }
}
