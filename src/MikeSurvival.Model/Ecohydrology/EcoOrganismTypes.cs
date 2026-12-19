using System;
using System.Runtime.CompilerServices;

namespace MikeSurvival.Model;

/// <summary>
/// Six Colorado Front Range functional plant guilds spanning montane-to-alpine elevation
/// and moisture gradients (Peet 1981; Barry 1973; design/ecohydrology-design.md).
/// </summary>
public enum PlantGuild : byte
{
    /// <summary>Engelmann spruce / subalpine fir (Picea engelmannii / Abies lasiocarpa).</summary>
    SubalpineConifer = 0,

    /// <summary>Lodgepole / ponderosa / limber pine (Pinus contorta / ponderosa / flexilis).</summary>
    MontanePine = 1,

    /// <summary>Colorado quaking aspen (Populus tremuloides).</summary>
    QuakingAspen = 2,

    /// <summary>Riparian willow / thinleaf alder (Salix planifolia / Alnus incana).</summary>
    RiparianShrub = 3,

    /// <summary>Dry upland shrub (Artemisia tridentata / Ribes cereum / Juniperus communis).</summary>
    DryShrub = 4,

    /// <summary>Continuous grasses and alpine wildflowers (Festuca / Deschampsia / Kobresia).</summary>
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

    /// <summary>Live tree or standing dead snag shattered or felled by a cloud-to-ground lightning strike.</summary>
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
/// Individual tree, sapling, or standing dead snag owned by a 54 m forest cell
/// (canonical <see cref="StableId"/>-sorted). Remains strictly unmanaged for binary page storage.
/// </summary>
public struct EcoTree : IEquatable<EcoTree>
{
    private static readonly Fraction Inv255 = Fraction.One / Fraction.Of(255);
    private static readonly AngleRad YawStepRadians = AngleRad.TwoPi / Fraction.Of(256);

    public ulong StableId;
    public Meter XMeters;
    public Meter ZMeters;
    public Meter DbhMeters;
    public Meter HeightMeters;
    public Meter CrownRadiusMeters;
    public AreaM2 LeafAreaM2;
    public MassKg WoodyBiomassKg;
    public WorldYears AgeYears;
    public EcoStemAtDeath StemAtDeath;
    public WorldYears YearsSinceDeath;
    /// <summary>Continuous crown dieback and mortality fraction in [0, 1] (<c>1.0</c> = standing dead snag).</summary>
    public Fraction DeadnessFrac;
    public PlantGuild Guild;
    public byte LeanByte;
    public byte YawByte;
    /// <summary>Bit 0 = lightning-scarred spiral bark and char streak.</summary>
    public byte DamageFlags;
    public TreeSpecies Species;
    public byte DeadnessAtDeathByte;

    public readonly bool IsDead => DeadnessFrac >= Fraction.One;
    public readonly bool IsSnag => IsDead;
    public readonly bool IsLightningScarred => (DamageFlags & 1) != 0;
    public byte DeadnessByte
    {
        readonly get => IsDead
            ? byte.MaxValue
            : Math.Min((byte)254, EcoDeterministicHash.FractionToByte(DeadnessFrac));
        set => DeadnessFrac = value == byte.MaxValue
            ? Fraction.One
            : (value == 0 ? Fraction.Zero : Fraction.Of(value) * Inv255);
    }
    public readonly Fraction LeanFrac => Fraction.Of(LeanByte) * Inv255;
    public readonly AngleRad YawRadians => YawStepRadians * Fraction.Of(YawByte);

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
        DeadnessFrac == other.DeadnessFrac &&
        Guild == other.Guild &&
        LeanByte == other.LeanByte &&
        YawByte == other.YawByte &&
        StemAtDeath.Equals(other.StemAtDeath) &&
        DeadnessAtDeathByte == other.DeadnessAtDeathByte &&
        Species == other.Species &&
        DamageFlags == other.DamageFlags;

    public override readonly bool Equals(object? obj) => obj is EcoTree other && Equals(other);

