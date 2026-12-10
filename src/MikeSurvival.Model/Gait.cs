namespace MikeSurvival.Model;

/// <summary>The cost of moving: the two published locomotion curves — the
/// Pandolf walk and the Minetti run — the cheaper of the two, the ladder's
/// vertical rate, and the locomotion read floored at rest. The curves'
/// coefficients, the terrain table and the rest floor stay on the
/// <see cref="Energy"/> constants surface; the arithmetic over them lives
/// here.</summary>
internal static class Gait
{
    /// <summary>Effective terrain multiplier accounting for deeper footprint
    /// sinkage under external pack load on compressible soft surfaces (snow,
    /// sand, mud; Pandolf, Haisman &amp; Goldman 1976).</summary>
    internal static Fraction EffectiveTerrainFactor(Fraction BaseTerrain, Fraction LoadShare)
    {
        if (BaseTerrain <= Fraction.Of(1.5) || LoadShare <= Fraction.Zero)
            return BaseTerrain;
        return BaseTerrain * (Fraction.One + Fraction.Of(0.65) * LoadShare);
    }

    /// <summary>Minetti et al. (2002) walking energy cost polynomial (J/kg/m)
    /// over gradients in [-0.45, +0.45] [V — J Appl Physiol 93(3):1039-1046,
    /// PMID 12183501]. Strictly positive across all downhill grades (minimum
    /// ~0.93 J/kg/m around -15%).</summary>
    internal static Fraction WalkCostJPerKgPerMeter(GradePct gradePct)
    {
        Fraction i = gradePct.Fraction();
        if (i < Fraction.Of(-0.45)) i = Fraction.Of(-0.45);
        if (i > Fraction.Of(0.45)) i = Fraction.Of(0.45);
        Fraction cost = Fraction.Of(280.5) * i * i * i * i * i
                      - Fraction.Of(58.7) * i * i * i * i
                      - Fraction.Of(76.8) * i * i * i
                      + Fraction.Of(51.9) * i * i
                      + Fraction.Of(19.6) * i
                      + Fraction.Of(2.5);
        return cost < Fraction.Of(0.90) ? Fraction.Of(0.90) : cost;
    }

    /// <summary>Pandolf, Givoni &amp; Goldman 1977 uphill/level walking cost (W)
    /// paired continuously at 0% grade with Minetti et al. (2002) downhill cost
    /// so downhill movement never goes negative, never undercuts loaded standing
    /// metabolism, and never inverts soft-terrain cost. Soft surfaces (snow,
    /// sand, mud) scale resistance with load-induced footprint sinkage.</summary>
    internal static PowerW WalkWatts(MassKg MassKg, LoadKg LoadKg, SpeedMps SpeedMps,
        GradePct GradePct, TerrainMultiplier? TerrainFrac = null,
        bool TerrainIncludesLoadSinkage = false)
    {
        Fraction BaseTerrain = (TerrainFrac ?? TerrainMultiplier.Fraction(Fraction.One)).Fraction();
        Fraction TotalKg = (MassKg + LoadKg).Kg();
        Fraction LoadShare = LoadKg / MassKg;
        Fraction Terrain = TerrainIncludesLoadSinkage
            ? BaseTerrain
            : EffectiveTerrainFactor(BaseTerrain, LoadShare);
        Fraction LoadTermWatts = Fraction.Of(2.0) * TotalKg
            * LoadShare * LoadShare;
        Fraction V = SpeedMps.Mps();
        Fraction G = GradePct.Percent();
        Fraction MoveTermWatts;
        if (G >= Fraction.Zero)
        {
            MoveTermWatts = TotalKg * (Fraction.Of(1.5) * V * V + Fraction.Of(0.35) * V * G);
        }
        else
        {
            // Strictly positive Minetti (2002) downhill curve normalized to match
            // Pandolf's 1.5*V^2 continuously at G = 0%.
            Fraction DownRatio = WalkCostJPerKgPerMeter(GradePct) / Fraction.Of(2.5);
            MoveTermWatts = TotalKg * Fraction.Of(1.5) * V * V * DownRatio;
        }
        Fraction StandingLoadedWatts = Fraction.Of(1.5) * MassKg.Kg() + LoadTermWatts;
        Fraction MetabolicWatts = StandingLoadedWatts + Terrain * MoveTermWatts;
        return PowerW.W(MetabolicWatts < StandingLoadedWatts ? StandingLoadedWatts : MetabolicWatts);
    }

