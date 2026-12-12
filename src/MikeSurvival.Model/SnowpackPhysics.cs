using System;

namespace MikeSurvival.Model;

/// <summary>
/// Physical snowpack bearing support, boot sinkage, and Richmond et al. (2019) / Pandolf (1976)
/// locomotion terrain resistance evaluated at a terrain point.
/// </summary>
public readonly record struct SnowSupportSample(
    Meter SnowDepthMeters,
    PressureKpa CompressiveStrengthKpa,
    Meter BootSinkageMeters,
    TerrainMultiplier PandolfTerrainMultiplier,
    Fraction WeakZoneFrac);

/// <summary>
/// Snowpack physical constants and redistribution helpers grounded in primary alpine snow hydrology
/// and blowing-snow literature:
/// - Perla (1978, J. Glaciol.) &amp; McClung &amp; Schaerer (2006, The Avalanche Handbook): 32° angle of repose
/// - Wiscombe &amp; Warren (1980, JAS) &amp; Warren (1982, Rev. Geophys.): visible-band optical snow thickness
/// - Losleben (1990) &amp; Erickson et al. (2005): Niwot Ridge winter-spring prevailing WNW wind climatology
/// - Liston &amp; Sturm (1998, SnowTran-3D), Winstral et al. (2002), Liston &amp; Elder (2006), &amp; Cionco (1978)
/// - Tabler (1975, 2003), Pomeroy &amp; Gray (1995), &amp; Beyers et al. (2004): bluff-body &amp; porous-barrier drift/scour
/// - Hedstrom &amp; Pomeroy (1998), Pomeroy et al. (1998), Molotch et al. (2007), Sturm (1992), &amp; Musselman et al. (2008): conifer canopy snow interception &amp; sublimation
/// - Sicart et al. (2004) &amp; Musselman et al. (2008): dark-trunk radiative spring melt collars
/// - Colbeck (1982) &amp; Sturm et al. (1997): depth-hoar vapor gradient weakening around rocks and sub-snow voids
/// - Mellor (1975), Shapiro et al. (1997), Sturm et al. (2010), Pandolf, Haisman &amp; Goldman (1976), Richmond et al. (2015, 2019, Applied Ergonomics 74:48–54), &amp; U.S. Army ATP 3-90.97: snow strength, boot sinkage, locomotion cost, and deep-snow speed limits
/// </summary>
public static class SnowpackPhysics
{
    /// <summary>
    /// Tangent of the settled alpine snowpack angle of repose, tan(32°) ≈ 0.62486935
    /// (Perla 1978, J. Glaciol.; McClung &amp; Schaerer 2006).
    /// </summary>
    public static readonly Fraction SnowAngleOfReposeTanFrac = Fraction.Of(0.62486935);

    /// <summary>
    /// Minimum open liquid water depth (0.005 m) that melts falling snow to zero depth [D].
    /// </summary>
    public static readonly Meter OpenWaterSnowMeltDepthMeters = Meter.Create(0.005);

    /// <summary>
    /// Depth-proportional thermal and viscous-creep shoulder rounding fraction [D]
    /// (McClung &amp; Schaerer 2006).
    /// </summary>
    public static readonly Fraction SnowCreepShoulderFrac = Fraction.Of(0.35);

    /// <summary>
    /// Minimum visible-wavelength snow thickness (0.008 m) where bare substrate begins showing
    /// through patchy snow (Wiscombe &amp; Warren 1980, JAS; Warren 1982, Rev. Geophys.).
    /// </summary>
    public static readonly Meter SnowOpticalMinDepthMeters = Meter.Create(0.008);

    /// <summary>
    /// Visible-wavelength semi-infinite optical saturation depth of snow (0.045 m)
    /// (Wiscombe &amp; Warren 1980, JAS; Warren 1982, Rev. Geophys.).
    /// </summary>
    public static readonly Meter SnowOpticalOpaqueDepthMeters = Meter.Create(0.045);

    /// <summary>
    /// East (+X) unit component of Colorado Front Range winter-spring prevailing blowing-snow wind
    /// (from WNW 290° toward ESE 110° in +X East / +Z South coordinates; Losleben 1990; Erickson et al. 2005).
    /// </summary>
    public static readonly Fraction PrevailingWinterWindDirXFrac = Fraction.Of(0.93969262);

    /// <summary>
    /// South (+Z) unit component of Colorado Front Range winter-spring prevailing blowing-snow wind
    /// (from WNW 290° toward ESE 110° in +X East / +Z South coordinates; Losleben 1990; Erickson et al. 2005).
    /// </summary>
    public static readonly Fraction PrevailingWinterWindDirZFrac = Fraction.Of(0.34202014);

    /// <summary>
    /// Representative Niwot Ridge alpine winter blowing-snow event wind speed (9.5 m/s),
    /// well above the ~5 m/s snow saltation threshold (Liston &amp; Sturm 1998; Erickson et al. 2005).
    /// </summary>
    public static readonly SpeedMps PrevailingWinterBlowingWindSpeedMps = SpeedMps.Mps(Fraction.Of(9.5));

