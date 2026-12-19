using System;
using System.Collections.Generic;

namespace MikeSurvival.Model;

/// <summary>Grid index of a centered L3 (54 m x 54 m) unified simulation cell / world cell.</summary>
public readonly record struct CellCoord(int CellX, int CellZ)
{
    public static CellCoord FromWorld(Meter xMeters, Meter zMeters)
    {
        int cx = WorldGrid.WorldToCoord(WorldGridLevel.L3, xMeters);
        int cz = WorldGrid.WorldToCoord(WorldGridLevel.L3, zMeters);
        return new CellCoord(cx, cz);
    }

    public (Meter MinXMeters, Meter MinZMeters) OriginMeters()
        => (WorldGrid.CoordMinMeters(WorldGridLevel.L3, CellX), WorldGrid.CoordMinMeters(WorldGridLevel.L3, CellZ));

    public (Meter CenterXMeters, Meter CenterZMeters) CenterMeters()
        => (WorldGrid.CoordCenterMeters(WorldGridLevel.L3, CellX), WorldGrid.CoordCenterMeters(WorldGridLevel.L3, CellZ));
}

/// <summary>Physical feature archetypes projected from L3 (54 m) ecohydrology cells, geology, and player structures.</summary>
public enum FeatureKind
{
    ConiferTree,
    DeciduousTree,
    DeadfallLog,
    Boulder,
    RockOverhang,
    BrushPatch,
    TrailCairn,
    AnimalSign,
    TreeStump,
    FallenStick,
}

/// <summary>One concrete physical object committed into L3 (54 m) cell state, grounded on <see cref="TerrainField"/>.</summary>
public sealed class WorldFeature
{
    private static readonly Fraction DecayByteScale = Fraction.Of(255);

    public string Id { get; set; } = "";
    public FeatureKind Kind { get; set; }
    public ulong EcoStableId { get; set; }
    public ulong SourceTreeStableId { get; set; }
    public PlantGuild? EcoGuild { get; set; }
    public TreeSpecies Species { get; set; }
    /// <summary>Modeled growth age at sampling or death, distinct from elapsed time since death.</summary>
    public WorldYears AgeYears { get; set; }
    /// <summary>Horizontal X coordinate (m). For <see cref="FeatureKind.DeadfallLog"/>, this is the butt-end (stump) origin.</summary>
    public Meter XMeters { get; set; } = Meter.Zero;
    /// <summary>Horizontal Z coordinate (m). For <see cref="FeatureKind.DeadfallLog"/>, this is the butt-end (stump) origin.</summary>
    public Meter ZMeters { get; set; } = Meter.Zero;
    public Fraction ScaleFrac { get; set; } = Fraction.One;
    public Meter HeightMeters { get; set; } = Meter.Create(2.0);
    public Meter LengthMeters { get; set; } = Meter.Zero;
    public Meter RadiusMeters { get; set; } = Meter.Zero;
    /// <summary>Horizontal orientation angle. For <see cref="FeatureKind.DeadfallLog"/>, trunk extends along <c>(+cos(yaw), +sin(yaw))</c> from the butt end.</summary>
    public AngleRad YawRadians { get; set; } = AngleRad.Zero;
    public Fraction LeanFrac { get; set; } = Fraction.Zero;
    public Fraction DeadnessFrac { get; set; } = Fraction.Zero;
    public byte DecayByte { get; set; }
    /// <summary>Normalized wood decay in <c>[0, 1]</c> derived from <see cref="DecayByte"/>.</summary>
    public Fraction DecayFrac => Fraction.Of(DecayByte) / DecayByteScale;
    public Fraction WoodMoistureFrac { get; set; } = Fraction.Zero;
    public EcoFallenLogSource? FallCause { get; set; }
    public bool IsSnag { get; set; }
    public DeadCrown? CrownAtDeath { get; set; }
    public WorldYears? YearsSinceDeath => CrownAtDeath?.YearsSinceDeathAt(CrownAtDeath.SampleWorldTimeSeconds);
    public WorldYears? YearsSinceFall => CrownAtDeath?.YearsSinceFallAt(CrownAtDeath.SampleWorldTimeSeconds);
    public Fraction RetainedNeedleFrac => CrownAtDeath is null
        ? Fraction.Zero : RetainedNeedleFracAt(CrownAtDeath.SampleWorldTimeSeconds);
    public Fraction RetainedNeedleFracAt(WorldTimeSeconds time) =>
        EcoGuild == PlantGuild.MontanePine && (IsSnag || Kind == FeatureKind.DeadfallLog) && CrownAtDeath is not null
            ? CrownAtDeath.RetainedPineFracAt(time, FallCause) : Fraction.Zero;
    public bool IsLightningScarred { get; set; }
    public bool IsLightningSplit { get; set; }
    public Meter BurialMeters { get; set; } = Meter.Zero;
    public Meter ExposedHeightMeters => Meter.Max(Meter.Zero, HeightMeters - BurialMeters);
    public bool IsExhumedLagBoulder { get; set; }
    public bool IsDepositedRock { get; set; }
    public bool IsCharred => IsLightningScarred || IsLightningSplit;
    public Fraction WindShelterFrac { get; set; } = Fraction.Zero;
    public Fraction RainShelterFrac { get; set; } = Fraction.Zero;
    public MassKg DryFuelKg { get; set; } = MassKg.Zero;
    public MassKg DampFuelKg { get; set; } = MassKg.Zero;
    public VolumeL WaterYieldL { get; set; } = VolumeL.Zero;
    public string Summary { get; set; } = "";
    public bool IsInspected { get; set; }
    public string InspectionDetail { get; set; } = "";
    public Meter CrownRadiusMeters { get; set; } = Meter.Zero;

