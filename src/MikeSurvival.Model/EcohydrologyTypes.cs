using System;
using System.Runtime.CompilerServices;

namespace MikeSurvival.Model;

/// <summary>
/// Six Colorado Front Range functional plant guilds spanning montane-to-alpine elevation
/// and moisture gradients (Peet 1981; Barry 1973; design/ecohydrology-design.md §1).
/// </summary>
public enum PlantGuild : byte
{
    /// <summary>Picea engelmannii / Abies lasiocarpa (Engelmann spruce / subalpine fir).</summary>
    SubalpineConifer = 0,

    /// <summary>Pinus contorta / ponderosa / flexilis (lodgepole / ponderosa / limber pine).</summary>
    MontanePine = 1,

    /// <summary>Populus tremuloides (Colorado quaking aspen).</summary>
    QuakingAspen = 2,

    /// <summary>Salix planifolia / Alnus incana (riparian willow / thinleaf alder).</summary>
    RiparianShrub = 3,

    /// <summary>Artemisia tridentata / Ribes cereum / Juniperus communis (dry upland shrub).</summary>
    DryShrub = 4,

    /// <summary>Festuca / Deschampsia / Kobresia / alpine wildflowers (continuous herbaceous pool).</summary>
    MeadowGrass = 5,

    /// <summary>Total number of functional plant guilds.</summary>
    Count = 6,
}

/// <summary>Origin of a fallen log record.</summary>
public enum EcoFallenLogSource : byte
{
    /// <summary>Standing dead snag toppled after exceeding its snag lifetime or Gardiner wind threshold.</summary>
    SnagFall = 0,

    /// <summary>Live tree uprooted by storm windthrow exceeding Gardiner (2000) critical speed.</summary>
    Windthrow = 1,

    /// <summary>Live tree felled directly by the player.</summary>
    PlayerFelled = 2,

    /// <summary>Live tree or standing dead snag shattered/felled by a convective cloud-to-ground lightning strike.</summary>
    LightningStrike = 3,
}

/// <summary>
/// Fixed 6-slot value container indexed by <see cref="PlantGuild"/> without heap allocations.
/// </summary>
public readonly struct EcoGuildSlots<T> : IEquatable<EcoGuildSlots<T>>
    where T : struct, IEquatable<T>
{
    public readonly T G0;
    public readonly T G1;
    public readonly T G2;
    public readonly T G3;
    public readonly T G4;
    public readonly T G5;

    public EcoGuildSlots(T g0, T g1, T g2, T g3, T g4, T g5)
    {
        G0 = g0;
        G1 = g1;
        G2 = g2;
        G3 = g3;
        G4 = g4;
        G5 = g5;
    }

    public T this[int guildIndex]
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => guildIndex switch
        {
            0 => G0,
            1 => G1,
            2 => G2,
            3 => G3,
            4 => G4,
            5 => G5,
            _ => throw new ArgumentOutOfRangeException(nameof(guildIndex)),
        };
    }

    public T this[PlantGuild guild]
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => this[(int)guild];
    }

    public static EcoGuildSlots<T> FromArray(T[] values)
    {
        if (values is null || values.Length < (int)PlantGuild.Count)
            throw new ArgumentException("Expected at least 6 guild entries.", nameof(values));
        return new EcoGuildSlots<T>(values[0], values[1], values[2], values[3], values[4], values[5]);
    }

    public bool Equals(EcoGuildSlots<T> other) =>
        G0.Equals(other.G0) &&
        G1.Equals(other.G1) &&
        G2.Equals(other.G2) &&
        G3.Equals(other.G3) &&
        G4.Equals(other.G4) &&
        G5.Equals(other.G5);

    public override bool Equals(object? obj) => obj is EcoGuildSlots<T> other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(G0, G1, G2, G3, G4, G5);
}

/// <summary>
/// Individual tree, sapling, or standing dead snag owned by a Tier-1 L3 (54 m) Unified Cell
/// (canonical <see cref="StableId"/>-sorted).
/// </summary>
public struct EcoTree : IEquatable<EcoTree>
{
    private static readonly Fraction Inv255 = Fraction.One / Fraction.Of(255);
    private static readonly AngleRad YawStepRad = AngleRad.TwoPi / Fraction.Of(256);

    public ulong StableId;
    public Meter XMeters;
    public Meter ZMeters;
    public Meter DbhMeters;
    public Meter HeightMeters;
    public Meter CrownRadiusMeters;
    public AreaM2 LeafAreaM2;
    public MassKg WoodyBiomassKg;
    public WorldYears AgeYears;
    public WorldYears YearsSinceDeath;
    public PlantGuild Guild;
    public byte DeadnessByte;
    public byte LeanByte;
    public byte YawByte;
    /// <summary>Bit 0 = lightning-scarred spiral bark/char streak.</summary>
    public byte DamageFlags;

    public readonly bool IsDead => DeadnessByte == 255;
    public readonly bool IsSnag => IsDead;
    public readonly bool IsLightningScarred => (DamageFlags & 1) != 0;
    public readonly Fraction DeadnessFrac => Fraction.Of(DeadnessByte) * Inv255;
    public readonly Fraction LeanFrac => Fraction.Of(LeanByte) * Inv255;
    public readonly AngleRad YawRad => YawStepRad * Fraction.Of(YawByte);

    /// <summary>Bit-exact equality across all fields using exact IEEE-754 Fraction comparisons.</summary>
    public readonly bool Equals(EcoTree other) =>
        StableId == other.StableId &&
        XMeters.Meters() == other.XMeters.Meters() &&
        ZMeters.Meters() == other.ZMeters.Meters() &&
        DbhMeters.Meters() == other.DbhMeters.Meters() &&
        HeightMeters.Meters() == other.HeightMeters.Meters() &&
        CrownRadiusMeters.Meters() == other.CrownRadiusMeters.Meters() &&
        LeafAreaM2.SquareMeters() == other.LeafAreaM2.SquareMeters() &&
        WoodyBiomassKg.Kg() == other.WoodyBiomassKg.Kg() &&
        AgeYears.Years() == other.AgeYears.Years() &&
        YearsSinceDeath.Years() == other.YearsSinceDeath.Years() &&
        Guild == other.Guild &&
        DeadnessByte == other.DeadnessByte &&
        LeanByte == other.LeanByte &&
        YawByte == other.YawByte &&
        DamageFlags == other.DamageFlags;

    public override readonly bool Equals(object? obj) => obj is EcoTree other && Equals(other);

    public override readonly int GetHashCode() => StableId.GetHashCode();
}

/// <summary>Individual woody shrub patch (<see cref="PlantGuild.RiparianShrub"/> or <see cref="PlantGuild.DryShrub"/>).</summary>
public struct EcoShrubPatch : IEquatable<EcoShrubPatch>
{
    private static readonly Fraction Inv255 = Fraction.One / Fraction.Of(255);

    public ulong StableId;
    public Meter XMeters;
    public Meter ZMeters;
    public Meter CrownRadiusMeters;
    public Meter HeightMeters;
    public AreaM2 LeafAreaM2;
    public WorldYears AgeYears;
    public PlantGuild Guild;
    public byte DeadnessByte;

    public readonly bool IsDead => DeadnessByte == 255;
    public readonly bool IsSnag => IsDead;
    public readonly Fraction DeadnessFrac => Fraction.Of(DeadnessByte) * Inv255;

    public readonly bool Equals(EcoShrubPatch other) =>
        StableId == other.StableId &&
        XMeters.Meters() == other.XMeters.Meters() &&
        ZMeters.Meters() == other.ZMeters.Meters() &&
        CrownRadiusMeters.Meters() == other.CrownRadiusMeters.Meters() &&
        HeightMeters.Meters() == other.HeightMeters.Meters() &&
        LeafAreaM2.SquareMeters() == other.LeafAreaM2.SquareMeters() &&
        AgeYears.Years() == other.AgeYears.Years() &&
        Guild == other.Guild &&
        DeadnessByte == other.DeadnessByte;

    public override readonly bool Equals(object? obj) => obj is EcoShrubPatch other && Equals(other);

    public override readonly int GetHashCode() => StableId.GetHashCode();
}

/// <summary>Individual full-length fallen tree/log record (toppled snag, windthrow, or player-felled), committed by the cell owning its trunk base.</summary>
public struct EcoFallenLog : IEquatable<EcoFallenLog>
{
    private static readonly Fraction Inv255 = Fraction.One / Fraction.Of(255);
    private static readonly Fraction Scale255 = Fraction.Of(255.0);
    private static readonly Fraction Half = Fraction.Of(0.5);

    public ulong StableId;
    public ulong SourceTreeStableId;
    public Meter XMeters;
    public Meter ZMeters;
    public Meter LengthMeters;
    public Meter RadiusMeters;
    public AngleRad FallYawRad;
    public MassKg DryFuelKg;
    public MassKg DampFuelKg;
    /// <summary>Continuous Harmon (1986) decay fraction in [0, 1] advancing identically across 5-yr spin-up and live daily ticks.</summary>
    public Fraction DecayFrac;
    /// <summary>Wood moisture fraction in [0, 1] (fresh green Windthrow/LightningStrike ~0.55-0.62 seasoning over months; SnagFall starts dry ~0.18-0.22).</summary>
    public Fraction WoodMoistureFrac;
    public PlantGuild Guild;
    public byte DampFracByte;
    public EcoFallenLogSource Source;
    /// <summary>Bit 0 = lightning-scarred / charred bark &amp; splintered heartwood.</summary>
    public byte DamageFlags;

    public readonly byte DecayByte => (byte)Math.Clamp((DecayFrac * Scale255 + Half).FloorToInt(), 0, 255);
    public readonly Fraction DampFrac => Fraction.Of(DampFracByte) * Inv255;
    public readonly EcoFallenLogSource FallCause => Source;
    public readonly bool IsLightningScarred => (DamageFlags & 1) != 0;
    public readonly bool IsCharred => IsLightningScarred;

    public readonly bool Equals(EcoFallenLog other) =>
        StableId == other.StableId &&
        SourceTreeStableId == other.SourceTreeStableId &&
        XMeters.Meters() == other.XMeters.Meters() &&
        ZMeters.Meters() == other.ZMeters.Meters() &&
        LengthMeters.Meters() == other.LengthMeters.Meters() &&
        RadiusMeters.Meters() == other.RadiusMeters.Meters() &&
        FallYawRad.Radians() == other.FallYawRad.Radians() &&
        DryFuelKg.Kg() == other.DryFuelKg.Kg() &&
        DampFuelKg.Kg() == other.DampFuelKg.Kg() &&
        DecayFrac == other.DecayFrac &&
        WoodMoistureFrac == other.WoodMoistureFrac &&
        Guild == other.Guild &&
        DampFracByte == other.DampFracByte &&
        Source == other.Source &&
        DamageFlags == other.DamageFlags;

    public override readonly bool Equals(object? obj) => obj is EcoFallenLog other && Equals(other);

    public override readonly int GetHashCode() => StableId.GetHashCode();
}

/// <summary>
/// Cell-owned fallen stick or broken branch (fine woody debris; 0.4–1.8 m length, 0.015–0.055 m radius)
/// shed deterministically during 300 yr spin-up and live daily/storm ticks, evolving moisture via
/// Nelson (2000) / Fosberg (1970) 1–10 h dead-fuel dynamics and decaying via Harmon et al. (1986).
/// </summary>
public struct EcoStick : IEquatable<EcoStick>
{
    private static readonly Fraction Scale255 = Fraction.Of(255.0);
    private static readonly Fraction Half = Fraction.Of(0.5);