    // [D] Numerical & physical discretization constants
    private static readonly Meter MinCreepShoulderMeters = Meter.Create(0.06); // [D]
    private static readonly Meter MinObstacleDimensionMeters = Meter.Create(0.02); // [D]
    private static readonly Meter MinEffectiveObstacleSpanMeters = Meter.Create(0.20); // [D]
    private static readonly Fraction SolidPorosityBlendLow = Fraction.Of(0.10); // [D] Tabler (2003) solid-to-porous transition
    private static readonly Fraction SolidPorosityBlendHigh = Fraction.Of(0.35); // [D]
    private static readonly Meter MaxObstacleWakeHeightMeters = Meter.Create(2.5); // [D]
    private static readonly Meter MaxObstacleWakeReachMeters = Meter.Create(16.0); // [D] equilibrium bluff/barrier lee wake reach cap (Tabler 2003)
    private static readonly Fraction CanopySublimationFrac = Fraction.Of(0.35); // Molotch et al. (2007) Niwot Ridge
    private static readonly Fraction CanopyUnloadFrac = Fraction.One - CanopySublimationFrac; // 0.65
    private static readonly Fraction CanopyPitInnerFlatFrac = Fraction.Of(0.15); // [D]
    private static readonly Fraction CanopyPitDiskMeanWeight =
        CanopyPitInnerFlatFrac + Fraction.Of(0.30) * (Fraction.One - CanopyPitInnerFlatFrac) * (Fraction.One - CanopyPitInnerFlatFrac); // 0.36675 exact disk integral
    private static readonly Fraction DripAnnulusInnerMult = Fraction.Of(0.85); // [D]
    private static readonly Fraction DripAnnulusOuterMult = Fraction.Of(1.65); // [D]
    private static readonly Fraction DripAnnulusAreaRatio =
        Fraction.One / (DripAnnulusOuterMult * DripAnnulusOuterMult - DripAnnulusInnerMult * DripAnnulusInnerMult); // 0.50 exact
    private static readonly Fraction DripBermAnnulusMeanWeight = Fraction.Of(0.50); // Exact area-weighted integral of sin^2(pi*t) over [0.85, 1.65]
    private static readonly Fraction HikingBootSoleAreaM2 = Fraction.Of(0.025); // Richmond et al. (2015)
    private static readonly Fraction GravityMps2 = Fraction.Of(9.80665);
    private static readonly Meter MaxHipSinkageMeters = Meter.Create(1.10); // [D] physical human leg/hip sinkage ceiling (<= 110 cm)
    private static readonly Meter MinTrackSupportDepthMeters = Meter.Create(0.02); // [D]
    private static readonly DensityKgPerM3 MinSnowBulkDensityKgPerM3 = DensityKgPerM3.KgPerM3(Fraction.Of(85.0));
    private static readonly DensityKgPerM3 MaxSnowBulkDensityKgPerM3 = DensityKgPerM3.KgPerM3(Fraction.Of(597.5));
    private static readonly DensityKgPerM3 ReferenceSnowDensity100KgPerM3 = DensityKgPerM3.KgPerM3(Fraction.Of(100.0));
    private static readonly DensityKgPerM3 ReferenceSnowDensity350KgPerM3 = DensityKgPerM3.KgPerM3(Fraction.Of(350.0));
    private static readonly DensityKgPerM3 WindSlabMaxDensityBonusKgPerM3 = DensityKgPerM3.KgPerM3(Fraction.Of(85.0)); // [D]
    private static readonly PressureKpa MinEffectiveStrengthKpa = PressureKpa.Kpa(Fraction.Of(0.25)); // [D]
    private static readonly MassKg MinBodyMassKg = MassKg.Kg(Fraction.Of(20.0)); // [D]
    private static readonly MassKg DefaultBodyMassKg = MassKg.Kg(Fraction.Of(75.0)); // [D]
    private static readonly SpeedMps FirmCrustMaxSpeedMps = SpeedMps.Mps(Fraction.Of(5.3)); // [D]
    private static readonly SpeedMps DeepPostholeCrawlFloorMps = SpeedMps.Mps(Fraction.Of(0.12)); // [D]

    /// <summary>
    /// Computes snowpack depth tapering from zero at open water (<paramref name="distToOpenWaterMeters"/> = 0)
    /// up to <paramref name="fullSnowDepthMeters"/> along a 32° angle-of-repose bank profile with C1
    /// polynomial smooth-min creep rounding <c>k = min(d_full, max(0.06, 0.35 * d_full))</c> [D].
    /// </summary>
    public static Meter ComputeCreekReposeSnowDepthMeters(
        Meter fullSnowDepthMeters,
        Meter distToOpenWaterMeters)
    {
        if (!fullSnowDepthMeters.IsFinite() || !distToOpenWaterMeters.IsFinite()
            || fullSnowDepthMeters <= Meter.Zero || distToOpenWaterMeters <= Meter.Zero)
            return Meter.Zero;

        Meter dRepose = distToOpenWaterMeters * SnowAngleOfReposeTanFrac;
        Meter kCreep = Meter.Min(
            fullSnowDepthMeters,
            Meter.Max(MinCreepShoulderMeters, fullSnowDepthMeters * SnowCreepShoulderFrac));
        if (dRepose >= fullSnowDepthMeters + kCreep)
            return fullSnowDepthMeters;

        Fraction hRep = (Fraction.Of(0.5) + Fraction.Of(0.5) * ((dRepose - fullSnowDepthMeters) / kCreep)).Limit01();
        Meter depth = (dRepose + (fullSnowDepthMeters - dRepose) * hRep) - kCreep * hRep * (Fraction.One - hRep);
        return Meter.Max(Meter.Zero, depth);
    }