    public Dictionary<string, object> ToDictionary()
    {
        var d = new Dictionary<string, object>
        {
            ["Id"] = Id,
            ["Kind"] = Kind.ToString(),
            ["EcoStableId"] = EcoStableId,
            ["XMeters"] = SaveCodec.Box(XMeters.Meters()),
            ["ZMeters"] = SaveCodec.Box(ZMeters.Meters()),
            ["ScaleFrac"] = SaveCodec.Box(ScaleFrac),
            ["HeightMeters"] = SaveCodec.Box(HeightMeters.Meters()),
            ["LengthMeters"] = SaveCodec.Box(LengthMeters.Meters()),
            ["RadiusMeters"] = SaveCodec.Box(RadiusMeters.Meters()),
            ["YawRadians"] = SaveCodec.Box(YawRadians.Radians()),
            ["LeanFrac"] = SaveCodec.Box(LeanFrac),
            ["DeadnessFrac"] = SaveCodec.Box(DeadnessFrac),
            ["DecayByte"] = DecayByte,
            ["WoodMoistureFrac"] = SaveCodec.Box(WoodMoistureFrac),
            ["IsSnag"] = IsSnag,
            ["IsLightningScarred"] = IsLightningScarred,
            ["IsLightningSplit"] = IsLightningSplit,
            ["IsDepositedRock"] = IsDepositedRock,
            ["BurialMeters"] = SaveCodec.Box(BurialMeters.Meters()),
            ["IsExhumedLagBoulder"] = IsExhumedLagBoulder,
            ["WindShelterFrac"] = SaveCodec.Box(WindShelterFrac),
            ["RainShelterFrac"] = SaveCodec.Box(RainShelterFrac),
            ["DryFuelKg"] = SaveCodec.Box(DryFuelKg.Kg()),
            ["DampFuelKg"] = SaveCodec.Box(DampFuelKg.Kg()),
            ["WaterYieldL"] = SaveCodec.Box(WaterYieldL.Liters()),
            ["Summary"] = Summary,
            ["IsInspected"] = IsInspected,
            ["InspectionDetail"] = InspectionDetail,
        };
        if (CrownRadiusMeters > Meter.Zero)
            d["CrownRadiusMeters"] = SaveCodec.Box(CrownRadiusMeters.Meters());
        if (SourceTreeStableId != 0UL)
            d["SourceTreeStableId"] = SourceTreeStableId;
        if (CrownAtDeath is DeadCrown crown)
        {
            d["DeathWorldTime"] = SaveCodec.Box(crown.DeathWorldTimeSeconds.Seconds());
            d["CrownSampleWorldTime"] = SaveCodec.Box(crown.SampleWorldTimeSeconds.Seconds());
            d["PreDeathHeightMeters"] = SaveCodec.Box(crown.PreDeathHeightMeters.Meters());
            d["DeadnessAtDeathByte"] = crown.DeadnessAtDeathByte;
            if (crown.FallWorldTimeSeconds is WorldTimeSeconds fall)
                d["FallWorldTime"] = SaveCodec.Box(fall.Seconds());
        }
        if (EcoGuild.HasValue)
            d["EcoGuild"] = EcoGuild.Value.ToString();
        if (Species != TreeSpecies.Unspecified && Enum.GetName(typeof(TreeSpecies), Species) is string speciesName)
            d["Species"] = speciesName;
        if (AgeYears > WorldYears.Zero)
            d["AgeYears"] = SaveCodec.Box(AgeYears.Years());
        if (FallCause.HasValue)
            d["FallCause"] = FallCause.Value.ToString();
        return d;
    }

