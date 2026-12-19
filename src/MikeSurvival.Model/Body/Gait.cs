namespace MikeSurvival.Model;

/// <summary>Locomotion metabolic energy cost: Pandolf (1977) walking paired
/// continuously at 0% grade with Minetti (2002) downhill walking, Minetti
/// (2002) running, cheaper-curve selection, standing-carry posture/grip cost,
/// and mass-scaled resting floor.</summary>
internal static class Gait
{
    private static readonly Fraction SoftTerrainRampStart = Fraction.Of(1.25);
    private static readonly Fraction SoftTerrainRampEnd = Fraction.Of(1.64);
    private static readonly Fraction StandingCarryBlendSpanKg = Fraction.Of(3.0);

    /// <summary>Effective terrain multiplier accounting for deeper footprint
    /// sinkage under external pack load on compressible soft surfaces (snow,
    /// sand, mud; Pandolf, Haisman &amp; Goldman 1976). Smoothly ramps across
    /// terrain factors in [1.25, 1.64] so firm surfaces (&lt;= 1.22) pay zero
    /// sinkage and mud/sand/snow (&gt;= 1.64) pay full sinkage without a step
    /// cliff.</summary>
    internal static Fraction EffectiveTerrainFactor(Fraction baseTerrain, Fraction loadShare)
    {
        if (baseTerrain <= SoftTerrainRampStart || loadShare <= Fraction.Zero)
            return baseTerrain;
        Fraction weight = ModelMath.SmoothStep(SoftTerrainRampStart, SoftTerrainRampEnd, baseTerrain);
        return baseTerrain * (Fraction.One + Fraction.Of(0.65) * loadShare * weight);
    }

    /// <summary>Pandolf (1977) standing posture plus static load term (W):
    /// 1.5*M + 2.0*(M + L)*(L/M)^2.</summary>
    private static Fraction StandingPostureAndLoadWatts(MassKg bodyMassKg, LoadKg loadKg)
    {
        Fraction totalKg = (bodyMassKg + loadKg).Kg();
        Fraction loadShare = loadKg / bodyMassKg;
        return Fraction.Of(1.5) * bodyMassKg.Kg()
            + Fraction.Of(2.0) * totalKg * loadShare * loadShare;
    }

    /// <summary>Minetti et al. (2002) walking energy cost polynomial (J/kg/m)
    /// over gradients in [-0.45, +0.45] [V — J Appl Physiol 93(3):1039-1046,
    /// PMID 12183501]. Strictly positive across all downhill grades (minimum
    /// ~0.93 J/kg/m around -15%).</summary>
    internal static Fraction WalkCostJPerKgPerMeter(GradePct gradePct)
    {
        Fraction i = gradePct.Fraction().LimitTo(Fraction.Of(-0.45), Fraction.Of(0.45));
        Fraction cost = Fraction.Of(280.5) * i * i * i * i * i
                      - Fraction.Of(58.7) * i * i * i * i
                      - Fraction.Of(76.8) * i * i * i
                      + Fraction.Of(51.9) * i * i
                      + Fraction.Of(19.6) * i
                      + Fraction.Of(2.5);
        return cost < Fraction.Of(0.90) ? Fraction.Of(0.90) : cost;
    }