    /// <summary>
    /// Evaluates the topographic wind-drift snow accumulation multiplier via <see cref="RockiesWindField.SampleAtSynoptic"/>
    /// under prevailing winter blowing-snow climatology (Liston &amp; Sturm 1998 SnowTran-3D; Winstral et al. 2002 Sx;
    /// Liston &amp; Elder 2006 MicroMet; Cionco 1978 canopy wind attenuation; Losleben 1990; Erickson et al. 2005).
    /// </summary>
    public static Fraction ComputeTopographicDriftMultiplierFrac(
        TerrainField terrain,
        RockiesWeatherModel? weather,
        Meter xMeters,
        Meter zMeters,
        Fraction canopyShadeFrac)
    {
        if (terrain is null) throw new ArgumentNullException(nameof(terrain));

        Meter elevAsl = terrain.Geology.SampleEffectiveAslMeters(terrain.RawElevationAt(xMeters, zMeters));
        TempC airTempC = weather is not null
            ? weather.SampleAirTempC(elevAsl)
            : RockiesWeatherModel.ComputeWinterClimatologyAirTempC(elevAsl);

        LocalWindSample wind = RockiesWindField.SampleAtSynoptic(
            terrain,
            xMeters,
            zMeters,
            PrevailingWinterBlowingWindSpeedMps,
            PrevailingWinterWindDirXFrac,
            PrevailingWinterWindDirZFrac,
            canopyShadeFrac,
            airTempC);
        return wind.SnowDriftMultiplierFrac;
    }

    /// <summary>
    /// Evaluates bluff-body or porous-barrier snow redistribution around a single obstacle
    /// (Tabler 1975, 2003; Pomeroy &amp; Gray 1995; Beyers et al. 2004).
    /// Smoothly blends solid bluff and porous snow-fence profiles across porosity [0.10, 0.35] [D],
    /// bounds lee tails to &lt;= 16 m using effective obstacle height min(H, 2.5 m) [D], and tapers
    /// gain on very low obstacles so drifts cannot exceed physical obstacle scale.
    /// Returns a smooth multiplier (&lt; 1 in windward horseshoe scour, 1 outside influence, &gt; 1 in lee drift).
    /// </summary>
    public static Fraction EvaluateObstacleSnowRedistributionFrac(
        Meter queryXMeters,
        Meter queryZMeters,
        Meter obsXMeters,
        Meter obsZMeters,
        Meter obsWidthMeters,
        Meter obsLengthMeters,
        Meter obsHeightMeters,
        AngleRad obsYawRadians,
        Fraction obsPorosityFrac,
        Fraction windDirXFrac,
        Fraction windDirZFrac,
        Fraction canopyShelterFrac)
    {
        if (!obsWidthMeters.IsFinite() || !obsLengthMeters.IsFinite() || !obsHeightMeters.IsFinite()
            || obsWidthMeters <= MinObstacleDimensionMeters
            || obsLengthMeters <= MinObstacleDimensionMeters
            || obsHeightMeters <= MinObstacleDimensionMeters)
            return Fraction.One;

        if (!queryXMeters.IsFinite() || !queryZMeters.IsFinite()
            || !obsXMeters.IsFinite() || !obsZMeters.IsFinite())
            return Fraction.One;

        Fraction uX = windDirXFrac;
        Fraction uZ = windDirZFrac;
        Fraction windLen = (uX.IsFinite() && uZ.IsFinite())
            ? (uX * uX + uZ * uZ).Sqrt()
            : Fraction.Zero;
        if (windLen > Fraction.Of(1e-6))
        {
            uX /= windLen;
            uZ /= windLen;
        }
        else
        {
            uX = PrevailingWinterWindDirXFrac;
            uZ = PrevailingWinterWindDirZFrac;
        }
        Fraction lX = -uZ;
        Fraction lZ = uX;

        Meter dx = queryXMeters - obsXMeters;
        Meter dz = queryZMeters - obsZMeters;
        Meter along = dx * uX + dz * uZ;
        Meter cross = dx * lX + dz * lZ;
        Meter absCross = cross.Abs();

        // Local length axis = (+cos(yaw), -sin(yaw)), local width axis = (+sin(yaw), +cos(yaw)).
        Fraction cosYaw = obsYawRadians.Cos();
        Fraction sinYaw = obsYawRadians.Sin();
        Fraction axX = cosYaw;
        Fraction axZ = -sinYaw;
        Fraction azX = sinYaw;
        Fraction azZ = cosYaw;

        Meter projCrossL = obsLengthMeters * (axX * lX + axZ * lZ);
        Meter projCrossW = obsWidthMeters * (azX * lX + azZ * lZ);
        Meter wEff = Meter.Max(
            MinEffectiveObstacleSpanMeters,
            Meter.Meters((projCrossL.Meters() * projCrossL.Meters() + projCrossW.Meters() * projCrossW.Meters()).Sqrt()));

        Meter projAlongL = obsLengthMeters * (axX * uX + axZ * uZ);
        Meter projAlongW = obsWidthMeters * (azX * uX + azZ * uZ);
        Meter dEff = Meter.Max(
            MinEffectiveObstacleSpanMeters,
            Meter.Meters((projAlongL.Meters() * projAlongL.Meters() + projAlongW.Meters() * projAlongW.Meters()).Sqrt()));

        Fraction porosity = obsPorosityFrac.Limit01();
        Fraction shelter = canopyShelterFrac.Limit01();
        Fraction exposure = Fraction.One - Fraction.Of(0.80) * shelter;
        Meter hClamped = Meter.Min(obsHeightMeters, MaxObstacleWakeHeightMeters);
        Fraction hNorm = (hClamped / MaxObstacleWakeHeightMeters).Limit01();
        // Tabler (2003): an obstacle of height H cannot build an excess equilibrium drift taller than ~H [D].
        Fraction lowHeightScale = ModelMath.SmoothStep(Meter.Create(0.05), Meter.Create(0.85), hClamped);

        Fraction porousBlend = ModelMath.SmoothStep(SolidPorosityBlendLow, SolidPorosityBlendHigh, porosity);
        Fraction solidMult = porousBlend < Fraction.One
            ? EvaluateSolidObstacleMultiplier(along, cross, absCross, wEff, dEff, hClamped, hNorm, lowHeightScale, exposure)
            : Fraction.One;
        Fraction porousMult = porousBlend > Fraction.Zero
            ? EvaluatePorousObstacleMultiplier(along, cross, absCross, wEff, dEff, hClamped, hNorm, lowHeightScale, exposure, porosity)
            : Fraction.One;

        return ModelMath.Lerp(solidMult, porousMult, porousBlend);
    }