    public override readonly int GetHashCode() => StableId.GetHashCode();
}

/// <summary>
/// Individual woody shrub patch (<see cref="PlantGuild.RiparianShrub"/> or <see cref="PlantGuild.DryShrub"/>).
/// Remains strictly unmanaged for binary page storage.
/// </summary>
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

/// <summary>
/// Individual full-length fallen tree trunk (toppled snag, windthrow, lightning shatter, or player-felled),
/// committed by the 54 m cell owning its trunk base. Remains strictly unmanaged for binary page storage.
/// </summary>
public struct EcoFallenLog : IEquatable<EcoFallenLog>
{
    public ulong StableId;
    public ulong SourceTreeStableId;
    public Meter XMeters;
    public Meter ZMeters;
    public Meter LengthMeters;
    public Meter RadiusMeters;
    public AngleRad FallYawRadians;
    public MassKg DryFuelKg;
    public MassKg DampFuelKg;
    /// <summary>Continuous Harmon (1986) decay fraction in [0, 1] advancing identically across spin-up and live daily ticks.</summary>
    public Fraction DecayFrac;
    /// <summary>Wood moisture fraction in [0, 1] (fresh green falls start ~0.58 and season over months; toppled snags start dry ~0.20).</summary>
    public Fraction WoodMoistureFrac;
    public EcoStemAtDeath StemAtDeath;
    public WorldTimeSeconds FallWorldTimeSeconds;
    public WorldYears AgeAtDeathYears;
    public PlantGuild Guild;
    public EcoFallenLogSource Source;
    /// <summary>Bit 0 = lightning-scarred charred bark and splintered heartwood.</summary>
    public byte DamageFlags;
    public TreeSpecies Species;
    public byte DeadnessAtDeathByte;

    public readonly byte DecayByte => EcoDeterministicHash.FractionToByte(DecayFrac);
    public readonly bool IsLightningScarred => (DamageFlags & 1) != 0;

    internal void RecordFall(in EcoTree source, WorldTimeSeconds time)
    {
        Species = source.Species;
        AgeAtDeathYears = source.AgeYears;
        StemAtDeath = EcoStemAtDeath.Capture(in source, time);
        DeadnessAtDeathByte = source.IsDead ? source.DeadnessAtDeathByte : EcoStemAtDeath.CrownLoss(in source);
        FallWorldTimeSeconds = time;
    }

    public readonly bool Equals(EcoFallenLog other) =>
        StableId == other.StableId &&
        SourceTreeStableId == other.SourceTreeStableId &&
        XMeters.Meters() == other.XMeters.Meters() &&
        ZMeters.Meters() == other.ZMeters.Meters() &&
        LengthMeters.Meters() == other.LengthMeters.Meters() &&
        RadiusMeters.Meters() == other.RadiusMeters.Meters() &&
        FallYawRadians.Radians() == other.FallYawRadians.Radians() &&
        DryFuelKg.Kg() == other.DryFuelKg.Kg() &&
        DampFuelKg.Kg() == other.DampFuelKg.Kg() &&
        DecayFrac == other.DecayFrac &&
        WoodMoistureFrac == other.WoodMoistureFrac &&
        Guild == other.Guild &&
        AgeAtDeathYears.Years() == other.AgeAtDeathYears.Years() &&
        FallWorldTimeSeconds.Seconds() == other.FallWorldTimeSeconds.Seconds() &&
        Source == other.Source &&
        StemAtDeath.Equals(other.StemAtDeath) &&
        DeadnessAtDeathByte == other.DeadnessAtDeathByte &&
        Species == other.Species &&
        DamageFlags == other.DamageFlags;

    public override readonly bool Equals(object? obj) => obj is EcoFallenLog other && Equals(other);