    public ulong StableId;
    public Meter XMeters;
    public Meter ZMeters;
    public AngleRad YawRad;
    public Meter LengthMeters;
    public Meter RadiusMeters;
    /// <summary>Continuous Harmon (1986) stick rot fraction in [0, 1].</summary>
    public Fraction DecayFrac;
    /// <summary>Dead-fuel moisture fraction in [0, 1] driven by rain, soil wetness, sun, RH, and wind.</summary>
    public Fraction WoodMoistureFrac;
    public MassKg DryFuelKg;
    public MassKg DampFuelKg;
    public PlantGuild Guild;

    public readonly byte DecayByte => (byte)Math.Clamp((DecayFrac * Scale255 + Half).FloorToInt(), 0, 255);

    public readonly bool Equals(EcoStick other) =>
        StableId == other.StableId &&
        XMeters.Meters() == other.XMeters.Meters() &&
        ZMeters.Meters() == other.ZMeters.Meters() &&
        YawRad.Radians() == other.YawRad.Radians() &&
        LengthMeters.Meters() == other.LengthMeters.Meters() &&
        RadiusMeters.Meters() == other.RadiusMeters.Meters() &&
        DecayFrac == other.DecayFrac &&
        WoodMoistureFrac == other.WoodMoistureFrac &&
        DryFuelKg.Kg() == other.DryFuelKg.Kg() &&
        DampFuelKg.Kg() == other.DampFuelKg.Kg() &&
        Guild == other.Guild;

    public override readonly bool Equals(object? obj) => obj is EcoStick other && Equals(other);

    public override readonly int GetHashCode() => StableId.GetHashCode();
}

/// <summary>Player-felled stump record tracking 4-year exponential root-cohesion decay and clonal aspen suckering.</summary>
public struct EcoStump : IEquatable<EcoStump>
{
    private static readonly Fraction Inv255 = Fraction.One / Fraction.Of(255);

    public ulong StableId;
    public ulong SourceTreeStableId;
    public WorldTimeSeconds FelledAtWorldTime;
    public Meter XMeters;
    public Meter ZMeters;
    public Meter DbhMeters;
    public PlantGuild Guild;
    public byte RootDecayByte;
    /// <summary>Bit 0 = jagged lightning-split stump vs clean-cut player-felled stump.</summary>
    public byte StumpFlags;

    public readonly Fraction RootDecayFrac => Fraction.Of(RootDecayByte) * Inv255;
    public readonly bool IsLightningSplit => (StumpFlags & 1) != 0;

    public readonly bool Equals(EcoStump other) =>
        StableId == other.StableId &&
        SourceTreeStableId == other.SourceTreeStableId &&
        FelledAtWorldTime.Seconds() == other.FelledAtWorldTime.Seconds() &&
        XMeters.Meters() == other.XMeters.Meters() &&
        ZMeters.Meters() == other.ZMeters.Meters() &&
        DbhMeters.Meters() == other.DbhMeters.Meters() &&
        Guild == other.Guild &&
        RootDecayByte == other.RootDecayByte &&
        StumpFlags == other.StumpFlags;

    public override readonly bool Equals(object? obj) => obj is EcoStump other && Equals(other);

    public override readonly int GetHashCode() => StableId.GetHashCode();
}

/// <summary>
/// Compacted distant-cell hydrology and far-ring impostor summary retained when a Tier-1 L3 (54 m)
/// cell is outside the active render horizon. Raw organism arrays are released and re-materialized
/// bit-identically from <c>worldSeed</c> on approach (design/ecohydrology-design.md §2, §5).
/// </summary>
public readonly struct EcoCompactedCellSummary : IEquatable<EcoCompactedCellSummary>
{
    public readonly EcoGuildSlots<LeafAreaIndex> GuildLai;
    public readonly EcoGuildSlots<Meter> GuildMeanHeight;
    public readonly EcoGuildSlots<Fraction> GuildPhenology;
    public readonly Meter CanopyLiquidWaterMeters;
    public readonly Meter CanopySnowSweMeters;
    public readonly BiomassKgPerM2 GrassLiveBiomass;
    public readonly BiomassKgPerM2 GrassCuredBiomass;
    public readonly Fraction GrassCuringFrac;
    public readonly PressureKpa RootCohesionKpa;
    public readonly Meter EffectiveRootDepthMeters;
    public readonly DegreeDaysC GrowingDegreeDays;
    public readonly DegreeDaysC ChillDays;
    public readonly WorldSeconds DaysSinceRain;
    public readonly StemsPerHectare ConiferStemsPerHa;
    public readonly StemsPerHectare AspenStemsPerHa;
    public readonly int CellFeatureRevision;
    public readonly WorldTimeSeconds LastUpdatedWorldTime;

    public EcoCompactedCellSummary(
        EcoGuildSlots<LeafAreaIndex> guildLai,
        EcoGuildSlots<Meter> guildMeanHeight,
        EcoGuildSlots<Fraction> guildPhenology,
        Meter canopyLiquidWaterMeters,
        Meter canopySnowSweMeters,
        BiomassKgPerM2 grassLiveBiomass,
        BiomassKgPerM2 grassCuredBiomass,
        Fraction grassCuringFrac,
        PressureKpa rootCohesionKpa,
        Meter effectiveRootDepthMeters,
        DegreeDaysC growingDegreeDays,
        DegreeDaysC chillDays,
        WorldSeconds daysSinceRain,
        StemsPerHectare coniferStemsPerHa,
        StemsPerHectare aspenStemsPerHa,
        int cellFeatureRevision,
        WorldTimeSeconds lastUpdatedWorldTime)
    {
        GuildLai = guildLai;
        GuildMeanHeight = guildMeanHeight;
        GuildPhenology = guildPhenology;
        CanopyLiquidWaterMeters = canopyLiquidWaterMeters;
        CanopySnowSweMeters = canopySnowSweMeters;
        GrassLiveBiomass = grassLiveBiomass;
        GrassCuredBiomass = grassCuredBiomass;
        GrassCuringFrac = grassCuringFrac;
        RootCohesionKpa = rootCohesionKpa;
        EffectiveRootDepthMeters = effectiveRootDepthMeters;
        GrowingDegreeDays = growingDegreeDays;
        ChillDays = chillDays;
        DaysSinceRain = daysSinceRain;
        ConiferStemsPerHa = coniferStemsPerHa;
        AspenStemsPerHa = aspenStemsPerHa;
        CellFeatureRevision = cellFeatureRevision;
        LastUpdatedWorldTime = lastUpdatedWorldTime;
    }

    public LeafAreaIndex ConiferLai => GuildLai[PlantGuild.SubalpineConifer] + GuildLai[PlantGuild.MontanePine];
    public LeafAreaIndex AspenLai => GuildLai[PlantGuild.QuakingAspen];
    public LeafAreaIndex GrassLai => GuildLai[PlantGuild.MeadowGrass];
    public Fraction PhenologyFrac => GuildPhenology[PlantGuild.QuakingAspen];
    public LeafAreaIndex TotalLiveLai =>
        GuildLai.G0 + GuildLai.G1 + GuildLai.G2 + GuildLai.G3 + GuildLai.G4 + GuildLai.G5;

    public bool Equals(EcoCompactedCellSummary other) =>
        GuildLai.Equals(other.GuildLai) &&
        GuildMeanHeight.Equals(other.GuildMeanHeight) &&
        GuildPhenology.Equals(other.GuildPhenology) &&
        CanopyLiquidWaterMeters.Meters() == other.CanopyLiquidWaterMeters.Meters() &&
        CanopySnowSweMeters.Meters() == other.CanopySnowSweMeters.Meters() &&
        GrassLiveBiomass.KgPerM2() == other.GrassLiveBiomass.KgPerM2() &&
        GrassCuredBiomass.KgPerM2() == other.GrassCuredBiomass.KgPerM2() &&
        GrassCuringFrac == other.GrassCuringFrac &&
        RootCohesionKpa.Kpa() == other.RootCohesionKpa.Kpa() &&
        EffectiveRootDepthMeters.Meters() == other.EffectiveRootDepthMeters.Meters() &&
        GrowingDegreeDays.DegreeDays() == other.GrowingDegreeDays.DegreeDays() &&
        ChillDays.DegreeDays() == other.ChillDays.DegreeDays() &&
        DaysSinceRain.Seconds() == other.DaysSinceRain.Seconds() &&
        ConiferStemsPerHa.PerHectare() == other.ConiferStemsPerHa.PerHectare() &&
        AspenStemsPerHa.PerHectare() == other.AspenStemsPerHa.PerHectare() &&
        CellFeatureRevision == other.CellFeatureRevision &&
        LastUpdatedWorldTime.Seconds() == other.LastUpdatedWorldTime.Seconds();

    public override bool Equals(object? obj) => obj is EcoCompactedCellSummary other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(CellFeatureRevision, LastUpdatedWorldTime, RootCohesionKpa);
}

/// <summary>Persisted player tree-felling stamp for bit-exact deterministic replay across backward day jumps.</summary>
public readonly record struct PlayerFellingStamp(
    WorldTimeSeconds WorldTime,
    ulong TreeStableId,
    AngleRad FallYawRad);

/// <summary>Persisted player stick-pickup stamp for bit-exact deterministic replay across backward day jumps.</summary>
public readonly record struct PlayerStickPickupStamp(
    WorldTimeSeconds WorldTime,
    ulong StickStableId);

/// <summary>Persisted live convective lightning strike stamp for bit-exact compaction/re-materialization and backward-jump reversibility.</summary>
public readonly record struct EcoLightningStrikeStamp(
    WorldTimeSeconds WorldTime,
    ulong StrikeHash,
    Fraction PeakCurrentKiloAmps);