    /// <summary>
    /// Computes mass-conserving conifer canopy snow interception deficit and drip-line unloading berm gain
    /// directly from a history-grown <see cref="EcoTree"/> (zero bare double conversion).
    /// Non-evergreen deciduous trees (<see cref="PlantGuild.QuakingAspen"/>) and dead snags return zero.
    /// </summary>
    public static void ComputeEcoTreeCanopySnowFactors(
        in EcoTree tree,
        Meter distFromTrunkMeters,
        out Fraction interceptionDeficitFrac,
        out Fraction dripBermGainFrac)
    {
        if (tree.IsDead || tree.Guild is not (PlantGuild.SubalpineConifer or PlantGuild.MontanePine)
            || tree.HeightMeters <= MinObstacleDimensionMeters)
        {
            interceptionDeficitFrac = Fraction.Zero;
            dripBermGainFrac = Fraction.Zero;
            return;
        }

        Meter nominalCrown = tree.HeightMeters * Fraction.Of(0.21);
        Fraction crownScale = nominalCrown > MinObstacleDimensionMeters
            ? (tree.CrownRadiusMeters / nominalCrown).LimitTo(Fraction.Of(0.35), Fraction.Of(1.65))
            : Fraction.One;
        ComputeConiferCanopySnowFactors(
            tree.HeightMeters,
            crownScale,
            tree.DeadnessFrac,
            distFromTrunkMeters,
            out interceptionDeficitFrac,
            out dripBermGainFrac);
    }

    /// <summary>
    /// Computes mass-conserving conifer canopy snow interception deficit and drip-line unloading berm gain
    /// (Hedstrom &amp; Pomeroy 1998; Pomeroy et al. 1998; Molotch et al. 2007; Sturm 1992; Musselman et al. 2008).
    /// Dead snags (<paramref name="deadnessFrac"/> = 1) have zero winter foliage LAI and return zero deficit and zero berm.
    /// </summary>
    public static void ComputeConiferCanopySnowFactors(
        Meter treeHeightMeters,
        Fraction crownScaleFrac,
        Fraction deadnessFrac,
        Meter distFromTrunkMeters,
        out Fraction interceptionDeficitFrac,
        out Fraction dripBermGainFrac)
    {
        Fraction deadness = deadnessFrac.Limit01();
        Fraction liveFoliage = (Fraction.One - deadness).Limit01();
        if (!treeHeightMeters.IsFinite() || !crownScaleFrac.IsFinite() || !distFromTrunkMeters.IsFinite()
            || treeHeightMeters <= MinObstacleDimensionMeters
            || crownScaleFrac <= Fraction.Zero
            || distFromTrunkMeters < Meter.Zero
            || liveFoliage <= Fraction.Of(1e-6))
        {
            interceptionDeficitFrac = Fraction.Zero;
            dripBermGainFrac = Fraction.Zero;
            return;
        }

        // Winter evergreen LAI scales with living foliage, crown scale, and height maturity (<=1.5 m -> near 0; mature 14-22 m -> ~3.8-5.0) [D].
        Fraction hMaturity = ModelMath.SmoothStep(Meter.Create(1.0), Meter.Create(15.0), treeHeightMeters);
        Fraction crownLaiScale = crownScaleFrac.Max(Fraction.Zero).Sqrt().LimitTo(Fraction.Zero, Fraction.Of(1.35));
        Fraction laiWinter = Fraction.Of(4.4) * liveFoliage * hMaturity * crownLaiScale;

        // Beer-Lambert canopy interception efficiency (Pomeroy et al. 1998), gently attenuated on tall self-pruned trunks [D].
        Fraction cI = Fraction.One - (-Fraction.Of(0.42) * laiWinter).Exp();
        Fraction clearanceAtten = Fraction.One - Fraction.Of(0.18) * ModelMath.SmoothStep(Meter.Create(16.0), Meter.Create(28.0), treeHeightMeters);
        Fraction cIEff = cI * clearanceAtten;

        Meter crownRadius = (treeHeightMeters * Fraction.Of(0.21) * crownScaleFrac.Max(Fraction.Zero))
            .LimitTo(Meter.Create(0.75), Meter.Create(2.8));
        Fraction u = distFromTrunkMeters / crownRadius;

        Fraction deficit = Fraction.Zero;
        if (u < Fraction.One)
        {
            Fraction radialPit = Fraction.One - ModelMath.SmoothStep(CanopyPitInnerFlatFrac, Fraction.One, u);
            deficit = cIEff * radialPit;
        }

        // Mass-conserving bough unloading onto drip-line annulus [0.85 R_c, 1.65 R_c] (Molotch et al. 2007: f_subl = 0.35, f_unload = 0.65).
        Fraction berm = Fraction.Zero;
        if (u > DripAnnulusInnerMult && u < DripAnnulusOuterMult)
        {
            Fraction t = (u - DripAnnulusInnerMult) / (DripAnnulusOuterMult - DripAnnulusInnerMult);
            Fraction sinPiT = (Fraction.Pi * t).Sin();
            Fraction radialBerm = sinPiT * sinPiT;
            Fraction peakBerm = CanopyUnloadFrac * cIEff * DripAnnulusAreaRatio * (CanopyPitDiskMeanWeight / DripBermAnnulusMeanWeight);
            berm = peakBerm * radialBerm;
        }

        interceptionDeficitFrac = deficit.Limit01();
        dripBermGainFrac = berm.Max(Fraction.Zero);
    }