    /// <summary>Pandolf, Givoni &amp; Goldman (1977) uphill/level walking cost
    /// paired continuously at 0% grade with Minetti et al. (2002) downhill cost
    /// so downhill movement never goes negative, never undercuts loaded standing
    /// metabolism, and never inverts soft-terrain cost.</summary>
    internal static PowerW WalkWatts(MassKg bodyMassKg, LoadKg loadKg, SpeedMps speedMps,
        GradePct gradePct, TerrainMultiplier? terrainMultiplier = null,
        bool terrainIncludesLoadSinkage = false)
    {
        Fraction baseTerrain = (terrainMultiplier ?? TerrainMultiplier.One).Factor();
        Fraction totalKg = (bodyMassKg + loadKg).Kg();
        Fraction loadShare = loadKg / bodyMassKg;
        Fraction terrain = terrainIncludesLoadSinkage
            ? baseTerrain
            : EffectiveTerrainFactor(baseTerrain, loadShare);
        Fraction v = SpeedMps.Max(SpeedMps.Zero, speedMps).Mps();
        Fraction g = gradePct.Percent();
        Fraction moveTermWatts;
        if (g >= Fraction.Zero)
        {
            moveTermWatts = totalKg * (Fraction.Of(1.5) * v * v + Fraction.Of(0.35) * v * g);
        }
        else
        {
            // Strictly positive Minetti (2002) downhill curve normalized to match
            // Pandolf's 1.5*V^2 continuously at G = 0%.
            Fraction downRatio = WalkCostJPerKgPerMeter(gradePct) / Fraction.Of(2.5);
            moveTermWatts = totalKg * Fraction.Of(1.5) * v * v * downRatio;
        }
        Fraction standingLoadedWatts = StandingPostureAndLoadWatts(bodyMassKg, loadKg);
        Fraction metabolicWatts = standingLoadedWatts + terrain * moveTermWatts;
        return PowerW.W(metabolicWatts < standingLoadedWatts ? standingLoadedWatts : metabolicWatts);
    }

    /// <summary>Minetti, Moia, Roi, Susta &amp; Ferretti (2002) cost of running
    /// (J/kg/m) [V — J Appl Physiol 93(3):1039-1046, PMID 12183501], with
    /// linear gravitational extrapolation above +45% grade.</summary>
    internal static Fraction RunCostJPerKgPerMeter(GradePct gradePct)
    {
        Fraction rawI = gradePct.Fraction();
        Fraction i = rawI.LimitTo(Fraction.Of(-0.45), Fraction.Of(0.45));
        Fraction cost = Fraction.Of(155.4) * i * i * i * i * i
             - Fraction.Of(30.4) * i * i * i * i
             - Fraction.Of(43.3) * i * i * i
             + Fraction.Of(46.3) * i * i
             + Fraction.Of(19.5) * i
             + Fraction.Of(3.6);
        // Linear gravitational extrapolation above +45% (~25% climbing efficiency: g/0.25 ≈ 39.2 J/kg/m)
        // so running never undercuts walking on extreme steep walls.
        if (rawI > Fraction.Of(0.45))
            cost += Fraction.Of(40.0) * (rawI - Fraction.Of(0.45));
        return cost;
    }

    /// <summary>Running gross watts: standing terms + Minetti cost per meter *
    /// total mass * speed, with soft-surface load sinkage, pack bounce penalty,
    /// running economy, and downhill muscle-damage oxygen penalty (up to +7%).</summary>
    internal static PowerW RunWatts(MassKg bodyMassKg, LoadKg loadKg, SpeedMps speedMps,
        GradePct gradePct, Fraction? economyFrac = null, MuscleDamagePct muscleDamagePct = default,
        TerrainMultiplier? terrainMultiplier = null,
        bool terrainIncludesLoadSinkage = false)
    {
        Fraction econ = economyFrac ?? Fraction.One;
        Fraction baseTerrain = (terrainMultiplier ?? TerrainMultiplier.One).Factor();
        Fraction penaltyFrac = (Energy.MuscleDamageRunCostSlopeFrac * muscleDamagePct.Fraction())
            .Min(Energy.MuscleDamageRunCostMaxFrac);
        Fraction totalKg = (bodyMassKg + loadKg).Kg();
        Fraction loadShare = loadKg / bodyMassKg;
        Fraction terrain = terrainIncludesLoadSinkage
            ? baseTerrain
            : EffectiveTerrainFactor(baseTerrain, loadShare);
        Fraction packBouncePenalty = Fraction.One + Fraction.Of(0.60) * loadShare;
        Fraction jPerKgPerMeter = RunCostJPerKgPerMeter(gradePct) * econ
                    * (Fraction.One + penaltyFrac) * packBouncePenalty;
        Fraction v = SpeedMps.Max(SpeedMps.Zero, speedMps).Mps();
        return PowerW.W(StandingPostureAndLoadWatts(bodyMassKg, loadKg)
             + terrain * jPerKgPerMeter * totalKg * v);
    }

