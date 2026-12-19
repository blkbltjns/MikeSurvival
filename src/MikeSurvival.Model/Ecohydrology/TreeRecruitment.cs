namespace MikeSurvival.Model;

/// <summary>Identity fixed at establishment. PlantGuild remains the physiological response group.</summary>
public enum TreeSpecies : byte
{
    Unspecified,
    LodgepolePine,
    LimberPine,
    PonderosaPine,
    EngelmannSpruce,
    SubalpineFir,
    QuakingAspen
}

/// <summary>Conditional composition of established trees, calibrated to Front Range FIA 2014–23.</summary>
internal static class TreeRecruitment
{
    // ASCII-tagged domain salts: "PINESITE", "SPRUCEFI", "RECRUITS".
    private const ulong PineSiteHashSalt = 0x50494E4553495445UL;
    private const ulong SubalpineSiteHashSalt = 0x5350525543454649UL;
    private const ulong RecruitHashSalt = 0x5245435255495453UL;

    private static readonly Meter PineBasisSpacingMeters = Meter.Create(226.680588);
    private static readonly Meter SubalpineBasisSpacingMeters = Meter.Create(187.672450);
    private static readonly Fraction PineSiteVarianceFrac = Fraction.Of(0.91325402);
    private static readonly Fraction SubalpineSiteVarianceFrac = Fraction.Of(0.72219848);
    private static readonly Fraction PineSiteStdDev = PineSiteVarianceFrac.Sqrt();
    private static readonly Fraction PineRecruitStdDev = (Fraction.One - PineSiteVarianceFrac).Sqrt();
    private static readonly Fraction SubalpineSiteStdDev = SubalpineSiteVarianceFrac.Sqrt();
    private static readonly Fraction SubalpineRecruitStdDev = (Fraction.One - SubalpineSiteVarianceFrac).Sqrt();

    // Regional Front Range FIA (2014–23) species priors and multinomial elevation/slope logits.
    private static readonly Fraction SubalpineFirPriorProb = Fraction.Of(0.47422786);
    private static readonly Meter ReferenceElevationMeters = Meter.Create(2700.0);
    private static readonly Meter ElevationScaleMeters = Meter.Create(300.0);
    private static readonly Fraction LodgepoleIntercept = Fraction.Of(0.01806572);
    private static readonly Fraction LodgepoleElevCoeff = Fraction.Of(1.81890416);
    private static readonly Fraction LodgepoleSlopeCoeff = Fraction.Of(0.43924530);
    private static readonly Fraction LimberIntercept = Fraction.Of(-2.45359071);
    private static readonly Fraction LimberElevCoeff = Fraction.Of(1.99593581);
    private static readonly Fraction LimberSlopeCoeff = Fraction.Of(6.30269204);

    // Reuse the normalized quantile within the winning guild interval so guild choice, stem ID,
    // and environmental history are unaffected. Aspen suckers inherit their single species.
    internal static TreeSpecies Resolve(
        PlantGuild guild,
        ulong worldSeed,
        ulong stableId,
        Meter xMeters,
        Meter zMeters,
        in EcoSiteCondition site,
        Fraction withinGuildQuantile)
    {
        if (guild == PlantGuild.QuakingAspen) return TreeSpecies.QuakingAspen;
        bool isPine = guild == PlantGuild.MontanePine;
        if (!isPine && guild != PlantGuild.SubalpineConifer) return TreeSpecies.Unspecified;

        Fraction quantile = withinGuildQuantile.Limit01();
        ulong key = EcoDeterministicHash.Mix64(worldSeed ^ (isPine ? PineSiteHashSalt : SubalpineSiteHashSalt));
        (Fraction siteA, Fraction siteB) = SiteEffects(key, xMeters, zMeters,
            isPine ? PineBasisSpacingMeters : SubalpineBasisSpacingMeters);
        ulong birth = EcoDeterministicHash.Mix64(key ^ stableId ^ RecruitHashSalt);
        (Fraction a, Fraction b) = NormalPair(birth, quantile);

        if (!isPine)
        {
            // Regional estimate outperformed a topographic split in held-out counties.
            Fraction pFir = NormalCdf(SubalpineSiteStdDev * siteA + SubalpineRecruitStdDev * a);
            return pFir < SubalpineFirPriorProb ? TreeSpecies.SubalpineFir : TreeSpecies.EngelmannSpruce;
        }

        Fraction normElev = (site.ElevationMeters - ReferenceElevationMeters) / ElevationScaleMeters;
        Fraction sinSlope = site.SlopeRad.Sin();
        Fraction lodgepoleWeight = (LodgepoleIntercept + LodgepoleElevCoeff * normElev + LodgepoleSlopeCoeff * sinSlope).Exp();
        Fraction limberWeight = (LimberIntercept + LimberElevCoeff * normElev + LimberSlopeCoeff * sinSlope).Exp();
        Fraction nonPonderosaSum = lodgepoleWeight + limberWeight;
        Fraction p = NormalCdf(PineSiteStdDev * siteA + PineRecruitStdDev * a);
        if (p * (Fraction.One + nonPonderosaSum) < Fraction.One) return TreeSpecies.PonderosaPine;
        Fraction q = NormalCdf(PineSiteStdDev * siteB + PineRecruitStdDev * b);
        return q * nonPonderosaSum < lodgepoleWeight ? TreeSpecies.LodgepolePine : TreeSpecies.LimberPine;
    }