    /// <summary>
    /// Computes dark-trunk shortwave absorption and longwave radiative thaw collar fraction around any tree trunk
    /// (including dead snags and aspens) during spring melt (<paramref name="springMeltFrac"/> &gt; 0)
    /// across <c>[trunkR, trunkR + 0.65 m]</c> [D] (Sicart et al. 2004; Musselman et al. 2008).
    /// Returns zero in dry mid-winter (<paramref name="springMeltFrac"/> = 0).
    /// </summary>
    public static Fraction ComputeTrunkRadiativeMeltFrac(
        Meter trunkRadiusMeters,
        Meter distFromTrunkMeters,
        Fraction springMeltFrac)
    {
        Fraction melt = springMeltFrac.Limit01();
        if (melt <= Fraction.Of(1e-6) || !trunkRadiusMeters.IsFinite() || !distFromTrunkMeters.IsFinite()
            || distFromTrunkMeters < Meter.Zero)
            return Fraction.Zero;

        Meter effTrunkR = Meter.Max(Meter.Create(0.05), trunkRadiusMeters);
        Meter collarOuter = effTrunkR + Meter.Create(0.65); // [D]
        if (distFromTrunkMeters >= collarOuter)
            return Fraction.Zero;

        Fraction radial = distFromTrunkMeters <= effTrunkR
            ? Fraction.One
            : (Fraction.One - ModelMath.SmoothStep(effTrunkR, collarOuter, distFromTrunkMeters)).Pow(Fraction.Of(1.15));
        return (melt * radial).Limit01();
    }

    /// <summary>
    /// Evaluates mechanical snow-weakening fraction [0, 1] around a rotated obstacle footprint:
    /// depth-hoar thermal vapor gradients adjacent to conductive granite boulders/overhangs (~0.6-1.2 m)
    /// and bridged sub-snow air cavities next to deadfall logs (~0.5-0.9 m)
    /// (Colbeck 1982; Sturm et al. 1997; Sturm 1992; McClung &amp; Schaerer 2006),
    /// plus spring dark-object radiative thaw collars (Sicart et al. 2004).
    /// </summary>
    public static Fraction EvaluateObstacleSnowWeaknessFrac(
        Meter queryXMeters,
        Meter queryZMeters,
        Meter obsXMeters,
        Meter obsZMeters,
        Meter obsWidthMeters,
        Meter obsLengthMeters,
        Meter obsHeightMeters,
        AngleRad obsYawRadians,
        bool isRockOrLog,
        Fraction springMeltFrac)
    {
        if (!obsWidthMeters.IsFinite() || !obsLengthMeters.IsFinite() || !obsHeightMeters.IsFinite()
            || obsWidthMeters <= MinObstacleDimensionMeters
            || obsLengthMeters <= MinObstacleDimensionMeters
            || obsHeightMeters <= MinObstacleDimensionMeters)
            return Fraction.Zero;

        if (!queryXMeters.IsFinite() || !queryZMeters.IsFinite()
            || !obsXMeters.IsFinite() || !obsZMeters.IsFinite())
            return Fraction.Zero;

        Fraction melt = springMeltFrac.Limit01();
        if (!isRockOrLog && melt <= Fraction.Of(1e-6))
            return Fraction.Zero;

        // Project into obstacle local OBB frame: length axis (+cos(yaw), -sin(yaw)), width axis (+sin(yaw), +cos(yaw)).
        Fraction cosYaw = obsYawRadians.Cos();
        Fraction sinYaw = obsYawRadians.Sin();
        Meter dx = queryXMeters - obsXMeters;
        Meter dz = queryZMeters - obsZMeters;
        Meter localAlongL = dx * cosYaw + dz * (-sinYaw);
        Meter localAlongW = dx * sinYaw + dz * cosYaw;

        Meter exL = Meter.Max(Meter.Zero, localAlongL.Abs() - obsLengthMeters * Fraction.Of(0.5));
        Meter exW = Meter.Max(Meter.Zero, localAlongW.Abs() - obsWidthMeters * Fraction.Of(0.5));
        Meter surfaceDist = Meter.Meters((exL.Meters() * exL.Meters() + exW.Meters() * exW.Meters()).Sqrt());

        Fraction winterWeak = Fraction.Zero;
        if (isRockOrLog)
        {
            // Conductive rock depth-hoar reach ~0.65-1.15 m; bridged log sub-snow cavity reach ~0.65-0.85 m [D].
            Meter hScale = Meter.Min(obsHeightMeters, Meter.Create(2.2));
            Meter reach = Meter.Create(0.65) + hScale * Fraction.Of(0.22); // [D]
            if (surfaceDist < reach)
            {
                Fraction amp = (Fraction.Of(0.68) + Fraction.Of(0.12) * hScale.Meters()).LimitTo(Fraction.Of(0.68), Fraction.Of(0.90)); // [D]
                winterWeak = amp * (Fraction.One - ModelMath.SmoothStep(Meter.Zero, reach, surfaceDist));
            }
        }

        Fraction springWeak = Fraction.Zero;
        if (melt > Fraction.Of(1e-6))
        {
            Meter springReach = Meter.Create(0.72); // [D]
            if (surfaceDist < springReach)
                springWeak = (isRockOrLog ? Fraction.Of(0.65) : Fraction.Of(0.80))
                    * melt * (Fraction.One - ModelMath.SmoothStep(Meter.Zero, springReach, surfaceDist));
        }

        Fraction combined = Fraction.One - (Fraction.One - winterWeak) * (Fraction.One - springWeak);
        return combined.Limit01();
    }