/// <summary>
/// Deterministic convective cloud-to-ground lightning strike event emitted for live 3D bolt
/// rendering, acoustic speed-of-sound thunder delay, and cell-owned ecohydrology mutation
/// (López &amp; Holle 1986; Eriksson 1987; IEC 62305).
/// </summary>
public readonly struct EcoLightningStrikeEvent : IEquatable<EcoLightningStrikeEvent>
{
    // Exact ideal-gas dry-air acoustic constant: gamma * R / M = 1.40 * 8.3144626 / 0.0289647 = 401.874 m^2/(s^2*K)
    private static readonly Fraction IdealGasGammaRDivM = Fraction.Of(401.874);
    private static readonly Fraction KelvinOffset = Fraction.Of(273.15);
    private static readonly SpeedMps MinSpeedOfSoundMps = SpeedMps.Mps(Fraction.Of(280.0));
    private static readonly Meter ThunderRefDistanceMeters = Meter.Create(350.0);
    private static readonly Meter ThunderAbsorbScaleMeters = Meter.Create(2800.0);

    public readonly ulong StrikeId;
    public readonly WorldTimeSeconds WorldTime;
    public readonly int SubX;
    public readonly int SubZ;
    public readonly Meter WorldXMeters;
    public readonly Meter WorldZMeters;
    public readonly Meter StrikeHeightMeters;
    /// <summary>StableId of the struck tree or snag, or 0 for an open-ground strike.</summary>
    public readonly ulong HitTreeStableId;
    public readonly bool FelledTree;
    public readonly bool ScarredSnag;
    /// <summary>Peak lightning return-stroke current in kiloamperes (Berger et al. 1975 / Rakov &amp; Uman 2003 log-normal median ~30 kA).</summary>
    public readonly Fraction PeakCurrentKiloAmps;
    /// <summary>Normalized visual bolt flash brightness in [0.3, 1.0].</summary>
    public readonly Fraction FlashIntensityFrac;

    public EcoLightningStrikeEvent(
        ulong strikeId,
        WorldTimeSeconds worldTime,
        int subX,
        int subZ,
        Meter worldXMeters,
        Meter worldZMeters,
        Meter strikeHeightMeters,
        ulong hitTreeStableId,
        bool felledTree,
        bool scarredSnag,
        Fraction peakCurrentKiloAmps,
        Fraction flashIntensityFrac)
    {
        StrikeId = strikeId;
        WorldTime = worldTime;
        SubX = subX;
        SubZ = subZ;
        WorldXMeters = worldXMeters;
        WorldZMeters = worldZMeters;
        StrikeHeightMeters = Meter.Max(Meter.Zero, strikeHeightMeters);
        HitTreeStableId = hitTreeStableId;
        FelledTree = felledTree;
        ScarredSnag = scarredSnag;
        PeakCurrentKiloAmps = Fraction.Max(Fraction.Of(5.0), peakCurrentKiloAmps);
        FlashIntensityFrac = flashIntensityFrac.LimitTo(Fraction.Of(0.3), Fraction.One);
    }

    /// <summary>Exact ideal-gas speed of sound c_s = sqrt(gamma * R * T_K / M) in m/s.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SpeedMps SpeedOfSoundMps(TempC airTempC)
    {
        Fraction tempK = Fraction.Max(Fraction.Of(180.0), airTempC.Celsius() + KelvinOffset);
        return SpeedMps.Max(MinSpeedOfSoundMps, SpeedMps.Mps((IdealGasGammaRDivM * tempK).Sqrt()));
    }

    /// <summary>Exact acoustic thunder arrival delay (distance / c_s) in world seconds.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static WorldSeconds ComputeThunderDelay(Meter distanceMeters, TempC airTempC) =>
        Meter.Max(Meter.Zero, distanceMeters) / SpeedOfSoundMps(airTempC);

    /// <summary>Distance-attenuated thunder rumble amplitude in [0, 1] combining geometric spreading and atmospheric absorption.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction ComputeThunderAttenuationFrac(Meter distanceMeters)
    {
        Meter d = Meter.Max(Meter.Zero, distanceMeters);
        Fraction dNorm = d / ThunderRefDistanceMeters;
        Fraction geom = Fraction.One / (Fraction.One + dNorm * dNorm);
        Fraction absorb = (-(d / ThunderAbsorbScaleMeters)).Exp();
        return (geom * absorb).Limit01();
    }

    public bool Equals(EcoLightningStrikeEvent other) =>
        StrikeId == other.StrikeId &&
        WorldTime.Seconds() == other.WorldTime.Seconds() &&
        SubX == other.SubX &&
        SubZ == other.SubZ &&
        WorldXMeters.Meters() == other.WorldXMeters.Meters() &&
        WorldZMeters.Meters() == other.WorldZMeters.Meters() &&
        StrikeHeightMeters.Meters() == other.StrikeHeightMeters.Meters() &&
        HitTreeStableId == other.HitTreeStableId &&
        FelledTree == other.FelledTree &&
        ScarredSnag == other.ScarredSnag &&
        PeakCurrentKiloAmps == other.PeakCurrentKiloAmps &&
        FlashIntensityFrac == other.FlashIntensityFrac;

    public override bool Equals(object? obj) => obj is EcoLightningStrikeEvent other && Equals(other);

    public override int GetHashCode() => StrikeId.GetHashCode();
}

/// <summary>Immutable baseline snapshot frozen at <c>t_water_year_start</c> (Oct 1) immediately after 300 yr spin-up.</summary>
public sealed class EcoSpinupBaseline
{
    public EcoTree[] Trees { get; }
    public EcoShrubPatch[] Shrubs { get; }
    public EcoFallenLog[] FallenLogs { get; }
    public EcoStick[] Sticks { get; }
    public EcoStump[] Stumps { get; }
    public BiomassKgPerM2 GrassLiveBiomass { get; }
    public BiomassKgPerM2 GrassCuredBiomass { get; }
    public Fraction GrassCuringFrac { get; }
    public Fraction InitialSoilSaturationFrac { get; }
    public Meter RegolithDepthMeters { get; }
    public WorldTimeSeconds WaterYearStartWorldTime { get; }
    public EcoSiteCondition CoreSiteCondition { get; }

    public EcoSpinupBaseline(
        EcoTree[] trees,
        EcoShrubPatch[] shrubs,
        EcoFallenLog[] fallenLogs,
        BiomassKgPerM2 grassLiveBiomass,
        BiomassKgPerM2 grassCuredBiomass,
        Fraction grassCuringFrac,
        Fraction initialSoilSaturationFrac,
        Meter regolithDepthMeters,
        WorldTimeSeconds waterYearStartWorldTime,
        EcoSiteCondition coreSiteCondition,
        EcoStick[]? sticks = null,
        EcoStump[]? stumps = null)
    {
        Trees = trees ?? throw new ArgumentNullException(nameof(trees));
        Shrubs = shrubs ?? throw new ArgumentNullException(nameof(shrubs));
        FallenLogs = fallenLogs ?? throw new ArgumentNullException(nameof(fallenLogs));
        Sticks = sticks ?? Array.Empty<EcoStick>();
        Stumps = stumps ?? Array.Empty<EcoStump>();
        GrassLiveBiomass = grassLiveBiomass;
        GrassCuredBiomass = grassCuredBiomass;
        GrassCuringFrac = grassCuringFrac;
        InitialSoilSaturationFrac = initialSoilSaturationFrac;
        RegolithDepthMeters = regolithDepthMeters;
        WaterYearStartWorldTime = waterYearStartWorldTime;
        CoreSiteCondition = coreSiteCondition;
    }
}

/// <summary>
/// Discovery-order-invariant site physical properties sampled deterministically at (worldX, worldZ)
/// from Tier-1/Tier-2 topography, geology, and equilibrium D8 wetness.
/// </summary>
public readonly struct EcoSiteCondition
{
    private static readonly Fraction MinHorizonShade = Fraction.Of(0.2);
    private static readonly SpeedMps MinWindFloor = SpeedMps.Mps(Fraction.Of(0.25));

    public readonly Meter ElevationMeters;
    public readonly AngleRad SlopeRad;
    /// <summary>+1 = due North (-Z), -1 = due South (+Z), 0 = flat or E/W.</summary>
    public readonly Fraction AspectNorthCos;
    public readonly Fraction HorizonShadeFrac;
    public readonly Meter RegolithDepthMeters;
    public readonly Fraction EquilSoilSaturationFrac;
    public readonly SpeedMps MeanWindSpeedMps;
    public readonly SpeedMps GustWindSpeedMps;
    public readonly AngleRad PrevailingWindYawRad;
    public readonly bool IsFluvialChannel;
    public readonly Meter WaterTableDepthMeters;
    public readonly Meter WorldXMeters;
    public readonly Meter WorldZMeters;

    public Fraction SlopeFrac => SlopeRad.Tan();

    public EcoSiteCondition(
        Meter elevationMeters,
        AngleRad slopeRad,
        Fraction aspectNorthCos,
        Fraction horizonShadeFrac,
        Meter regolithDepthMeters,
        Fraction equilSoilSaturationFrac,
        SpeedMps meanWindSpeedMps,
        SpeedMps gustWindSpeedMps,
        AngleRad prevailingWindYawRad,
        bool isFluvialChannel = false,
        Meter worldXMeters = default,
        Meter worldZMeters = default)
    {
        ElevationMeters = elevationMeters;
        SlopeRad = slopeRad;
        AspectNorthCos = aspectNorthCos.LimitTo(-Fraction.One, Fraction.One);
        HorizonShadeFrac = horizonShadeFrac.LimitTo(MinHorizonShade, Fraction.One);
        RegolithDepthMeters = Meter.Max(Meter.Zero, regolithDepthMeters);
        EquilSoilSaturationFrac = equilSoilSaturationFrac.Limit01();
        MeanWindSpeedMps = SpeedMps.Max(MinWindFloor, meanWindSpeedMps);
        GustWindSpeedMps = SpeedMps.Max(MeanWindSpeedMps, gustWindSpeedMps);
        PrevailingWindYawRad = prevailingWindYawRad;
        IsFluvialChannel = isFluvialChannel;
        WorldXMeters = worldXMeters;
        WorldZMeters = worldZMeters;

        Fraction satAboveFc = ((EquilSoilSaturationFrac - EcohydrologySubCellState.SFc)
            / (Fraction.One - EcohydrologySubCellState.SFc)).Limit01();
        WaterTableDepthMeters = RegolithDepthMeters * (Fraction.One - satAboveFc);
    }

    public static EcoSiteCondition FromSlopeDegrees(
        Meter elevationMeters,
        Fraction slopeDegrees,
        Fraction aspectNorthCos,
        Fraction horizonShadeFrac,
        Meter regolithDepthMeters,
        Fraction equilSoilSaturationFrac,
        SpeedMps meanWindSpeedMps,
        SpeedMps gustWindSpeedMps,
        AngleRad? prevailingWindYawRad = null,
        bool isFluvialChannel = false) =>
        new EcoSiteCondition(
            elevationMeters,
            AngleRad.Degrees(slopeDegrees),
            aspectNorthCos,
            horizonShadeFrac,
            regolithDepthMeters,
            equilSoilSaturationFrac,
            meanWindSpeedMps,
            gustWindSpeedMps,
            prevailingWindYawRad ?? AngleRad.Radians(Fraction.Of(0.25)),
            isFluvialChannel);
}

/// <summary>Meteorological forcing for a single canonical ecohydrology tick (daily or sub-daily).</summary>
public readonly struct EcoMetTick
{
    public readonly int DayOfYear;
    public readonly TempC AirTempC;
    public readonly TempC DailyMinTempC;
    public readonly IrradianceWPerM2 SolarOpenWPerM2;
    public readonly Fraction RelativeHumidityFrac;
    public readonly PressureKpa VpdKpa;
    public readonly PressureKpa BarometricPressureKpa;
    public readonly SpeedMps OpenWindSpeedMps;
    public readonly AngleRad? WindYawRad;
    public readonly Meter RainDepthMeters;
    public readonly Meter SnowSweDepthMeters;
    public readonly WorldSeconds DurationSeconds;

    public EcoMetTick(
        int dayOfYear,
        TempC airTempC,
        TempC dailyMinTempC,
        IrradianceWPerM2 solarOpenWPerM2,
        Fraction relativeHumidityFrac,
        PressureKpa vpdKpa,
        PressureKpa barometricPressureKpa,
        SpeedMps openWindSpeedMps,
        Meter rainDepthMeters,
        Meter snowSweDepthMeters,
        WorldSeconds durationSeconds,
        AngleRad? windYawRad = null)
    {
        DayOfYear = dayOfYear;
        AirTempC = airTempC;
        DailyMinTempC = dailyMinTempC;
        SolarOpenWPerM2 = solarOpenWPerM2;
        RelativeHumidityFrac = relativeHumidityFrac.Limit01();
        VpdKpa = vpdKpa;
        BarometricPressureKpa = barometricPressureKpa;
        OpenWindSpeedMps = openWindSpeedMps;
        WindYawRad = windYawRad;
        RainDepthMeters = Meter.Max(Meter.Zero, rainDepthMeters);
        SnowSweDepthMeters = Meter.Max(Meter.Zero, snowSweDepthMeters);
        DurationSeconds = durationSeconds;
    }

    /// <summary>Adapts a <see cref="RockiesWeatherSample"/> from <see cref="RockiesWeatherModel.SampleAt"/> into an ecohydrology tick.</summary>
    public static EcoMetTick FromWeatherSample(
        in RockiesWeatherSample sample,
        int dayOfYear,
        TempC dailyMinTempC,
        Meter elevationAslMeters,
        WorldSeconds durationSeconds)
    {
        Fraction hours = durationSeconds.ToHours().Hours();
        Fraction mmToMeters = Fraction.Of(0.001);
        Meter rainM = Meter.Meters((sample.RainRateMmPerHour * hours * mmToMeters).Max(Fraction.Zero));
        Meter snowSweM = Meter.Meters((sample.SnowSweRateMmPerHour * hours * mmToMeters).Max(Fraction.Zero));
        Fraction rh = sample.RelativeHumidityFrac.Limit01();
        PressureKpa es = EcoClimatePhysics.SatVaporPressure(sample.AirTempC);
        PressureKpa vpd = es * (Fraction.One - rh);
        PressureKpa pressure = EcoClimatePhysics.BarometricPressure(elevationAslMeters);
        IrradianceWPerM2 solar = IrradianceWPerM2.WPerM2(sample.SolarRadiationWPerM2.Max(Fraction.Zero));
        return new EcoMetTick(
            dayOfYear,
            sample.AirTempC,
            dailyMinTempC,
            solar,
            rh,
            vpd,
            pressure,
            sample.WindSpeedMps,
            rainM,
            snowSweM,
            durationSeconds,
            AngleRad.Atan2(sample.SynopticWindDirZ,sample.SynopticWindDirX));
    }
}