    private static (Fraction, Fraction) SiteEffects(ulong key, Meter xMeters, Meter zMeters, Meter scaleMeters)
    {
        // Random orientation and phase are fixed for the world, independent of storage boundaries.
        AngleRad theta = AngleRad.TwoPi * EcoDeterministicHash.ToUnitFraction(key);
        Fraction c = theta.Cos(), s = theta.Sin();
        Fraction x = (xMeters * c - zMeters * s) / scaleMeters
            + EcoDeterministicHash.ToUnitFraction(EcoDeterministicHash.Mix64(key ^ 1UL));
        Fraction z = (xMeters * s + zMeters * c) / scaleMeters
            + EcoDeterministicHash.ToUnitFraction(EcoDeterministicHash.Mix64(key ^ 2UL));
        int ix = x.FloorToInt(), iz = z.FloorToInt();
        AngleRad rx = AngleRad.Pi * ((x - Fraction.Of(ix)) * Fraction.Of(0.5));
        AngleRad rz = AngleRad.Pi * ((z - Fraction.Of(iz)) * Fraction.Of(0.5));
        Fraction cx = rx.Cos(), sx = rx.Sin(), cz = rz.Cos(), sz = rz.Sin();
        // Product of sine/cosine weights has sum of squares one at every position.
        (Fraction a0, Fraction b0) = Node(key, ix, iz);
        (Fraction a1, Fraction b1) = Node(key, ix + 1, iz);
        (Fraction a2, Fraction b2) = Node(key, ix, iz + 1);
        (Fraction a3, Fraction b3) = Node(key, ix + 1, iz + 1);
        return (cz * (cx * a0 + sx * a1) + sz * (cx * a2 + sx * a3),
                cz * (cx * b0 + sx * b1) + sz * (cx * b2 + sx * b3));
    }

    private static (Fraction, Fraction) Node(ulong key, int i, int j)
    {
        ulong node = EcoDeterministicHash.Hash5(key, i, j, 0, 0);
        return NormalPair(node, EcoDeterministicHash.ToUnitFraction(EcoDeterministicHash.Mix64(node)));
    }

    private static (Fraction, Fraction) NormalPair(ulong key, Fraction phase)
    {
        Fraction radius = (-Fraction.Of(2) * (Fraction.One - EcoDeterministicHash.ToUnitFraction(key)).Log()).Sqrt();
        AngleRad theta = AngleRad.TwoPi * phase;
        return (radius * theta.Cos(), radius * theta.Sin());
    }

    // Abramowitz & Stegun 26.2.17. Absolute error below 7.5e-8.
    private static Fraction NormalCdf(Fraction x)
    {
        Fraction t = Fraction.One / (Fraction.One + Fraction.Of(0.2316419) * x.Abs());
        Fraction poly = t * (Fraction.Of(0.319381530) + t * (Fraction.Of(-0.356563782)
            + t * (Fraction.Of(1.781477937) + t * (Fraction.Of(-1.821255978) + t * Fraction.Of(1.330274429)))));
        Fraction tail = (-Fraction.Of(0.5) * x * x).Exp() * Fraction.Of(0.3989422804014327) * poly;
        return x < Fraction.Zero ? tail : Fraction.One - tail;
    }
}