    /// <summary>
    /// Evaluates unconfined snow compressive strength, boot sinkage, and Richmond, Potter, Looney &amp; Santee (2019,
    /// Applied Ergonomics 74:48–54) cubic snow terrain locomotion multiplier from snow depth, seasonal bulk density,
    /// wind-slab sintering, obstacle/depth-hoar weakening, spring melt softening, body mass, and carried load
    /// (Mellor 1975; Shapiro et al. 1997; Sturm et al. 2010; Pandolf, Haisman &amp; Goldman 1976; Richmond et al. 2015, 2019).
    /// </summary>
    public static SnowSupportSample EvaluateSnowSupport(
        Meter snowDepthMeters,
        DensityKgPerM3 snowBulkDensityKgPerM3,
        Fraction emergentDriftMultFrac,
        Fraction obstacleWeaknessFrac,
        Fraction springMeltFrac,
        MassKg bodyMassKg,
        LoadKg externalLoadKg)
    {
        Meter depth = (snowDepthMeters.IsFinite() && snowDepthMeters > Meter.Zero) ? snowDepthMeters : Meter.Zero;
        DensityKgPerM3 baseDensity = snowBulkDensityKgPerM3.LimitTo(MinSnowBulkDensityKgPerM3, MaxSnowBulkDensityKgPerM3);
        Fraction driftMult = emergentDriftMultFrac.IsFinite() ? emergentDriftMultFrac.Max(Fraction.Zero) : Fraction.One;

        // Sturm et al. (2010): wind-packed lee drifts sinter denser (+60..90 kg/m^3) than sheltered snow [D].
        DensityKgPerM3 windSlabBonus = driftMult > Fraction.One
            ? WindSlabMaxDensityBonusKgPerM3 * ModelMath.SmoothStep(Fraction.One, Fraction.Of(1.65), driftMult)
            : DensityKgPerM3.Zero;
        DensityKgPerM3 effDensity = (baseDensity + windSlabBonus).LimitTo(MinSnowBulkDensityKgPerM3, MaxSnowBulkDensityKgPerM3);

        // Mellor (1975) / Shapiro et al. (1997) unconfined compressive collapse strength (kPa):
        // ~2.9 kPa at 150 kg/m^3, ~37.5 kPa at 320 kg/m^3, ~94.8 kPa at 420 kg/m^3.
        PressureKpa sigmaC = PressureKpa.Kpa(
            Fraction.Of(0.72) * (effDensity / ReferenceSnowDensity100KgPerM3).Pow(Fraction.Of(3.40)));

        Fraction obsWeak = obstacleWeaknessFrac.IsFinite() ? obstacleWeaknessFrac.Limit01() : Fraction.Zero;
        Fraction melt = springMeltFrac.IsFinite() ? springMeltFrac.Limit01() : Fraction.Zero;

        // Wet isothermal spring melt softens intergranular bonds (~82% ambient weakening; Mellor 1975; Colbeck 1982;
        // Shapiro et al. 1997; McClung & Schaerer 2006) [D], combined with local depth-hoar/void collar.
        Fraction ambientMeltWeak = Fraction.Of(0.82) * melt; // [D]
        Fraction weakFrac = (Fraction.One - (Fraction.One - obsWeak) * (Fraction.One - ambientMeltWeak)).Limit01();
        PressureKpa sigmaEff = PressureKpa.Max(
            MinEffectiveStrengthKpa,
            sigmaC * (Fraction.One - Fraction.Of(0.90) * weakFrac)); // [D]

        if (depth < MinTrackSupportDepthMeters)
        {
            return new SnowSupportSample(
                SnowDepthMeters: depth,
                CompressiveStrengthKpa: sigmaEff,
                BootSinkageMeters: Meter.Zero,
                PandolfTerrainMultiplier: TerrainMultiplier.One,
                WeakZoneFrac: weakFrac);
        }

        MassKg bodyKg = bodyMassKg.IsFinite() ? MassKg.Max(MinBodyMassKg, bodyMassKg) : DefaultBodyMassKg;
        LoadKg loadKg = externalLoadKg.IsFinite() ? LoadKg.Max(LoadKg.Zero, externalLoadKg) : LoadKg.Zero;
        MassKg totalMassKg = bodyKg + loadKg;

        // Boot sole bearing pressure in kPa over 0.025 m^2 hiking boot sole area (Richmond et al. 2015).
        PressureKpa bootPressure = PressureKpa.Kpa(
            (totalMassKg.Kg() * GravityMps2) / (HikingBootSoleAreaM2 * Fraction.Of(1000.0)));
        Fraction stressRatio = bootPressure / sigmaEff;

        // Minimal crust indentation (~1-4 cm) when sigma_eff >= 2.5 * p_boot (stressRatio <= 0.40);
        // smooth brittle/plastic grain-bond collapse into post-holing up to min(depthM, 1.10 m) as stressRatio > 1.0 [D].
        Meter maxSinkage = Meter.Min(depth, MaxHipSinkageMeters);
        Meter crustIndent = Meter.Min(
            maxSinkage,
            Meter.Create(0.01) + Meter.Create(0.03) * (stressRatio / Fraction.Of(0.40)).Min(Fraction.One));
        Fraction collapseFrac = ModelMath.SmoothStep(Fraction.Of(0.40), Fraction.Of(1.65), stressRatio); // [D]
        Meter sinkage = (crustIndent + (maxSinkage - crustIndent) * collapseFrac).LimitTo(Meter.Zero, maxSinkage);

        TerrainMultiplier terrainMult = ComputeSnowTerrainMultiplier(sinkage);

        return new SnowSupportSample(
            SnowDepthMeters: depth,
            CompressiveStrengthKpa: sigmaEff,
            BootSinkageMeters: sinkage,
            PandolfTerrainMultiplier: terrainMult,
            WeakZoneFrac: weakFrac);
    }