/// <summary>
/// Delegate supplying deterministic meteorological forcing for an ecohydrology tick, allowing
/// <see cref="EcohydrologyField"/> to run on either <see cref="EcoClimatePhysics.SampleDeterministicTick"/>
/// or <see cref="RockiesWeatherModel.SampleAt(Meter, Meter, Meter, WorldTimeSeconds)"/>.
/// </summary>
public delegate EcoMetTick EcoMetTickSampler(
    ulong worldSeed,
    WorldTimeSeconds worldTime,
    WorldSeconds durationSeconds,
    in EcoSiteCondition site,
    bool drySummerSpell);

/// <summary>12-month climatological summary driving Regime 1b 5-year spin-up steps.</summary>
public readonly struct EcoAnnualClimateSummary
{
    public readonly TempC GrowingMeanTempC;
    public readonly DegreeDaysC AnnualGdd5;
    public readonly IrradianceWPerM2 GrowingSolarWPerM2;
    public readonly PressureKpa GrowingVpdKpa;
    public readonly Meter AnnualPrecipMeters;
    public readonly Fraction KrummholzHeightFactor;

    public EcoAnnualClimateSummary(
        TempC growingMeanTempC,
        DegreeDaysC annualGdd5,
        IrradianceWPerM2 growingSolarWPerM2,
        PressureKpa growingVpdKpa,
        Meter annualPrecipMeters,
        Fraction krummholzHeightFactor)
    {
        GrowingMeanTempC = growingMeanTempC;
        AnnualGdd5 = annualGdd5;
        GrowingSolarWPerM2 = growingSolarWPerM2;
        GrowingVpdKpa = growingVpdKpa;
        AnnualPrecipMeters = annualPrecipMeters;
        KrummholzHeightFactor = krummholzHeightFactor.Limit01();
    }
}

/// <summary>Cumulative water-mass and radiative-energy audit over a coupled ecohydrology run.</summary>
public struct EcoWaterEnergyAudit
{
    private static readonly Fraction TinyPrecipMetersFrac = Fraction.Of(1e-9);

    public Meter PrecipTotalMeters;
    public Meter CanopyEvapMeters;
    public Meter CanopySublMeters;
    public Meter TranspTotalMeters;
    public Meter BareSoilEvapMeters;
    public Meter SnowSublMeters;
    public Meter RunoffOutMeters;
    public Meter DrainageOutMeters;
    public IrradianceWPerM2 MaxRadiativeBalanceErrWPerM2;
    public Meter PeakGroundSweMeters;
    public Meter PeakSpringMeltRateMetersPerDay;
    public Fraction SumSummerSoilSatFrac;
    public int SummerDaysCount;
    public int SaplingsRecruited;
    public Meter InitialStorageMeters;
    public Meter FinalStorageMeters;

    public readonly Fraction MeanSummerSoilSatFrac =>
        SummerDaysCount > 0 ? SumSummerSoilSatFrac / Fraction.Of(SummerDaysCount) : Fraction.Zero;

    public readonly Fraction RelativeWaterMassError
    {
        get
        {
            if (PrecipTotalMeters.Meters() <= TinyPrecipMetersFrac)
                return Fraction.Zero;
            Meter dStorage = FinalStorageMeters - InitialStorageMeters;
            Meter netFlux = PrecipTotalMeters
                - CanopyEvapMeters
                - CanopySublMeters
                - TranspTotalMeters
                - BareSoilEvapMeters
                - SnowSublMeters
                - RunoffOutMeters
                - DrainageOutMeters;
            return (dStorage - netFlux).Abs() / PrecipTotalMeters;
        }
    }
}

/// <summary>
/// Read-only Tier-1 L3 (54 m) cell feature and ecohydrology coupling view returned by
/// <see cref="EcohydrologyField.GetCellFeatures(int, int)"/> for <c>IUnified2mHydrologySource</c>,
/// <c>DynamicWaterField</c>, <c>MicroShelterField</c>, <c>SnowpackPhysics</c>, and <c>TerrainStreamer3D</c>.
/// </summary>
public readonly struct EcoCellFeaturesView
{
    public readonly int SubX;
    public readonly int SubZ;
    public readonly int CellFeatureRevision;
    public readonly WorldTimeSeconds LastUpdatedWorldTime;
    public readonly bool IsMaterialized;
    public readonly ReadOnlyMemory<EcoTree> Trees;
    public readonly ReadOnlyMemory<EcoShrubPatch> Shrubs;
    public readonly ReadOnlyMemory<EcoFallenLog> FallenLogs;
    public readonly ReadOnlyMemory<EcoStick> Sticks;
    public readonly ReadOnlyMemory<EcoStump> Stumps;
    public readonly EcoGuildSlots<LeafAreaIndex> GuildLai;
    public readonly EcoGuildSlots<Fraction> GuildPhenology;
    public readonly LeafAreaIndex ConiferLai;
    public readonly LeafAreaIndex AspenLai;
    public readonly LeafAreaIndex GrassLai;
    public readonly LeafAreaIndex TotalLiveLai;
    public readonly LeafAreaIndex WoodyLiveLai;
    public readonly LeafAreaIndex ActiveTranspirationLai;
    public readonly Fraction PhenologyFrac;
    public readonly Fraction GrassCuringFrac;
    public readonly Fraction CanopyTransmittance;
    public readonly Fraction WoodyTransmittance;
    public readonly Fraction CanopyInterceptionFrac;
    public readonly Fraction SubCanopyWindAttenFrac;
    public readonly BiomassKgPerM2 GrassLiveBiomass;
    public readonly BiomassKgPerM2 GrassCuredBiomass;
    public readonly PressureKpa RootCohesionKpa;
    public readonly AngleRad EffectiveBankAngleRad;
    public readonly Meter EffectiveRootDepthMeters;
    public readonly WorldSeconds DaysSinceRain;

    public EcoCellFeaturesView(
        int subX,
        int subZ,
        int cellFeatureRevision,
        WorldTimeSeconds lastUpdatedWorldTime,
        bool isMaterialized,
        ReadOnlyMemory<EcoTree> trees,
        ReadOnlyMemory<EcoShrubPatch> shrubs,
        ReadOnlyMemory<EcoFallenLog> fallenLogs,
        ReadOnlyMemory<EcoStump> stumps,
        EcoGuildSlots<LeafAreaIndex> guildLai,
        EcoGuildSlots<Fraction> guildPhenology,
        LeafAreaIndex coniferLai,
        LeafAreaIndex aspenLai,
        LeafAreaIndex grassLai,
        LeafAreaIndex totalLiveLai,
        LeafAreaIndex woodyLiveLai,
        LeafAreaIndex activeTranspirationLai,
        Fraction phenologyFrac,
        Fraction grassCuringFrac,
        Fraction canopyTransmittance,
        Fraction woodyTransmittance,
        Fraction canopyInterceptionFrac,
        Fraction subCanopyWindAttenFrac,
        BiomassKgPerM2 grassLiveBiomass,
        BiomassKgPerM2 grassCuredBiomass,
        PressureKpa rootCohesionKpa,
        AngleRad effectiveBankAngleRad,
        Meter effectiveRootDepthMeters,
        WorldSeconds daysSinceRain,
        ReadOnlyMemory<EcoStick> sticks = default)
    {
        SubX = subX;
        SubZ = subZ;
        CellFeatureRevision = cellFeatureRevision;
        LastUpdatedWorldTime = lastUpdatedWorldTime;
        IsMaterialized = isMaterialized;
        Trees = trees;
        Shrubs = shrubs;
        FallenLogs = fallenLogs;
        Sticks = sticks;
        Stumps = stumps;
        GuildLai = guildLai;
        GuildPhenology = guildPhenology;
        ConiferLai = coniferLai;
        AspenLai = aspenLai;
        GrassLai = grassLai;
        TotalLiveLai = totalLiveLai;
        WoodyLiveLai = woodyLiveLai;
        ActiveTranspirationLai = activeTranspirationLai;
        PhenologyFrac = phenologyFrac;
        GrassCuringFrac = grassCuringFrac;
        CanopyTransmittance = canopyTransmittance;
        WoodyTransmittance = woodyTransmittance;
        CanopyInterceptionFrac = canopyInterceptionFrac;
        SubCanopyWindAttenFrac = subCanopyWindAttenFrac;
        GrassLiveBiomass = grassLiveBiomass;
        GrassCuredBiomass = grassCuredBiomass;
        RootCohesionKpa = rootCohesionKpa;
        EffectiveBankAngleRad = effectiveBankAngleRad;
        EffectiveRootDepthMeters = effectiveRootDepthMeters;
        DaysSinceRain = daysSinceRain;
    }
}