    public override readonly int GetHashCode() => StableId.GetHashCode();
}

/// <summary>
/// Cell-owned fallen stick or broken branch (0.4–1.8 m length, 0.015–0.055 m radius) shed deterministically
/// during 300-year forest spin-up and live daily ticks, evolving moisture via Nelson (2000) / Fosberg (1970)
/// dead-fuel dynamics and decaying via Harmon et al. (1986). Remains strictly unmanaged for binary page storage.
/// </summary>
public struct EcoStick : IEquatable<EcoStick>
{
    public ulong StableId;
    public Meter XMeters;
    public Meter ZMeters;
    public AngleRad YawRadians;
    public Meter LengthMeters;
    public Meter RadiusMeters;
    /// <summary>Continuous Harmon (1986) stick rot fraction in [0, 1].</summary>
    public Fraction DecayFrac;
    /// <summary>Dead-fuel moisture fraction in [0, 1] driven by rain, soil wetness, sun, relative humidity, and wind.</summary>
    public Fraction WoodMoistureFrac;
    public MassKg DryFuelKg;
    public MassKg DampFuelKg;
    public PlantGuild Guild;

    public readonly byte DecayByte => EcoDeterministicHash.FractionToByte(DecayFrac);

    public readonly bool Equals(EcoStick other) =>
        StableId == other.StableId &&
        XMeters.Meters() == other.XMeters.Meters() &&
        ZMeters.Meters() == other.ZMeters.Meters() &&
        YawRadians.Radians() == other.YawRadians.Radians() &&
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

/// <summary>
/// Standing stump record tracking 4-year exponential root-cohesion decay and clonal aspen suckering.
/// Remains strictly unmanaged for binary page storage.
/// </summary>
public struct EcoStump : IEquatable<EcoStump>
{
    private static readonly Fraction Inv255 = Fraction.One / Fraction.Of(255);

    public ulong StableId;
    public ulong SourceTreeStableId;
    public WorldTimeSeconds FelledAtWorldTime;
    public WorldYears AgeAtDeathYears;
    public Meter XMeters;
    public Meter ZMeters;
    public Meter DbhMeters;
    public PlantGuild Guild;
    public byte RootDecayByte;
    /// <summary>Bit 0 = jagged lightning-split stump vs clean-cut player-felled stump.</summary>
    public byte StumpFlags;
    public TreeSpecies Species;

    public readonly Fraction RootDecayFrac => Fraction.Of(RootDecayByte) * Inv255;
    public readonly bool IsLightningSplit => (StumpFlags & 1) != 0;

    public readonly bool Equals(EcoStump other) =>
        StableId == other.StableId &&
        SourceTreeStableId == other.SourceTreeStableId &&
        AgeAtDeathYears.Years() == other.AgeAtDeathYears.Years() &&
        FelledAtWorldTime.Seconds() == other.FelledAtWorldTime.Seconds() &&
        XMeters.Meters() == other.XMeters.Meters() &&
        ZMeters.Meters() == other.ZMeters.Meters() &&
        DbhMeters.Meters() == other.DbhMeters.Meters() &&
        Guild == other.Guild &&
        RootDecayByte == other.RootDecayByte &&
        Species == other.Species &&
        StumpFlags == other.StumpFlags;

    public override readonly bool Equals(object? obj) => obj is EcoStump other && Equals(other);

    public override readonly int GetHashCode() => StableId.GetHashCode();
}

/// <summary>Persisted player tree-felling stamp for bit-exact deterministic replay across backward day jumps.</summary>
public readonly record struct PlayerFellingStamp(
    WorldTimeSeconds WorldTime,
    ulong TreeStableId,
    AngleRad FallYawRadians);

/// <summary>Persisted player stick-pickup stamp for bit-exact deterministic replay across backward day jumps.</summary>
public readonly record struct PlayerStickPickupStamp(
    WorldTimeSeconds WorldTime,
    ulong StickStableId);

/// <summary>Persisted live convective lightning strike stamp for bit-exact compaction/re-materialization and backward-jump reversibility.</summary>
public readonly record struct EcoLightningStrikeStamp(
    WorldTimeSeconds WorldTime,
    ulong StrikeHash,
    CurrentKiloAmps PeakCurrentKiloAmps,
    ulong TargetTreeStableId = 0UL);