    public static WorldFeature FromDictionary(Dictionary<string, object> d)
    {
        ulong stableId = SaveCodec.ReadUInt64OrDefault(d, "EcoStableId", 0UL);
        PlantGuild? guild = TryParseDefinedEnum<PlantGuild>(SaveCodec.ReadNullableString(d, "EcoGuild"), out PlantGuild parsedGuild)
            ? parsedGuild
            : null;
        EcoFallenLogSource? fallCause = TryParseDefinedEnum<EcoFallenLogSource>(SaveCodec.ReadNullableString(d, "FallCause"), out EcoFallenLogSource parsedCause)
            ? parsedCause
            : null;
        string? rawSpecies = SaveCodec.ReadNullableString(d, "Species");
        TreeSpecies species = TryParseDefinedEnum<TreeSpecies>(rawSpecies, out TreeSpecies parsedSpecies)
            && Enum.GetName(typeof(TreeSpecies), parsedSpecies) == rawSpecies
            ? parsedSpecies
            : TreeSpecies.Unspecified;

        string? deathTimeKey = SaveCodec.HasNonNullKey(d, "DeathWorldTimeSeconds") ? "DeathWorldTimeSeconds"
            : SaveCodec.HasNonNullKey(d, "DeathWorldTime") ? "DeathWorldTime" : null;
        string? fallTimeKey = SaveCodec.HasNonNullKey(d, "FallWorldTimeSeconds") ? "FallWorldTimeSeconds"
            : SaveCodec.HasNonNullKey(d, "FallWorldTime") ? "FallWorldTime" : null;
        string sampleTimeKey = SaveCodec.HasNonNullKey(d, "CrownSampleWorldTimeSeconds") ? "CrownSampleWorldTimeSeconds"
            : "CrownSampleWorldTime";

        DeadCrown? crownAtDeath = deathTimeKey is not null
            ? new DeadCrown(
                new EcoStemAtDeath(
                    WorldTimeSeconds.Seconds(SaveCodec.ReadFractionOrDefault(d, deathTimeKey, Fraction.Zero)),
                    Meter.Meters(SaveCodec.ReadFractionOrDefault(d, "PreDeathHeightMeters", Fraction.Zero))),
                SaveCodec.ReadByteOrDefault(d, "DeadnessAtDeathByte", 0),
                fallTimeKey is not null
                    ? WorldTimeSeconds.Seconds(SaveCodec.ReadFractionOrDefault(d, fallTimeKey, Fraction.Zero))
                    : null,
                WorldTimeSeconds.Seconds(SaveCodec.ReadFractionOrDefault(d, sampleTimeKey, Fraction.Zero)))
            : null;

        FeatureKind kind = TryParseDefinedEnum<FeatureKind>(SaveCodec.ReadNullableString(d, "Kind"), out FeatureKind parsedKind)
            ? parsedKind
            : FeatureKind.Boulder;

        return new()
        {
            Id = SaveCodec.ReadStringOrDefault(d, "Id", ""),
            Kind = kind,
            EcoStableId = stableId,
            SourceTreeStableId = SaveCodec.ReadUInt64OrDefault(d, "SourceTreeStableId", 0UL),
            EcoGuild = guild,
            Species = species,
            AgeYears = WorldYears.Years(SaveCodec.ReadFractionOrDefault(d, "AgeYears", Fraction.Zero)),
            CrownAtDeath = crownAtDeath,
            XMeters = Meter.Meters(SaveCodec.ReadFractionOrDefault(d, "XMeters", Fraction.Zero)),
            ZMeters = Meter.Meters(SaveCodec.ReadFractionOrDefault(d, "ZMeters", Fraction.Zero)),
            ScaleFrac = SaveCodec.ReadFractionOrDefault(d, "ScaleFrac", Fraction.One),
            CrownRadiusMeters = Meter.Meters(SaveCodec.ReadFractionOrDefault(d, "CrownRadiusMeters", Fraction.Zero)),
            HeightMeters = Meter.Meters(SaveCodec.ReadFractionOrDefault(d, "HeightMeters", Fraction.Of(2.0))),
            LengthMeters = Meter.Meters(SaveCodec.ReadFractionOrDefault(d, "LengthMeters", Fraction.Zero)),
            RadiusMeters = Meter.Meters(SaveCodec.ReadFractionOrDefault(d, "RadiusMeters", Fraction.Zero)),
            YawRadians = AngleRad.Radians(SaveCodec.ReadFractionOrDefault(d, "YawRadians", Fraction.Zero)),
            LeanFrac = SaveCodec.ReadFractionOrDefault(d, "LeanFrac", Fraction.Zero),
            DeadnessFrac = SaveCodec.ReadFractionOrDefault(d, "DeadnessFrac", Fraction.Zero),
            DecayByte = SaveCodec.ReadByteOrDefault(d, "DecayByte", 0),
            WoodMoistureFrac = SaveCodec.ReadFractionOrDefault(d, "WoodMoistureFrac", Fraction.Zero),
            FallCause = fallCause,
            IsSnag = SaveCodec.ReadBooleanOrDefault(d, "IsSnag", false),
            IsLightningScarred = SaveCodec.ReadBooleanOrDefault(d, "IsLightningScarred", false),
            IsLightningSplit = SaveCodec.ReadBooleanOrDefault(d, "IsLightningSplit", false),
            IsDepositedRock = SaveCodec.ReadBooleanOrDefault(d, "IsDepositedRock", false),
            BurialMeters = Meter.Meters(SaveCodec.ReadFractionOrDefault(d, "BurialMeters", Fraction.Zero)),
            IsExhumedLagBoulder = SaveCodec.ReadBooleanOrDefault(d, "IsExhumedLagBoulder", false),
            WindShelterFrac = SaveCodec.ReadFractionOrDefault(d, "WindShelterFrac", Fraction.Zero),
            RainShelterFrac = SaveCodec.ReadFractionOrDefault(d, "RainShelterFrac", Fraction.Zero),
            DryFuelKg = MassKg.Kg(SaveCodec.ReadFractionOrDefault(d, "DryFuelKg", Fraction.Zero)),
            DampFuelKg = MassKg.Kg(SaveCodec.ReadFractionOrDefault(d, "DampFuelKg", Fraction.Zero)),
            WaterYieldL = VolumeL.L(SaveCodec.ReadFractionOrDefault(d, "WaterYieldL", Fraction.Zero)),
            Summary = SaveCodec.ReadStringOrDefault(d, "Summary", ""),
            IsInspected = SaveCodec.ReadBooleanOrDefault(d, "IsInspected", false),
            InspectionDetail = SaveCodec.ReadStringOrDefault(d, "InspectionDetail", ""),
        };
    }