/// <summary>
/// Published Colorado Front Range guild ecophysiology parameters
/// (Peet 1981; Botkin et al. 1972; Pacala et al. 1996; Jenkins et al. 2003;
/// Kelliher et al. 1995; Hedstrom &amp; Pomeroy 1998; Wu et al. 1979).
/// </summary>
public readonly struct EcoGuildSpec
{
    private static readonly Meter BreastHeightMeters = Meter.Create(1.37);
    private static readonly Fraction Two = Fraction.Of(2.0);

    public readonly PlantGuild Guild;
    public readonly bool IsTree;
    public readonly bool IsShrub;
    public readonly bool IsEvergreen;
    public readonly bool IsShadeTolerant;

    // Light & canopy
    public readonly Fraction ExtinctionK;
    public readonly LeafAreaIndex MaxLaiCap;
    public readonly Fraction WinterBranchRatio;
    public readonly Meter SnowLoadBarSMeters;

    // Thermal (Running & Coughlan 1988 beta-bell + Korner 1998 GDD_5)
    public readonly TempC TMinC;
    public readonly TempC TOptC;
    public readonly TempC TMaxC;
    public readonly DegreeDaysC GddMin;
    public readonly DegreeDaysC GddOpt;

    // Soil moisture & hypoxia (Feddes 1978 / Naumburg 2005)
    public readonly Fraction SWp;
    public readonly Fraction SOpt;
    public readonly Fraction SAnox0;
    public readonly Fraction SAnox1;
    public readonly Meter MinSoilDepthMeters;
    public readonly Meter MaxRootDepthMeters;
    public readonly Fraction MaxSlopeFrac;

    // JABOWA / FORET allometry & growth
    public readonly Meter DMaxMeters;
    public readonly Meter HMaxMeters;
    public readonly Fraction GrowthGMetersPerYear;
    public readonly WorldYears AgeMaxYears;
    public readonly Fraction CrownC;
    public readonly Fraction CrownBeta;
    public readonly Fraction LeafAlpha;
    public readonly Fraction JenkinsB0;
    public readonly Fraction JenkinsB1;
    public readonly WorldYears SnagLifeMinYears;
    public readonly WorldYears SnagLifeMaxYears;
    public readonly WorldYears LogDecayRefTauYears;
    public readonly Fraction MinGermAl;
    public readonly Fraction CrowdingGamma;

    // Stomatal / Penman-Monteith (Jarvis 1976; Stewart 1988; Kelliher 1995)
    public readonly ConductanceMps GsMaxMps;
    public readonly IrradianceWPerM2 LightHalfI50WPerM2;
    public readonly Fraction VpdDecayKdPerKpa;

    // Root cohesion (Wu 1979; Pollen & Simon 2005)
    public readonly PressureKpa MaxRootCohesionKpa;
    public readonly LeafAreaIndex CohesionLaiHalf;

    public EcoGuildSpec(
        PlantGuild guild,
        bool isTree,
        bool isShrub,
        bool isEvergreen,
        bool isShadeTolerant,
        Fraction extinctionK,
        LeafAreaIndex maxLaiCap,
        Fraction winterBranchRatio,
        Meter snowLoadBarSMeters,
        TempC tMinC,
        TempC tOptC,
        TempC tMaxC,
        DegreeDaysC gddMin,
        DegreeDaysC gddOpt,
        Fraction sWp,
        Fraction sOpt,
        Fraction sAnox0,
        Fraction sAnox1,
        Meter minSoilDepthMeters,
        Meter maxRootDepthMeters,
        Fraction maxSlopeFrac,
        Meter dMaxMeters,
        Meter hMaxMeters,
        Fraction growthGMetersPerYear,
        WorldYears ageMaxYears,
        Fraction crownC,
        Fraction crownBeta,
        Fraction leafAlpha,
        Fraction jenkinsB0,
        Fraction jenkinsB1,
        WorldYears snagLifeMinYears,
        WorldYears snagLifeMaxYears,
        WorldYears logDecayRefTauYears,
        Fraction minGermAl,
        Fraction crowdingGamma,
        ConductanceMps gsMaxMps,
        IrradianceWPerM2 lightHalfI50WPerM2,
        Fraction vpdDecayKdPerKpa,
        PressureKpa maxRootCohesionKpa,
        LeafAreaIndex cohesionLaiHalf)
    {
        Guild = guild;
        IsTree = isTree;
        IsShrub = isShrub;
        IsEvergreen = isEvergreen;
        IsShadeTolerant = isShadeTolerant;
        ExtinctionK = extinctionK;
        MaxLaiCap = maxLaiCap;
        WinterBranchRatio = winterBranchRatio;
        SnowLoadBarSMeters = snowLoadBarSMeters;
        TMinC = tMinC;
        TOptC = tOptC;
        TMaxC = tMaxC;
        GddMin = gddMin;
        GddOpt = gddOpt;
        SWp = sWp;
        SOpt = sOpt;
        SAnox0 = sAnox0;
        SAnox1 = sAnox1;
        MinSoilDepthMeters = minSoilDepthMeters;
        MaxRootDepthMeters = maxRootDepthMeters;
        MaxSlopeFrac = maxSlopeFrac;
        DMaxMeters = dMaxMeters;
        HMaxMeters = hMaxMeters;
        GrowthGMetersPerYear = growthGMetersPerYear;
        AgeMaxYears = ageMaxYears;
        CrownC = crownC;
        CrownBeta = crownBeta;
        LeafAlpha = leafAlpha;
        JenkinsB0 = jenkinsB0;
        JenkinsB1 = jenkinsB1;
        SnagLifeMinYears = snagLifeMinYears;
        SnagLifeMaxYears = snagLifeMaxYears;
        LogDecayRefTauYears = logDecayRefTauYears;
        MinGermAl = minGermAl;
        CrowdingGamma = crowdingGamma;
        GsMaxMps = gsMaxMps;
        LightHalfI50WPerM2 = lightHalfI50WPerM2;
        VpdDecayKdPerKpa = vpdDecayKdPerKpa;
        MaxRootCohesionKpa = maxRootCohesionKpa;
        CohesionLaiHalf = cohesionLaiHalf;
    }

    /// <summary>Dimensionless JABOWA parabolic height coefficient b2 = 2 * (H_max - 1.37) / D_max.</summary>
    public Fraction B2 => Two * ((HMaxMeters - BreastHeightMeters) / DMaxMeters);

    /// <summary>JABOWA parabolic height coefficient b3 = (H_max - 1.37) / D_max^2 in m^-1 as Fraction.</summary>
    public Fraction B3 => (HMaxMeters - BreastHeightMeters).Meters() / (DMaxMeters.Meters() * DMaxMeters.Meters());
}

/// <summary>
/// Canonical Colorado Front Range guild table and pure ecophysiological response laws.
/// </summary>
public static class EcoGuildCatalog
{
    private static readonly Fraction Three = Fraction.Of(3.0);
    private static readonly Fraction Two = Fraction.Of(2.0);
    private static readonly Fraction ShadeTolMinAl = Fraction.Of(0.05);
    private static readonly Fraction ShadeTolRate = Fraction.Of(-4.64);
    private static readonly Fraction ShadeIntolMinAl = Fraction.Of(0.08);
    private static readonly Fraction ShadeIntolScale = Fraction.Of(2.24);
    private static readonly Fraction ShadeIntolRate = Fraction.Of(-1.136);
    private static readonly Meter OneCentimeter = Meter.Create(0.01);
    private static readonly Meter RipWtEdge0 = Meter.Create(0.55);
    private static readonly Meter RipWtEdge1 = Meter.Create(0.85);
    private static readonly Fraction RipWetEdge0 = Fraction.Of(0.48);
    private static readonly Fraction RipWetEdge1 = Fraction.Of(0.62);
    private static readonly Fraction RipHighEdge0 = Fraction.Of(0.60);
    private static readonly Fraction RipHighEdge1 = Fraction.Of(0.78);