    /// <summary>Minetti, Moia, Roi, Susta &amp; Ferretti 2002 cost of
    /// running (J/kg/m) — the paper's 5th-order polynomial, whose constant
    /// term drains 3.6 J/kg/m at level grade, held to the measured ±0.45
    /// slope domain [V — J Appl Physiol 93(3):1039-1046, PMID 12183501;
    /// coefficients consistent with the published fit].</summary>
    internal static Fraction RunCostJPerKgPerMeter(GradePct gradePct)
    {
        Fraction rawI = gradePct.Fraction();
        Fraction i = rawI;
        if (i < Fraction.Of(-0.45)) i = Fraction.Of(-0.45);
        if (i > Fraction.Of(0.45)) i = Fraction.Of(0.45);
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

    /// <summary>Running gross watts: standing terms + Minetti cost per meter
    /// x total mass x speed, with soft-surface load sinkage and a vertical-impact
    /// penalty when running with a pack. Running economy scales the Minetti term;
    /// muscle damage adds an oxygen penalty on the run curve only, up to +7%.</summary>
    internal static PowerW RunWatts(MassKg MassKg, LoadKg LoadKg, SpeedMps SpeedMps,
        GradePct GradePct, Fraction? EconomyFrac = null, EimdPct EimdPct = default,
        TerrainMultiplier? TerrainFrac = null,
        bool TerrainIncludesLoadSinkage = false)
    {
        Fraction Econ = EconomyFrac ?? Fraction.One;
        Fraction BaseTerrain = (TerrainFrac ?? TerrainMultiplier.Fraction(Fraction.One)).Fraction();
        Fraction PenaltyFrac = Fraction.Of(Energy.EimdCostFrac) * EimdPct.Percent() / Fraction.Of(100.0);
        if (PenaltyFrac > Fraction.Of(Energy.EimdCostMaxFrac)) PenaltyFrac = Fraction.Of(Energy.EimdCostMaxFrac);
        Fraction TotalKg = (MassKg + LoadKg).Kg();
        Fraction LoadShare = LoadKg / MassKg;
        Fraction Terrain = TerrainIncludesLoadSinkage
            ? BaseTerrain
            : EffectiveTerrainFactor(BaseTerrain, LoadShare);
        Fraction PackBouncePenalty = Fraction.One + Fraction.Of(0.60) * LoadShare;
        Fraction JPerKgPerMeter = RunCostJPerKgPerMeter(GradePct) * Econ
                    * (Fraction.One + PenaltyFrac) * PackBouncePenalty;
        return PowerW.W(Fraction.Of(1.5) * MassKg.Kg()
             + Fraction.Of(2.0) * TotalKg * LoadShare * LoadShare
             + Terrain * JPerKgPerMeter * TotalKg * SpeedMps.Mps());
    }

    /// <summary>Cheaper of the walk and run curves at each speed. Unloaded,
    /// the published anchors are the energetic cost-curve crossing at
    /// 2.24 m/s and the preferred transition at 2.06 m/s (Hreljac 1993,
    /// Med Sci Sports Exerc 25(10):1158-62, PMID 8231761).</summary>
    internal static PowerW CostWatts(MassKg MassKg, LoadKg LoadKg,
        SpeedMps SpeedMps, GradePct GradePct, Fraction? EconFrac = null,
        EimdPct EimdPct = default, TerrainMultiplier? TerrainFrac = null,
        bool TerrainIncludesLoadSinkage = false)
    {
        Fraction Econ = EconFrac ?? Fraction.One;
        TerrainMultiplier Terrain = TerrainFrac ?? TerrainMultiplier.Fraction(Fraction.One);
        PowerW WalkPowerWatts = WalkWatts(MassKg, LoadKg, SpeedMps, GradePct,
            Terrain, TerrainIncludesLoadSinkage);
        PowerW RunPowerWatts = RunWatts(MassKg, LoadKg, SpeedMps, GradePct, Econ,
            EimdPct, Terrain, TerrainIncludesLoadSinkage);
        return RunPowerWatts < WalkPowerWatts ? RunPowerWatts : WalkPowerWatts;
    }

    /// <summary>Standing postural metabolic cost when holding an external load
    /// in place (standing baseline + Pandolf static load cost + isometric grip
    /// stabilization for any hand-carried mass).</summary>
    internal static PowerW StandingCarryWatts(MassKg MassKg, LoadKg LoadKg,
        LoadKg HandCarryKg = default)
    {
        Fraction TotalKg = (MassKg + LoadKg).Kg();
        Fraction LoadShare = LoadKg / MassKg;
        Fraction Watts = Fraction.Of(1.5) * MassKg.Kg()
            + Fraction.Of(2.0) * TotalKg * LoadShare * LoadShare
            + Fraction.Of(2.2) * HandCarryKg.Kg();
        return PowerW.W(Watts);
    }

    /// <summary>Isometric forearm/grip metabolic add-on for hand-carried loads (W),
    /// applied consistently to both standing and moving hand carries.</summary>
    internal static PowerW HandGripWatts(LoadKg HandCarryKg)
        => PowerW.W(Fraction.Of(2.2) * HandCarryKg.Kg());

    /// <summary>Default 8-MET ladder climb rate (0.1852 m/s vertical) when no
    /// explicit vertical climb rate is supplied.</summary>
    internal static PowerW LadderWatts(MassKg MassKg, LoadKg LoadKg)
        => LadderWatts(MassKg, LoadKg, SpeedMps.Mps(Fraction.Of(0.1852)));

    /// <summary>Vertical ladder work computed from actual vertical climb rate at
    /// ~22% gross climbing efficiency plus standing posture, strictly continuous
    /// down to 0.0 m/s (no cliff when pace-capped to zero).</summary>
    internal static PowerW LadderWatts(MassKg MassKg, LoadKg LoadKg, SpeedMps VerticalMps)
    {
        Fraction V = VerticalMps > SpeedMps.Zero ? VerticalMps.Mps() : Fraction.Zero;
        Fraction TotalKg = (MassKg + LoadKg).Kg();
        Fraction MechanicalW = TotalKg * Fraction.Of(9.80665) * V;
        Fraction MetabolicW = Fraction.Of(1.5) * MassKg.Kg() + MechanicalW / Fraction.Of(0.22);
        return PowerW.W(MetabolicW);
    }

    /// <summary>Locomotion watts used at a speed for a given body mass, floored at rest.</summary>
    internal static PowerW UsedWatts(MassKg MassKg, LoadKg LoadKg, SpeedMps SpeedMps,
        GradePct GradePct, EimdPct EimdPct, TerrainMultiplier TerrainFrac,
        bool TerrainIncludesLoadSinkage = false)
    {
        PowerW MetabolicWatts = CostWatts(MassKg, LoadKg, SpeedMps,
            GradePct, Fraction.One, EimdPct, TerrainFrac, TerrainIncludesLoadSinkage);
        return MetabolicWatts < Energy.RestWatts ? Energy.RestWatts : MetabolicWatts;
    }

    /// <summary>Locomotion watts used at reference 80 kg body mass, floored at rest.</summary>
    internal static PowerW UsedWatts(LoadKg LoadKg, SpeedMps SpeedMps,
        GradePct GradePct, EimdPct EimdPct, TerrainMultiplier TerrainFrac)
        => UsedWatts(Energy.MassKg, LoadKg, SpeedMps, GradePct, EimdPct, TerrainFrac);
}