    internal WorldFeature Clone() => new()
    {
        Id = Id,
        Kind = Kind,
        EcoStableId = EcoStableId,
        SourceTreeStableId = SourceTreeStableId,
        EcoGuild = EcoGuild,
        Species = Species,
        AgeYears = AgeYears,
        XMeters = XMeters,
        ZMeters = ZMeters,
        ScaleFrac = ScaleFrac,
        HeightMeters = HeightMeters,
        LengthMeters = LengthMeters,
        RadiusMeters = RadiusMeters,
        YawRadians = YawRadians,
        LeanFrac = LeanFrac,
        DeadnessFrac = DeadnessFrac,
        DecayByte = DecayByte,
        WoodMoistureFrac = WoodMoistureFrac,
        FallCause = FallCause,
        IsSnag = IsSnag,
        CrownAtDeath = CrownAtDeath,
        IsLightningScarred = IsLightningScarred,
        IsLightningSplit = IsLightningSplit,
        BurialMeters = BurialMeters,
        IsExhumedLagBoulder = IsExhumedLagBoulder,
        IsDepositedRock = IsDepositedRock,
        WindShelterFrac = WindShelterFrac,
        RainShelterFrac = RainShelterFrac,
        DryFuelKg = DryFuelKg,
        DampFuelKg = DampFuelKg,
        WaterYieldL = WaterYieldL,
        Summary = Summary,
        IsInspected = IsInspected,
        InspectionDetail = InspectionDetail,
        CrownRadiusMeters = CrownRadiusMeters,
    };

    private static bool TryParseDefinedEnum<TEnum>(string? raw, out TEnum value)
        where TEnum : struct, Enum
    {
        if (raw is not null && Enum.TryParse(raw, out TEnum parsed) && Enum.IsDefined(typeof(TEnum), parsed))
        {
            value = parsed;
            return true;
        }
        value = default;
        return false;
    }
}