    public static readonly EcoGuildSpec[] Specs = new EcoGuildSpec[]
    {
        // 0: SubalpineConifer (Engelmann spruce / subalpine fir)
        new EcoGuildSpec(
            PlantGuild.SubalpineConifer, isTree: true, isShrub: false, isEvergreen: true, isShadeTolerant: true,
            extinctionK: Fraction.Of(0.48), maxLaiCap: LeafAreaIndex.Of(6.0), winterBranchRatio: Fraction.One, snowLoadBarSMeters: Meter.Create(0.0059),
            tMinC: TempC.C(-2.0), tOptC: TempC.C(11.5), tMaxC: TempC.C(21.0), gddMin: DegreeDaysC.DegreeDays(240.0), gddOpt: DegreeDaysC.DegreeDays(460.0),
            sWp: Fraction.Of(0.34), sOpt: Fraction.Of(0.56), sAnox0: Fraction.Of(0.74), sAnox1: Fraction.Of(0.87),
            minSoilDepthMeters: Meter.Create(0.28), maxRootDepthMeters: Meter.Create(1.10), maxSlopeFrac: Fraction.Of(0.72),
            dMaxMeters: Meter.Create(0.86), hMaxMeters: Meter.Create(27.5), growthGMetersPerYear: Fraction.Of(2.05), ageMaxYears: WorldYears.Years(380.0),
            crownC: Fraction.Of(3.3), crownBeta: Fraction.Of(0.55), leafAlpha: Fraction.Of(1450.0),
            jenkinsB0: Fraction.Of(-2.0773), jenkinsB1: Fraction.Of(2.3323),
            snagLifeMinYears: WorldYears.Years(10.0), snagLifeMaxYears: WorldYears.Years(22.0),
            logDecayRefTauYears: WorldYears.Years(42.0),
            minGermAl: Fraction.Of(0.14), crowdingGamma: Fraction.Of(0.22),
            gsMaxMps: ConductanceMps.Mps(0.0045), lightHalfI50WPerM2: IrradianceWPerM2.WPerM2(100.0), vpdDecayKdPerKpa: Fraction.Of(0.42),
            maxRootCohesionKpa: PressureKpa.Kpa(9.0), cohesionLaiHalf: LeafAreaIndex.Of(1.8)),

        // 1: MontanePine (lodgepole / ponderosa / limber pine)
        new EcoGuildSpec(
            PlantGuild.MontanePine, isTree: true, isShrub: false, isEvergreen: true, isShadeTolerant: false,
            extinctionK: Fraction.Of(0.45), maxLaiCap: LeafAreaIndex.Of(4.2), winterBranchRatio: Fraction.One, snowLoadBarSMeters: Meter.Create(0.0066),
            tMinC: TempC.C(0.0), tOptC: TempC.C(18.0), tMaxC: TempC.C(35.0), gddMin: DegreeDaysC.DegreeDays(340.0), gddOpt: DegreeDaysC.DegreeDays(680.0),
            sWp: Fraction.Of(0.18), sOpt: Fraction.Of(0.38), sAnox0: Fraction.Of(0.58), sAnox1: Fraction.Of(0.76),
            minSoilDepthMeters: Meter.Create(0.22), maxRootDepthMeters: Meter.Create(1.50), maxSlopeFrac: Fraction.Of(0.78),
            dMaxMeters: Meter.Create(0.74), hMaxMeters: Meter.Create(23.5), growthGMetersPerYear: Fraction.Of(1.85), ageMaxYears: WorldYears.Years(260.0),
            crownC: Fraction.Of(4.2), crownBeta: Fraction.Of(0.57), leafAlpha: Fraction.Of(780.0),
            jenkinsB0: Fraction.Of(-2.5356), jenkinsB1: Fraction.Of(2.4349),
            snagLifeMinYears: WorldYears.Years(9.0), snagLifeMaxYears: WorldYears.Years(19.0),
            logDecayRefTauYears: WorldYears.Years(34.0),
            minGermAl: Fraction.Of(0.42), crowdingGamma: Fraction.Of(0.34),
            gsMaxMps: ConductanceMps.Mps(0.0040), lightHalfI50WPerM2: IrradianceWPerM2.WPerM2(180.0), vpdDecayKdPerKpa: Fraction.Of(0.38),
            maxRootCohesionKpa: PressureKpa.Kpa(7.5), cohesionLaiHalf: LeafAreaIndex.Of(1.6)),

        // 2: QuakingAspen (Populus tremuloides)
        new EcoGuildSpec(
            PlantGuild.QuakingAspen, isTree: true, isShrub: false, isEvergreen: false, isShadeTolerant: false,
            extinctionK: Fraction.Of(0.54), maxLaiCap: LeafAreaIndex.Of(4.5), winterBranchRatio: Fraction.Of(0.08), snowLoadBarSMeters: Meter.Create(0.0012),
            tMinC: TempC.C(2.0), tOptC: TempC.C(17.5), tMaxC: TempC.C(32.0), gddMin: DegreeDaysC.DegreeDays(350.0), gddOpt: DegreeDaysC.DegreeDays(680.0),
            sWp: Fraction.Of(0.36), sOpt: Fraction.Of(0.64), sAnox0: Fraction.Of(0.90), sAnox1: Fraction.Of(0.99),
            minSoilDepthMeters: Meter.Create(0.45), maxRootDepthMeters: Meter.Create(1.20), maxSlopeFrac: Fraction.Of(0.24),
            dMaxMeters: Meter.Create(0.46), hMaxMeters: Meter.Create(20.5), growthGMetersPerYear: Fraction.Of(2.40), ageMaxYears: WorldYears.Years(130.0),
            crownC: Fraction.Of(4.3), crownBeta: Fraction.Of(0.55), leafAlpha: Fraction.Of(1050.0),
            jenkinsB0: Fraction.Of(-2.2094), jenkinsB1: Fraction.Of(2.3867),
            snagLifeMinYears: WorldYears.Years(5.0), snagLifeMaxYears: WorldYears.Years(11.0),
            logDecayRefTauYears: WorldYears.Years(16.0),
            minGermAl: Fraction.Of(0.36), crowdingGamma: Fraction.Of(0.24),
            gsMaxMps: ConductanceMps.Mps(0.0075), lightHalfI50WPerM2: IrradianceWPerM2.WPerM2(200.0), vpdDecayKdPerKpa: Fraction.Of(0.48),
            maxRootCohesionKpa: PressureKpa.Kpa(9.0), cohesionLaiHalf: LeafAreaIndex.Of(1.1)),

        // 3: RiparianShrub (Salix planifolia / Alnus incana)
        new EcoGuildSpec(
            PlantGuild.RiparianShrub, isTree: false, isShrub: true, isEvergreen: false, isShadeTolerant: false,
            extinctionK: Fraction.Of(0.58), maxLaiCap: LeafAreaIndex.Of(3.8), winterBranchRatio: Fraction.Of(0.12), snowLoadBarSMeters: Meter.Create(0.0012),
            tMinC: TempC.C(1.0), tOptC: TempC.C(16.0), tMaxC: TempC.C(32.0), gddMin: DegreeDaysC.DegreeDays(220.0), gddOpt: DegreeDaysC.DegreeDays(520.0),
            sWp: Fraction.Of(0.48), sOpt: Fraction.Of(0.74), sAnox0: Fraction.Of(0.97), sAnox1: Fraction.One,
            minSoilDepthMeters: Meter.Create(0.20), maxRootDepthMeters: Meter.Create(0.95), maxSlopeFrac: Fraction.Of(0.45),
            dMaxMeters: Meter.Create(0.14), hMaxMeters: Meter.Create(3.6), growthGMetersPerYear: Fraction.Of(0.95), ageMaxYears: WorldYears.Years(75.0),
            crownC: Fraction.Of(6.8), crownBeta: Fraction.Of(0.45), leafAlpha: Fraction.Of(4.0),
            jenkinsB0: Fraction.Of(-2.2), jenkinsB1: Fraction.Of(2.2),
            snagLifeMinYears: WorldYears.Years(4.0), snagLifeMaxYears: WorldYears.Years(8.0),
            logDecayRefTauYears: WorldYears.Years(12.0),
            minGermAl: Fraction.Of(0.22), crowdingGamma: Fraction.Of(0.10),
            gsMaxMps: ConductanceMps.Mps(0.0095), lightHalfI50WPerM2: IrradianceWPerM2.WPerM2(190.0), vpdDecayKdPerKpa: Fraction.Of(0.35),
            maxRootCohesionKpa: PressureKpa.Kpa(16.0), cohesionLaiHalf: LeafAreaIndex.Of(0.65)),

        // 4: DryShrub (Artemisia tridentata / Ribes / Juniperus)
        new EcoGuildSpec(
            PlantGuild.DryShrub, isTree: false, isShrub: true, isEvergreen: false, isShadeTolerant: false,
            extinctionK: Fraction.Of(0.52), maxLaiCap: LeafAreaIndex.Of(2.2), winterBranchRatio: Fraction.Of(0.64), snowLoadBarSMeters: Meter.Create(0.0015),
            tMinC: TempC.C(1.0), tOptC: TempC.C(20.0), tMaxC: TempC.C(37.0), gddMin: DegreeDaysC.DegreeDays(300.0), gddOpt: DegreeDaysC.DegreeDays(700.0),
            sWp: Fraction.Of(0.16), sOpt: Fraction.Of(0.34), sAnox0: Fraction.Of(0.52), sAnox1: Fraction.Of(0.72),
            minSoilDepthMeters: Meter.Create(0.14), maxRootDepthMeters: Meter.Create(1.20), maxSlopeFrac: Fraction.Of(0.85),
            dMaxMeters: Meter.Create(0.10), hMaxMeters: Meter.Create(1.5), growthGMetersPerYear: Fraction.Of(0.75), ageMaxYears: WorldYears.Years(65.0),
            crownC: Fraction.Of(4.5), crownBeta: Fraction.Of(0.45), leafAlpha: Fraction.Of(2.4),
            jenkinsB0: Fraction.Of(-2.4), jenkinsB1: Fraction.Of(2.1),
            snagLifeMinYears: WorldYears.Years(3.0), snagLifeMaxYears: WorldYears.Years(6.0),
            logDecayRefTauYears: WorldYears.Years(14.0),
            minGermAl: Fraction.Of(0.35), crowdingGamma: Fraction.Of(0.14),
            gsMaxMps: ConductanceMps.Mps(0.0035), lightHalfI50WPerM2: IrradianceWPerM2.WPerM2(210.0), vpdDecayKdPerKpa: Fraction.Of(0.55),
            maxRootCohesionKpa: PressureKpa.Kpa(5.0), cohesionLaiHalf: LeafAreaIndex.Of(0.7)),

        // 5: MeadowGrass (Festuca / Deschampsia / Kobresia / wildflowers)
        new EcoGuildSpec(
            PlantGuild.MeadowGrass, isTree: false, isShrub: false, isEvergreen: false, isShadeTolerant: false,
            extinctionK: Fraction.Of(0.62), maxLaiCap: LeafAreaIndex.Of(3.2), winterBranchRatio: Fraction.Of(0.08), snowLoadBarSMeters: Meter.Zero,
            tMinC: TempC.C(-1.0), tOptC: TempC.C(15.0), tMaxC: TempC.C(32.0), gddMin: DegreeDaysC.DegreeDays(30.0), gddOpt: DegreeDaysC.DegreeDays(420.0),
            sWp: Fraction.Of(0.22), sOpt: Fraction.Of(0.48), sAnox0: Fraction.Of(0.95), sAnox1: Fraction.One,
            minSoilDepthMeters: Meter.Create(0.08), maxRootDepthMeters: Meter.Create(0.35), maxSlopeFrac: Fraction.Of(0.58),
            dMaxMeters: Meter.Zero, hMaxMeters: Meter.Create(0.45), growthGMetersPerYear: Fraction.Zero, ageMaxYears: WorldYears.Years(1.0),
            crownC: Fraction.Zero, crownBeta: Fraction.Zero, leafAlpha: Fraction.Zero,
            jenkinsB0: Fraction.Zero, jenkinsB1: Fraction.Zero,
            snagLifeMinYears: WorldYears.Zero, snagLifeMaxYears: WorldYears.Zero,
            logDecayRefTauYears: WorldYears.Years(12.0),
            minGermAl: Fraction.Of(0.15), crowdingGamma: Fraction.Zero,
            gsMaxMps: ConductanceMps.Mps(0.0065), lightHalfI50WPerM2: IrradianceWPerM2.WPerM2(220.0), vpdDecayKdPerKpa: Fraction.Of(0.50),
            maxRootCohesionKpa: PressureKpa.Kpa(3.5), cohesionLaiHalf: LeafAreaIndex.Of(1.2)),
    };

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction BetaThermal(in EcoGuildSpec s, TempC tempC)
    {
        if (tempC <= s.TMinC || tempC >= s.TMaxC)
            return Fraction.Zero;
        Fraction num = (tempC - s.TMinC) * (s.TMaxC - tempC);
        Fraction den = (s.TOptC - s.TMinC) * (s.TMaxC - s.TOptC);
        return (num / den).Limit01();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction SmoothStep(Fraction edge0, Fraction edge1, Fraction x)
    {
        if (x <= edge0) return Fraction.Zero;
        if (x >= edge1) return Fraction.One;
        Fraction t = (x - edge0) / (edge1 - edge0);
        return t * t * (Three - Two * t);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction FeddesMoisture(in EcoGuildSpec s, Fraction soilSatFrac, Meter regolithDepthMeters, Meter waterTableDepthMeters)
    {
        Fraction fDry = ((soilSatFrac - s.SWp) / (s.SOpt - s.SWp)).Limit01()
            * (regolithDepthMeters / s.MinSoilDepthMeters).Limit01();
        Fraction fAnox = Fraction.One - SmoothStep(s.SAnox0, s.SAnox1, soilSatFrac);
        if (s.Guild == PlantGuild.RiparianShrub)
        {
            Fraction fWt = Fraction.One - SmoothStep(RipWtEdge0.Meters(), RipWtEdge1.Meters(), waterTableDepthMeters.Meters());
            Fraction fWet = SmoothStep(RipWetEdge0, RipWetEdge1, soilSatFrac);
            Fraction fHigh = SmoothStep(RipHighEdge0, RipHighEdge1, soilSatFrac);
            return fDry * fAnox * Fraction.Max(fWt * fWet, fHigh);
        }
        return fDry * fAnox;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction LightResponse(in EcoGuildSpec s, Fraction availLight)
    {
        if (s.IsShadeTolerant)
        {
            if (availLight <= ShadeTolMinAl) return Fraction.Zero;
            return (Fraction.One - (ShadeTolRate * (availLight - ShadeTolMinAl)).Exp()).Limit01();
        }
        if (availLight <= ShadeIntolMinAl) return Fraction.Zero;
        return (ShadeIntolScale * (Fraction.One - (ShadeIntolRate * (availLight - ShadeIntolMinAl)).Exp())).Limit01();
    }

    /// <summary>Jenkins et al. (2003) national-scale above-ground dry woody biomass in kg.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static MassKg ComputeJenkinsMassKg(in EcoGuildSpec s, Meter dbhMeters)
    {
        Fraction dCm = Fraction.Max(Fraction.One, dbhMeters / OneCentimeter);
        Fraction massVal = (s.JenkinsB0 + s.JenkinsB1 * dCm.Log()).Exp();
        return MassKg.Kg(massVal);
    }
}

/// <summary>
/// Pure deterministic 64-bit SplitMix hashing keyed strictly by <c>worldSeed</c> and canonical
/// global coordinates (zero <see cref="Random"/>, zero wall-clock state, zero bare doubles).
/// </summary>
public static class EcoDeterministicHash
{
    private static readonly Fraction Inv24 = Fraction.One / Fraction.Of(1 << 24);
    private static readonly Fraction Inv16 = Fraction.One / Fraction.Of(65536);
    private static readonly Fraction Scale26 = Fraction.Of(1 << 26);
    private static readonly Fraction Inv53 = Fraction.One / (Fraction.Of(1 << 27) * Scale26);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong Mix64(ulong z)
    {
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong FastMix(ulong z)
    {
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        return z ^ (z >> 27);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong Hash5(ulong seed, long a, long b, long c, long d)
    {
        ulong h = seed ^ 0x9E3779B97F4A7C15UL;
        h = Mix64(h ^ (ulong)a);
        h = Mix64(h ^ (ulong)b);
        h = Mix64(h ^ (ulong)c);
        h = Mix64(h ^ (ulong)d);
        return h;
    }

    /// <summary>Exact 53-bit uniform fraction in [0, 1) without bare double intermediates.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction ToUnitFraction(ulong h)
    {
        int top27 = (int)((h >> 37) & 0x7FFFFFFUL);
        int bot26 = (int)((h >> 11) & 0x3FFFFFFUL);
        return (Fraction.Of(top27) * Scale26 + Fraction.Of(bot26)) * Inv53;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction Low24ToFraction(ulong h) => Fraction.Of((int)(h & 0xFFFFFFUL)) * Inv24;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction Slice16ToFraction(ulong h, int rightShift) => Fraction.Of((int)((h >> rightShift) & 0xFFFFUL)) * Inv16;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long FloorDiv(long a, long b)
    {
        long q = a / b;
        long r = a % b;
        if (r != 0 && (a < 0) != (b < 0))
            q--;
        return q;
    }
}

/// <summary>
/// Pure deterministic Colorado Front Range (40°N; Barry 1973; Knowles et al. 2015) thermodynamics
/// and 12-month climatology helper composed strictly through <see cref="MikeSurvival.Model"/> units.
/// </summary>
public static class EcoClimatePhysics
{
    public static readonly AngleRad LatitudeRad = AngleRad.Degrees(Fraction.Of(40.0));
    public static readonly Meter ReferenceElevationMeters = Meter.Create(3000.0);
    private static readonly Fraction LapseCPerMeter = Fraction.Of(-0.0065); // -6.5 C / km (Barry 1973)
    private static readonly Fraction SeaLevelPressureKpa = Fraction.Of(101.325);
    private static readonly Fraction BaroLapsePerMeter = Fraction.Of(2.25577e-5);
    private static readonly Fraction BaroExponent = Fraction.Of(5.25588);
    private static readonly Fraction MagnusA = Fraction.Of(0.6108);
    private static readonly Fraction MagnusB = Fraction.Of(17.27);
    private static readonly Fraction MagnusC = Fraction.Of(237.3);
    private static readonly Fraction MagnusSlopeCoeff = Fraction.Of(4098.0);
    private static readonly Fraction Sin20Deg = AngleRad.Degrees(Fraction.Of(20.0)).Sin();
    private static readonly Fraction TwoPi = Fraction.Of(2.0) * Fraction.Pi;
    private static readonly Fraction DaysPerYearFrac = Fraction.Of(365.0);
    private static readonly WorldSeconds SecondsPerDay = WorldSeconds.Seconds(86400.0);
    private static readonly WorldSeconds HalfDaySeconds = WorldSeconds.Seconds(43200.0);
    private static readonly TempC BaseTempFiveC = TempC.C(5.0);

    // Precomputed 12-month climatology table (mid-month DOYs)
    private static readonly Fraction[] MonthSeasonalPhase;
    private static readonly Fraction[] MonthCosZ;
    private static readonly Fraction[] MonthSinZ;
    private static readonly IrradianceWPerM2[] MonthSolarClear;
    private static readonly Fraction[] MonthDays = new Fraction[]
    {
        Fraction.Of(31), Fraction.Of(28), Fraction.Of(31), Fraction.Of(30),
        Fraction.Of(31), Fraction.Of(30), Fraction.Of(31), Fraction.Of(31),
        Fraction.Of(30), Fraction.Of(31), Fraction.Of(30), Fraction.Of(31),
    };
    private static readonly bool[] MonthIsGrowing = new bool[]
    {
        false, false, false, false, true, true, true, true, true, false, false, false,
    };

    static EcoClimatePhysics()
    {
        MonthSeasonalPhase = new Fraction[12];
        MonthCosZ = new Fraction[12];
        MonthSinZ = new Fraction[12];
        MonthSolarClear = new IrradianceWPerM2[12];
        int[] midDoys = new int[] { 15, 45, 75, 105, 135, 166, 196, 227, 258, 288, 319, 349 };
        Fraction sinLat = LatitudeRad.Sin();
        Fraction cosLat = LatitudeRad.Cos();

        for (int m = 0; m < 12; m++)
        {
            Fraction doy = Fraction.Of(midDoys[m]);
            MonthSeasonalPhase[m] = (TwoPi * (doy - Fraction.Of(108.0)) / DaysPerYearFrac).Sin();
            AngleRad decl = AngleRad.Radians(Fraction.Of(0.409) * (TwoPi * (doy - Fraction.Of(81.0)) / DaysPerYearFrac).Sin());
            Fraction cosZ = Fraction.Max(Fraction.Of(0.12), (LatitudeRad - decl).Cos());
            MonthCosZ[m] = cosZ;
            MonthSinZ[m] = Fraction.Max(Fraction.Zero, Fraction.One - cosZ * cosZ).Sqrt();
            Fraction clearGeom = Fraction.Max(Fraction.Of(0.15), sinLat * decl.Sin() + cosLat * decl.Cos() * Fraction.Of(0.65));
            MonthSolarClear[m] = IrradianceWPerM2.WPerM2(Fraction.Max(Fraction.Of(40.0), Fraction.Of(295.0) * clearGeom));
        }
    }

    /// <summary>Reference Front Range cool moist north-facing subalpine site (3,050 m, 18°N).</summary>
    public static EcoSiteCondition NorthSubalpine => EcoSiteCondition.FromSlopeDegrees(
        elevationMeters: Meter.Create(3050.0), slopeDegrees: Fraction.Of(18.0), aspectNorthCos: Fraction.One,
        horizonShadeFrac: Fraction.Of(0.90), regolithDepthMeters: Meter.Create(1.40), equilSoilSaturationFrac: Fraction.Of(0.58),
        meanWindSpeedMps: SpeedMps.Mps(Fraction.Of(3.4)), gustWindSpeedMps: SpeedMps.Mps(Fraction.Of(18.0)));

    /// <summary>Reference Front Range warm dry south-facing montane site (2,650 m, 20°S).</summary>
    public static EcoSiteCondition SouthMontane => EcoSiteCondition.FromSlopeDegrees(
        elevationMeters: Meter.Create(2650.0), slopeDegrees: Fraction.Of(20.0), aspectNorthCos: -Fraction.One,
        horizonShadeFrac: Fraction.Of(0.98), regolithDepthMeters: Meter.Create(0.75), equilSoilSaturationFrac: Fraction.Of(0.34),
        meanWindSpeedMps: SpeedMps.Mps(Fraction.Of(4.2)), gustWindSpeedMps: SpeedMps.Mps(Fraction.Of(19.0)));

    /// <summary>Reference Front Range exposed alpine ridge site (3,550 m, shallow regolith, 10.8 m/s wind).</summary>
    public static EcoSiteCondition AlpineRidge => EcoSiteCondition.FromSlopeDegrees(
        elevationMeters: Meter.Create(3550.0), slopeDegrees: Fraction.Of(8.0), aspectNorthCos: Fraction.Zero,
        horizonShadeFrac: Fraction.One, regolithDepthMeters: Meter.Create(0.08), equilSoilSaturationFrac: Fraction.Of(0.42),
        meanWindSpeedMps: SpeedMps.Mps(Fraction.Of(10.8)), gustWindSpeedMps: SpeedMps.Mps(Fraction.Of(34.0)));

    /// <summary>Reference Front Range perennial wet riparian stream-bank site (2,750 m, S_sat = 0.88).</summary>
    public static EcoSiteCondition WetRiparianBank => EcoSiteCondition.FromSlopeDegrees(
        elevationMeters: Meter.Create(2750.0), slopeDegrees: Fraction.Of(3.0), aspectNorthCos: Fraction.Of(0.2),
        horizonShadeFrac: Fraction.Of(0.92), regolithDepthMeters: Meter.Create(1.60), equilSoilSaturationFrac: Fraction.Of(0.88),
        meanWindSpeedMps: SpeedMps.Mps(Fraction.Of(2.4)), gustWindSpeedMps: SpeedMps.Mps(Fraction.Of(14.0)));

    /// <summary>Reference Front Range moist aspen bench site (2,880 m, 7°S, S_sat = 0.62).</summary>
    public static EcoSiteCondition MixedAspenBench => EcoSiteCondition.FromSlopeDegrees(
        elevationMeters: Meter.Create(2880.0), slopeDegrees: Fraction.Of(7.0), aspectNorthCos: Fraction.Of(-0.25),
        horizonShadeFrac: Fraction.Of(0.95), regolithDepthMeters: Meter.Create(1.25), equilSoilSaturationFrac: Fraction.Of(0.62),
        meanWindSpeedMps: SpeedMps.Mps(Fraction.Of(3.0)), gustWindSpeedMps: SpeedMps.Mps(Fraction.Of(16.0)));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static PressureKpa SatVaporPressure(TempC tempC)
    {
        Fraction t = tempC.Celsius();
        return PressureKpa.Kpa(MagnusA * (MagnusB * t / (t + MagnusC)).Exp());
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static VaporPressureSlopeKpaPerC VaporPressureSlope(TempC tempC)
    {
        PressureKpa es = SatVaporPressure(tempC);
        Fraction d = tempC.Celsius() + MagnusC;
        return VaporPressureSlopeKpaPerC.KpaPerC(MagnusSlopeCoeff * es.Kpa() / (d * d));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static PressureKpa BarometricPressure(Meter elevationAslMeters)
    {
        Fraction baseTerm = Fraction.Max(Fraction.Of(0.1), Fraction.One - BaroLapsePerMeter * elevationAslMeters.Meters());
        return PressureKpa.Kpa(SeaLevelPressureKpa * baseTerm.Pow(BaroExponent));
    }

    /// <summary>40°N slope-aspect irradiance multiplier relative to horizontal.</summary>
    public static Fraction SlopeAspectSolarFactor(AngleRad slopeRad, Fraction aspectNorthCos, AngleRad declRad)
    {
        Fraction cosZ = Fraction.Max(Fraction.Of(0.12), (LatitudeRad - declRad).Cos());
        Fraction sinZ = Fraction.Max(Fraction.Zero, Fraction.One - cosZ * cosZ).Sqrt();
        Fraction cosThetaI = cosZ * slopeRad.Cos() - sinZ * slopeRad.Sin() * aspectNorthCos;
        Fraction directRatio = (cosThetaI / cosZ).LimitTo(Fraction.Of(0.25), Fraction.Of(1.45));
        Fraction svf = Fraction.Of(0.5) * (Fraction.One + slopeRad.Cos());
        return Fraction.Of(0.80) * directRatio + Fraction.Of(0.20) * svf;
    }

    /// <summary>Computes 12-month climatological summary for Regime 1b 5-yr spin-up steps.</summary>
    public static EcoAnnualClimateSummary ComputeAnnualSummary(in EcoSiteCondition site)
    {
        Fraction meanAnnualBase = Fraction.Of(1.6) + (site.ElevationMeters - ReferenceElevationMeters).Meters() * LapseCPerMeter;
        Fraction sinSlope = site.SlopeRad.Sin();
        Fraction cosSlope = site.SlopeRad.Cos();
        Fraction svf = Fraction.Of(0.5) * (Fraction.One + cosSlope);
        Fraction aspectTempBias = Fraction.Of(-1.4) * site.AspectNorthCos * sinSlope / Sin20Deg;

        DegreeDaysC gdd5 = DegreeDaysC.Zero;
        Fraction growTempSum = Fraction.Zero;
        Fraction growSolarSum = Fraction.Zero;
        Fraction growVpdSum = Fraction.Zero;
        Fraction growWeight = Fraction.Zero;
        Fraction baseRh = (Fraction.Of(0.54)
            + Fraction.Of(0.10) * site.AspectNorthCos
            - Fraction.Of(0.00004) * (ReferenceElevationMeters - site.ElevationMeters).Meters())
            .LimitTo(Fraction.Of(0.30), Fraction.Of(0.78));

        for (int m = 0; m < 12; m++)
        {
            Fraction phase = MonthSeasonalPhase[m];
            Fraction days = MonthDays[m];
            TempC tMean = TempC.C(meanAnnualBase + Fraction.Of(11.0) * phase + aspectTempBias * (Fraction.Of(0.5) + Fraction.Of(0.5) * Fraction.Max(Fraction.Zero, phase)));
            gdd5 = gdd5 + DegreeDaysC.FromDailyExcess(tMean, BaseTempFiveC, days);

            if (MonthIsGrowing[m])
            {
                Fraction cosZ = MonthCosZ[m];
                Fraction cosThetaI = cosZ * cosSlope - MonthSinZ[m] * sinSlope * site.AspectNorthCos;
                Fraction directRatio = (cosThetaI / cosZ).LimitTo(Fraction.Of(0.25), Fraction.Of(1.45));
                Fraction aspectFactor = Fraction.Of(0.80) * directRatio + Fraction.Of(0.20) * svf;

                TempC tDay = tMean + Fraction.Of(3.5);
                growTempSum = growTempSum + tDay.Celsius() * days;
                IrradianceWPerM2 solarM = MonthSolarClear[m] * (aspectFactor * site.HorizonShadeFrac);
                growSolarSum = growSolarSum + solarM.WPerM2() * days;
                PressureKpa vpdM = SatVaporPressure(tDay) * (Fraction.One - baseRh);
                growVpdSum = growVpdSum + vpdM.Kpa() * days;
                growWeight = growWeight + days;
            }
        }

        Fraction gddFactor = ((gdd5.DegreeDays() - Fraction.Of(240.0)) / Fraction.Of(180.0)).Limit01();
        SpeedMps sevenMps = SpeedMps.Mps(Fraction.Of(7.0));
        Fraction windDwarf = site.MeanWindSpeedMps <= sevenMps
            ? Fraction.One
            : (Fraction.One - (site.MeanWindSpeedMps - sevenMps).Mps() / Fraction.Of(5.5)).LimitTo(Fraction.Of(0.08), Fraction.One);
        Fraction krummholz = gddFactor * windDwarf;
        Meter annualPrecip = Meter.Meters((Fraction.Of(0.68) + Fraction.Of(0.00035) * (site.ElevationMeters - ReferenceElevationMeters).Meters())
            .LimitTo(Fraction.Of(0.38), Fraction.Of(1.20)));

        return new EcoAnnualClimateSummary(
            growingMeanTempC: TempC.C(growTempSum / growWeight),
            annualGdd5: gdd5,
            growingSolarWPerM2: IrradianceWPerM2.WPerM2(growSolarSum / growWeight),
            growingVpdKpa: PressureKpa.Kpa(growVpdSum / growWeight),
            annualPrecipMeters: annualPrecip,
            krummholzHeightFactor: krummholz);
    }

    /// <summary>Default Day-0 epoch day-of-year (May 1 = DOY 121) when no weather-model start DOY is supplied.</summary>
    public const int DefaultEpochStartDayOfYear = 121;

    /// <summary>
    /// Creates an <see cref="EcoMetTickSampler"/> backed by <see cref="SampleDeterministicTick(ulong, WorldTimeSeconds, WorldSeconds, in EcoSiteCondition, bool, int)"/>
    /// anchored to a custom Day-0 epoch <paramref name="epochStartDayOfYear"/> in [1, 365].
    /// </summary>
    public static EcoMetTickSampler CreateDeterministicSampler(int epochStartDayOfYear = DefaultEpochStartDayOfYear)
    {
        int clampedStartDoy = Math.Clamp(epochStartDayOfYear, 1, 365);
        return (ulong seed, WorldTimeSeconds wt, WorldSeconds dt, in EcoSiteCondition site, bool drySpell)
            => SampleDeterministicTick(seed, wt, dt, in site, drySpell, clampedStartDoy);
    }

    /// <summary>
    /// Stateless deterministic Colorado Front Range meteorological tick keyed strictly by
    /// <c>(worldSeed, worldTime, site)</c>. Defaults Day 0 (<see cref="WorldTimeSeconds.Epoch"/>) to
    /// DOY 121 (May 1) when no custom epoch start DOY is supplied.
    /// </summary>
    public static EcoMetTick SampleDeterministicTick(
        ulong worldSeed,
        WorldTimeSeconds worldTime,
        WorldSeconds dt,
        in EcoSiteCondition site,
        bool drySummerSpell = false)
        => SampleDeterministicTick(worldSeed, worldTime, dt, in site, drySummerSpell, DefaultEpochStartDayOfYear);

    /// <summary>
    /// Stateless deterministic Colorado Front Range meteorological tick keyed strictly by
    /// <c>(worldSeed, worldTime, site, epochStartDayOfYear)</c>. Supports negative pre-Day-0 timestamps
    /// cleanly with Euclidean day-of-year wraparound.
    /// </summary>
    public static EcoMetTick SampleDeterministicTick(
        ulong worldSeed,
        WorldTimeSeconds worldTime,
        WorldSeconds dt,
        in EcoSiteCondition site,
        bool drySummerSpell,
        int epochStartDayOfYear)
    {
        long startOffset = Math.Clamp(epochStartDayOfYear, 1, 365) - 1L;
        long dayIdx = worldTime.ToWorldDays().FloorToLong();
        int doy = (int)(((startOffset + dayIdx) % 365L + 365L) % 365L) + 1;
        Fraction dayStartSec = Fraction.Of(dayIdx) * SecondsPerDay.Seconds();
        Fraction hourOfDay = ((worldTime.Seconds() - dayStartSec) + Fraction.Of(0.5) * dt.Seconds()) / Fraction.Of(3600.0);
        bool isSubDaily = dt < HalfDaySeconds;

        ulong hSyn = EcoDeterministicHash.Hash5(worldSeed, dayIdx, 101, 0, 0);
        ulong hStorm = EcoDeterministicHash.Hash5(worldSeed, EcoDeterministicHash.FloorDiv(dayIdx, 3L), 202, 0, 0);
        Fraction uTemp = EcoDeterministicHash.ToUnitFraction(hSyn) * Fraction.Of(2.0) - Fraction.One;
        Fraction uStorm = EcoDeterministicHash.ToUnitFraction(hStorm);
        Fraction uDayRain = EcoDeterministicHash.ToUnitFraction(EcoDeterministicHash.Mix64(hSyn ^ 0x55AAUL));

        Fraction doyFrac = Fraction.Of(doy);
        Fraction seasonalPhase = (TwoPi * (doyFrac - Fraction.Of(108.0)) / DaysPerYearFrac).Sin();
        AngleRad decl = AngleRad.Radians(Fraction.Of(0.409) * (TwoPi * (doyFrac - Fraction.Of(81.0)) / DaysPerYearFrac).Sin());

        Fraction meanAnnualBase = Fraction.Of(1.6) + (site.ElevationMeters - ReferenceElevationMeters).Meters() * LapseCPerMeter;
        Fraction aspectTempBias = Fraction.Of(-1.4) * site.AspectNorthCos * site.SlopeRad.Sin() / Sin20Deg;

        Fraction tDailyMeanVal = meanAnnualBase
            + Fraction.Of(11.0) * seasonalPhase
            + aspectTempBias * (Fraction.Of(0.5) + Fraction.Of(0.5) * Fraction.Max(Fraction.Zero, seasonalPhase))
            + Fraction.Of(2.8) * uTemp;

        if (doy >= 268 && doy <= 286 && (doy % 5 == 0))
            tDailyMeanVal = tDailyMeanVal - Fraction.Of(6.5);

        Fraction diurnalAmp = Fraction.Of(5.5);
        TempC tMin = TempC.C(tDailyMeanVal - diurnalAmp);
        TempC tAir = isSubDaily
            ? TempC.C(tDailyMeanVal + diurnalAmp * (TwoPi * (hourOfDay - Fraction.Of(9.0)) / Fraction.Of(24.0)).Sin())
            : TempC.C(tDailyMeanVal + Fraction.Of(1.8));

        bool isDryWindow = drySummerSpell && doy >= 185 && doy <= 240;
        bool isStorm = !isDryWindow && uStorm < Fraction.Of(0.30) && uDayRain < Fraction.Of(0.72);
        Fraction cloudTrans = isStorm ? Fraction.Of(0.48) : Fraction.Of(0.92);

        Fraction aspectFactor = SlopeAspectSolarFactor(site.SlopeRad, site.AspectNorthCos, decl);
        Fraction sinLat = LatitudeRad.Sin();
        Fraction cosLat = LatitudeRad.Cos();
        Fraction dailyClearI0 = Fraction.Max(
            Fraction.Of(55.0),
            Fraction.Of(310.0) * Fraction.Max(Fraction.Of(0.18), sinLat * decl.Sin() + cosLat * decl.Cos() * Fraction.Of(0.65)));

        IrradianceWPerM2 solarI0;
        if (isSubDaily)
        {
            Fraction hourAngle = (hourOfDay - Fraction.Of(12.0)) * (Fraction.Pi / Fraction.Of(12.0));
            Fraction sinElev = sinLat * decl.Sin() + cosLat * decl.Cos() * hourAngle.Cos();
            solarI0 = sinElev > Fraction.Zero
                ? IrradianceWPerM2.WPerM2(Fraction.Of(1050.0) * sinElev * aspectFactor * site.HorizonShadeFrac * cloudTrans)
                : IrradianceWPerM2.Zero;
        }
        else
        {
            solarI0 = IrradianceWPerM2.WPerM2(dailyClearI0 * aspectFactor * site.HorizonShadeFrac * cloudTrans);
        }

        Fraction baseRh = isStorm ? Fraction.Of(0.84) : (isDryWindow ? Fraction.Of(0.30) : Fraction.Of(0.52));
        Fraction rh = (baseRh
            + Fraction.Of(0.08) * site.AspectNorthCos
            - Fraction.Of(0.008) * Fraction.Max(Fraction.Zero, tAir.Celsius() - Fraction.Of(10.0)))
            .LimitTo(Fraction.Of(0.18), Fraction.Of(0.96));
        PressureKpa vpd = SatVaporPressure(tAir) * (Fraction.One - rh);

        Fraction windFactor = isStorm
            ? Fraction.Of(1.55)
            : Fraction.Of(0.85) + Fraction.Of(0.35) * EcoDeterministicHash.ToUnitFraction(EcoDeterministicHash.Mix64(hSyn ^ 0x1234UL));
        SpeedMps openWind = SpeedMps.Max(SpeedMps.Mps(Fraction.Of(0.25)), site.MeanWindSpeedMps * windFactor);

        Meter precipM = Meter.Zero;
        if (isStorm)
        {
            Fraction orogScale = (Fraction.One + Fraction.Of(0.0005) * (site.ElevationMeters - ReferenceElevationMeters).Meters())
                .LimitTo(Fraction.Of(0.65), Fraction.Of(1.65));
            Fraction seasonalPrecip = (doy < 140 || doy > 285) ? Fraction.Of(1.25) : Fraction.Of(0.85);
            Fraction dailyMm = (Fraction.Of(5.0) + Fraction.Of(13.0) * EcoDeterministicHash.ToUnitFraction(EcoDeterministicHash.Mix64(hSyn ^ 0x7777UL)))
                * orogScale * seasonalPrecip;
            precipM = Meter.Meters(dailyMm * Fraction.Of(0.001) * (dt / SecondsPerDay));
        }

        TempC negOneC = TempC.C(-1.0);
        TempC posTwoC = TempC.C(2.0);
        Fraction snowFrac = tAir <= negOneC
            ? Fraction.One
            : (tAir >= posTwoC ? Fraction.Zero : (posTwoC - tAir) / Fraction.Of(3.0));
        Meter snowSwe = precipM * snowFrac;
        Meter rainM = precipM - snowSwe;

        return new EcoMetTick(
            dayOfYear: doy,
            airTempC: tAir,
            dailyMinTempC: tMin,
            solarOpenWPerM2: solarI0,
            relativeHumidityFrac: rh,
            vpdKpa: vpd,
            barometricPressureKpa: BarometricPressure(site.ElevationMeters),
            openWindSpeedMps: openWind,
            rainDepthMeters: rainM,
            snowSweDepthMeters: snowSwe,
            durationSeconds: dt);
    }
}