    /// <summary>
    /// Computes the Richmond, Potter, Looney &amp; Santee (2019, Applied Ergonomics 74:48–54) cubic snow
    /// locomotion terrain coefficient <c>eta(z_cm) = 1.2604 + 0.1072 z_cm + 0.0001 z_cm^2 + 0.0005 z_cm^3</c>
    /// from boot sinkage <paramref name="bootSinkageMeters"/> (clamped to human hip sinkage &lt;= 1.10 m [D]).
    /// </summary>
    public static TerrainMultiplier ComputeSnowTerrainMultiplier(Meter bootSinkageMeters)
    {
        Fraction zCm = bootSinkageMeters.IsFinite()
            ? (bootSinkageMeters.Meters() * Fraction.Of(100.0)).LimitTo(Fraction.Zero, MaxHipSinkageMeters.Meters() * Fraction.Of(100.0))
            : Fraction.Zero;
        Fraction eta = Fraction.Of(1.2604)
            + Fraction.Of(0.1072) * zCm
            + Fraction.Of(0.0001) * zCm * zCm
            + Fraction.Of(0.0005) * zCm * zCm * zCm;
        return TerrainMultiplier.Fraction(eta);
    }

    /// <summary>
    /// Computes the kinematic step-cycle leg-extraction and stride-shortening ceiling speed in snow
    /// (Pandolf, Haisman &amp; Goldman 1976; Richmond et al. 2019; U.S. Army ATP 3-90.97) from boot sinkage
    /// <paramref name="bootSinkageMeters"/> and bulk snow density <paramref name="snowDensityKgPerM3"/>.
    /// Firm snow crust (&lt;= 0.02 m sinkage) permits unimpeded 5.30 m/s; deep postholing clamps to [0.12, 5.3] m/s [D].
    /// </summary>
    public static SpeedMps ComputeSnowKinematicMaxSpeedMps(
        Meter bootSinkageMeters,
        DensityKgPerM3 snowDensityKgPerM3)
    {
        if (!bootSinkageMeters.IsFinite() || bootSinkageMeters <= MinTrackSupportDepthMeters)
            return FirmCrustMaxSpeedMps;

        Meter zM = (bootSinkageMeters - MinTrackSupportDepthMeters).LimitTo(Meter.Zero, MaxHipSinkageMeters);
        Fraction z = zM.Meters();
        Fraction rhoScale = Fraction.Of(0.80)
            + Fraction.Of(0.20) * (snowDensityKgPerM3 / ReferenceSnowDensity350KgPerM3).LimitTo(Fraction.Of(0.25), Fraction.Of(1.70)); // [D]
        SpeedMps maxSpeed = FirmCrustMaxSpeedMps / (Fraction.One + Fraction.Of(14.5) * z * rhoScale + Fraction.Of(22.0) * z * z * rhoScale); // [D]
        return maxSpeed.LimitTo(DeepPostholeCrawlFloorMps, FirmCrustMaxSpeedMps);
    }

    /// <summary>
    /// Living conifer canopy interception tree-well bowl and bough-unloading drip berm multiplier
    /// (Sturm 1992, J. Glaciol.; Pomeroy &amp; Gray 1995; Musselman et al. 2008).
    /// Inputs should be pre-weighted by living foliage density <c>1 - 0.85 * deadness</c> [D].
    /// </summary>
    public static Fraction ComputeConiferTreeWellMultiplierFrac(
        Fraction trunkProxFrac,
        Fraction dripBermFrac)
    {
        Fraction trunkProx = trunkProxFrac.Limit01();
        Fraction dripBerm = dripBermFrac.Limit01();
        return (Fraction.One - Fraction.Of(0.86) * trunkProx + Fraction.Of(0.42) * dripBerm)
            .LimitTo(Fraction.Of(0.14), Fraction.Of(1.45));
    }

    private static Fraction EvaluateSolidObstacleMultiplier(
        Meter along,
        Meter cross,
        Meter absCross,
        Meter wEff,
        Meter dEff,
        Meter hClamped,
        Fraction hNorm,
        Fraction lowHeightScale,
        Fraction exposure)
    {
        // 1. Windward horseshoe vortex scour (Beyers et al. 2004; Tabler 2003).
        Meter scourMin = -hClamped * Fraction.Of(1.10) - dEff * Fraction.Of(0.50);
        Meter scourMax = dEff * Fraction.Of(0.35);
        Meter scourHalfW = wEff * Fraction.Of(0.50) + hClamped * Fraction.Of(0.55);
        Meter scourPeakAlong = -dEff * Fraction.Of(0.50) - hClamped * Fraction.Of(0.22);
        Fraction maxScourAmp = (Fraction.Of(0.45) + Fraction.Of(0.20) * hNorm) * exposure * lowHeightScale;
        Fraction scourDrop = EvaluateObstacleScourDrop(
            along, absCross, scourMin, scourMax, scourPeakAlong,
            wEff * Fraction.Of(0.30), scourHalfW, maxScourAmp);

        // 2. Downwind lee drift tail (Tabler 1975, 2003), bounded to <= 16 m.
        Meter leeStart = dEff * Fraction.Of(0.25);
        Meter leeEnd = Meter.Min(MaxObstacleWakeReachMeters, dEff * Fraction.Of(0.50) + hClamped * Fraction.Of(6.0));
        Meter minPeak = Meter.Min((leeStart + leeEnd) * Fraction.Of(0.5), leeStart + hClamped * Fraction.Of(0.15));
        Meter maxPeak = Meter.Max(minPeak, leeEnd - hClamped * Fraction.Of(0.25));
        Meter leePeakAlong = (dEff * Fraction.Of(0.35) + hClamped * Fraction.Of(1.25)).LimitTo(minPeak, maxPeak);
        Fraction maxLeeGain = (Fraction.Of(0.35) + Fraction.Of(0.50) * hNorm) * exposure * lowHeightScale;
        Fraction leeGain = EvaluateObstacleLeeDriftGain(
            along, cross, wEff, hClamped, leeStart, leeEnd, leePeakAlong,
            Fraction.Of(1.35), Fraction.Of(0.45), Fraction.Of(0.25), maxLeeGain);

        return (Fraction.One - scourDrop + leeGain).LimitTo(Fraction.Of(0.25), Fraction.Of(2.0));
    }

