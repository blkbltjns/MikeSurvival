namespace MikeSurvival.Model;

/// <summary>The cost of moving: the two published locomotion curves — the
/// Pandolf walk and the Minetti run — the cheaper of the two, the ladder's
/// vertical rate, and the locomotion read floored at rest. The curves'
/// coefficients, the terrain table and the rest floor stay on the
/// <see cref="Energy"/> constants surface; the arithmetic over them lives
/// here.</summary>
internal static class Gait
{
    /// <summary>Pandolf, Givoni &amp; Goldman 1977 walking cost (W), floored
    /// at standing metabolism: M = 1.5W + 2(W+L)(L/W)^2
    /// + n(W+L)(1.5V^2 + 0.35 V G), with the terrain factor n on the
    /// movement term only [V — J Appl Physiol 43(4):577-581, PMID 908672;
    /// the coefficients 1.5/2.0/1.5/0.35 are the paper's]. The floor keeps
    /// downhill grades from going negative. Validated envelope: the paper's
    /// own data cover 0.2-1.0 m/s with 32-50 kg backpack loads; the
    /// commonly quoted envelope is speeds to ~1.67 m/s, loads to 40 kg,
    /// grades 0-10%. The model's 1.8 m/s loaded march sits at that edge —
    /// an extrapolation — and its 2.4 m/s fast-walk crossover is beyond it.
    /// Known critiques in both directions: the equation under-predicts
    /// heavy modern loads by 12-33% (Drain et al. 2017, PMID 28919496) and
    /// overestimates downhill cost 20-30% uncorrected (Santee et al. 2001);
    /// the Santee downhill correction is the recommended pairing for
    /// complex terrain (Looney et al. 2018, PMID 29860513). The grade term
    /// comes from Givoni &amp; Goldman 1971 and is untested in the 1977
    /// paper.</summary>
    internal static PowerW WalkW(MassKg MassKg, LoadKg LoadKg, SpeedMps SpeedMps,
        GradePct GradePct, TerrainFraction? TerrainFrac = null)
    {
        Fraction Terrain = (TerrainFrac ?? TerrainFraction.Fraction(Fraction.One)).Fraction();
        Fraction TotalKg = (MassKg + LoadKg).Kg();
        Fraction LoadShare = LoadKg / MassKg;
        Fraction LoadTermWatts = Fraction.Of(2.0) * TotalKg
            * LoadShare * LoadShare;
        Fraction MoveTermWatts = TotalKg
            * (Fraction.Of(1.5) * SpeedMps.Mps() * SpeedMps.Mps()
                + Fraction.Of(0.35) * SpeedMps.Mps() * GradePct.Percent());
        Fraction MetabolicWatts = Fraction.Of(1.5) * MassKg.Kg() + LoadTermWatts
            + Terrain * MoveTermWatts;
        Fraction StandingWatts = Fraction.Of(1.5) * MassKg.Kg();
        return PowerW.W(MetabolicWatts < StandingWatts ? StandingWatts : MetabolicWatts);
    }

    /// <summary>Minetti, Moia, Roi, Susta &amp; Ferretti 2002 cost of
    /// running (J/kg/m) — the paper's 5th-order polynomial, whose constant
    /// term bills 3.6 J/kg/m at level grade, clamped to the measured ±0.45
    /// slope domain [V — J Appl Physiol 93(3):1039-1046, PMID 12183501;
    /// coefficients consistent with the published fit].</summary>
    internal static Fraction MinettiCost(GradePct gradePct)
    {
        Fraction i = gradePct.Fraction();
        if (i < Fraction.Of(-0.45)) i = Fraction.Of(-0.45);
        if (i > Fraction.Of(0.45)) i = Fraction.Of(0.45);
        return Fraction.Of(155.4) * i * i * i * i * i
             - Fraction.Of(30.4) * i * i * i * i
             - Fraction.Of(43.3) * i * i * i
             + Fraction.Of(46.3) * i * i
             + Fraction.Of(19.5) * i
             + Fraction.Of(3.6);
    }