    /// <summary>Cheaper of the walk and run curves at each speed. Unloaded,
    /// the published anchors are the energetic cost-curve crossing at 2.24 m/s
    /// and the preferred transition at 2.06 m/s (Hreljac 1993, PMID 8231761).</summary>
    internal static PowerW CostWatts(MassKg bodyMassKg, LoadKg loadKg,
        SpeedMps speedMps, GradePct gradePct, Fraction? economyFrac = null,
        MuscleDamagePct muscleDamagePct = default, TerrainMultiplier? terrainMultiplier = null,
        bool terrainIncludesLoadSinkage = false)
    {
        Fraction econ = economyFrac ?? Fraction.One;
        TerrainMultiplier terrain = terrainMultiplier ?? TerrainMultiplier.One;
        PowerW walkPowerWatts = WalkWatts(bodyMassKg, loadKg, speedMps, gradePct,
            terrain, terrainIncludesLoadSinkage);
        PowerW runPowerWatts = RunWatts(bodyMassKg, loadKg, speedMps, gradePct, econ,
            muscleDamagePct, terrain, terrainIncludesLoadSinkage);
        return runPowerWatts < walkPowerWatts ? runPowerWatts : walkPowerWatts;
    }

    /// <summary>Standing postural metabolic cost when holding an external load
    /// in place (Pandolf static posture + load cost + isometric grip cost).
    /// When <paramref name="basalAwakeWatts"/> is provided, blends smoothly from
    /// awake basal metabolism across small loads [0, 3 kg] to eliminate any
    /// discontinuity at 1 mg.</summary>
    internal static PowerW StandingCarryWatts(MassKg bodyMassKg, LoadKg totalLoadKg,
        LoadKg handCarryKg = default, PowerW? basalAwakeWatts = null)
    {
        PowerW fullStandWatts = PowerW.W(StandingPostureAndLoadWatts(bodyMassKg, totalLoadKg))
            + HandGripWatts(handCarryKg);
        if (basalAwakeWatts is not { } basalW)
            return fullStandWatts;

        Fraction loadBlend = (totalLoadKg.Kg() / StandingCarryBlendSpanKg).Limit01();
        Fraction deltaW = (fullStandWatts.W() - basalW.W()).Max(Fraction.Zero);
        return PowerW.W(basalW.W() + deltaW * loadBlend);
    }

    /// <summary>Isometric forearm/grip metabolic add-on for hand-carried loads
    /// (W), applied consistently to standing and moving hand carries.</summary>
    internal static PowerW HandGripWatts(LoadKg handCarryKg)
        => PowerW.W(Fraction.Of(2.2) * handCarryKg.Kg());

    /// <summary>Locomotion watts used at a speed for a given body mass, floored
    /// at mass-scaled resting metabolism (1 MET).</summary>
    internal static PowerW UsedWatts(MassKg bodyMassKg, LoadKg loadKg, SpeedMps speedMps,
        GradePct gradePct, MuscleDamagePct muscleDamagePct, TerrainMultiplier terrainMultiplier,
        bool terrainIncludesLoadSinkage = false)
    {
        PowerW metabolicWatts = CostWatts(bodyMassKg, loadKg, speedMps,
            gradePct, Fraction.One, muscleDamagePct, terrainMultiplier, terrainIncludesLoadSinkage);
        PowerW restFloorWatts = Energy.RestWatts * (bodyMassKg / Energy.ReferenceBodyMassKg);
        return metabolicWatts < restFloorWatts ? restFloorWatts : metabolicWatts;
    }

    /// <summary>Locomotion watts used at reference 80 kg body mass, floored at rest.</summary>
    internal static PowerW UsedWatts(LoadKg loadKg, SpeedMps speedMps,
        GradePct gradePct, MuscleDamagePct muscleDamagePct, TerrainMultiplier terrainMultiplier)
        => UsedWatts(Energy.ReferenceBodyMassKg, loadKg, speedMps, gradePct, muscleDamagePct, terrainMultiplier);
}