    private static Fraction EvaluatePorousObstacleMultiplier(
        Meter along,
        Meter cross,
        Meter absCross,
        Meter wEff,
        Meter dEff,
        Meter hClamped,
        Fraction hNorm,
        Fraction lowHeightScale,
        Fraction exposure,
        Fraction porosity)
    {
        // Porous snow-fence trapping (Tabler 2003): minimal windward scour, downwind drift inside & to ~4.5 H (<= 16 m).
        Fraction porosityEff = porosity <= Fraction.Of(0.65)
            ? Fraction.One
            : (Fraction.One - (porosity - Fraction.Of(0.65)) / Fraction.Of(0.35)).Limit01();
        if (porosityEff <= Fraction.Of(1e-4))
            return Fraction.One;

        Meter scourMin = -dEff * Fraction.Of(0.50) - hClamped * Fraction.Of(0.60);
        Meter scourHalfW = wEff * Fraction.Of(0.50) + hClamped * Fraction.Of(0.30);
        Meter scourPeak = -dEff * Fraction.Of(0.50) - hClamped * Fraction.Of(0.15);
        Fraction maxScourAmp = Fraction.Of(0.06) * exposure * porosityEff * lowHeightScale;
        Fraction scourDrop = EvaluateObstacleScourDrop(
            along, absCross, scourMin, Meter.Zero, scourPeak,
            wEff * Fraction.Of(0.25), scourHalfW, maxScourAmp);

        Meter driftStart = -dEff * Fraction.Of(0.35);
        Meter driftEnd = Meter.Min(
            MaxObstacleWakeReachMeters,
            Meter.Max(hClamped * Fraction.Of(4.5), dEff * Fraction.Of(0.35) + hClamped * Fraction.Of(4.0)));
        Meter driftPeak = (dEff * Fraction.Of(0.20) + hClamped).LimitTo(
            driftStart + hClamped * Fraction.Of(0.15),
            driftEnd - hClamped * Fraction.Of(0.25));
        Fraction maxGain = (Fraction.Of(0.25) + Fraction.Of(0.30) * hNorm) * exposure * porosityEff * lowHeightScale;
        Fraction driftGain = EvaluateObstacleLeeDriftGain(
            along, cross, wEff, hClamped, driftStart, driftEnd, driftPeak,
            Fraction.Of(1.25), Fraction.Of(0.38), Fraction.Of(0.20), maxGain);

        return (Fraction.One - scourDrop + driftGain).LimitTo(Fraction.Of(0.85), Fraction.Of(1.75));
    }

    private static Fraction EvaluateObstacleScourDrop(
        Meter along,
        Meter absCross,
        Meter scourMin,
        Meter scourMax,
        Meter scourPeakAlong,
        Meter latInnerW,
        Meter scourHalfW,
        Fraction maxScourAmp)
    {
        if (along <= scourMin || along >= scourMax || absCross >= scourHalfW)
            return Fraction.Zero;

        Fraction axialScour = along <= scourPeakAlong
            ? ModelMath.SmoothStep(scourMin, scourPeakAlong, along)
            : Fraction.One - ModelMath.SmoothStep(scourPeakAlong, scourMax, along);
        Fraction latScour = Fraction.One - ModelMath.SmoothStep(latInnerW, scourHalfW, absCross);
        return maxScourAmp * axialScour * latScour;
    }

    private static Fraction EvaluateObstacleLeeDriftGain(
        Meter along,
        Meter cross,
        Meter wEff,
        Meter hClamped,
        Meter leeStart,
        Meter leeEnd,
        Meter leePeakAlong,
        Fraction decayExp,
        Fraction latGrowthWeight,
        Fraction latAlongSlope,
        Fraction maxLeeGain)
    {
        if (along <= leeStart || along >= leeEnd)
            return Fraction.Zero;

        Fraction axialLee;
        if (along <= leePeakAlong)
        {
            axialLee = ModelMath.SmoothStep(leeStart, leePeakAlong, along);
        }
        else
        {
            Fraction tDecay = (along - leePeakAlong) / (leeEnd - leePeakAlong);
            axialLee = (Fraction.One - ModelMath.SmoothStep(Fraction.Zero, Fraction.One, tDecay)).Pow(decayExp);
        }

        Meter sigmaLat = Meter.Max(
            Meter.Create(0.15),
            wEff * Fraction.Of(0.50)
                + hClamped * latGrowthWeight * (Fraction.One + latAlongSlope * (Meter.Max(Meter.Zero, along) / Meter.Max(Meter.Create(0.25), hClamped))));
        Fraction latRatio = cross / sigmaLat;
        Fraction latLee = (-Fraction.Of(0.5) * latRatio * latRatio).Exp();
        return maxLeeGain * axialLee * latLee;
    }
}