    /// <summary>Running gross watts: standing terms + Minetti cost per meter
    /// x total mass x speed, with the terrain factor on the movement term
    /// only. Running economy scales the Minetti term; muscle damage adds an
    /// oxygen penalty on the run curve only, up to the published +7%
    /// ceiling.</summary>
    internal static PowerW RunW(MassKg MassKg, LoadKg LoadKg, SpeedMps SpeedMps,
        GradePct GradePct, Fraction? EconFrac = null, EimdPct EimdPct = default,
        TerrainFraction? TerrainFrac = null)
    {
        Fraction Econ = EconFrac ?? Fraction.One;
        Fraction Terrain = (TerrainFrac ?? TerrainFraction.Fraction(Fraction.One)).Fraction();
        Fraction penaltyFraction = Fraction.Of(Energy.EimdCostFrac) * EimdPct.Percent() / Fraction.Of(100.0);
        if (penaltyFraction > Fraction.Of(Energy.EimdCostMaxFrac)) penaltyFraction = Fraction.Of(Energy.EimdCostMaxFrac);
        Fraction TotalKg = (MassKg + LoadKg).Kg();
        Fraction LoadShare = LoadKg / MassKg;
        Fraction JPerKgPerMetre = MinettiCost(GradePct) * Econ
                    * (Fraction.One + penaltyFraction);
        return PowerW.W(Fraction.Of(1.5) * MassKg.Kg()
             + Fraction.Of(2.0) * TotalKg * LoadShare * LoadShare
             + Terrain * JPerKgPerMetre * TotalKg * SpeedMps.Mps());
    }

    /// <summary>Cheaper of the walk and run curves. The walk/run transition
    /// is this minimum, chosen at each speed. Unloaded, the published
    /// anchors are the energetic cost-curve crossing at 2.24 m/s and the
    /// preferred transition at 2.06 m/s (Hreljac 1993, Med Sci Sports Exerc
    /// 25(10):1158-62, PMID 8231761); the model's loaded crossing sits
    /// above them — the right direction for load carriage.</summary>
    internal static PowerW CostW(MassKg MassKg, LoadKg LoadKg,
        SpeedMps SpeedMps, GradePct GradePct, Fraction? EconFrac = null,
        EimdPct EimdPct = default, TerrainFraction? TerrainFrac = null)
    {
        Fraction Econ = EconFrac ?? Fraction.One;
        TerrainFraction Terrain = TerrainFrac ?? TerrainFraction.Fraction(Fraction.One);
        PowerW WalkWatts = WalkW(MassKg, LoadKg, SpeedMps, GradePct,
            Terrain);
        PowerW RunWatts = RunW(MassKg, LoadKg, SpeedMps, GradePct, Econ,
            EimdPct, Terrain);
        return RunWatts < WalkWatts ? RunWatts : WalkWatts;
    }

    /// <summary>Vertical work at the published 8.0-MET ladder rate, applied
    /// to body mass plus carried load. [V] The 8.0-MET rate is published for
    /// body mass; applying the same rate per kilogram to the pack is the
    /// model's choice, not a measurement.</summary>
    internal static PowerW LadderW(MassKg MassKg, LoadKg LoadKg)
        => PowerW.W(Fraction.Of(Energy.LadderMets) * Fraction.Of(3.5) * MassKg.Kg() * Fraction.Of(0.001) * Fraction.Of(20.9) * Fraction.Of(1000.0 / 60.0)
           * ((MassKg + LoadKg).Kg() / MassKg.Kg()));

    /// <summary>Locomotion watts used at a speed, floored at rest.</summary>
    internal static PowerW UsedW(LoadKg LoadKg, SpeedMps SpeedMps,
        GradePct GradePct, EimdPct EimdPct, TerrainFraction TerrainFrac)
    {
        PowerW MetabolicWatts = CostW(Energy.MassKg, LoadKg, SpeedMps,
            GradePct, Fraction.One, EimdPct, TerrainFrac);
        return MetabolicWatts < Energy.RestWatts ? Energy.RestWatts : MetabolicWatts;
    }
}
