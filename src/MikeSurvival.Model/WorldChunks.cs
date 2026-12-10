using System;
using System.Collections.Generic;
using System.Text;
using System.Threading.Tasks;

namespace MikeSurvival.Model;

/// <summary>Grid index of a 64 m × 64 m unified simulation cell / world chunk.</summary>
public readonly record struct ChunkCoord(int ChunkX, int ChunkZ)
{
    public static ChunkCoord FromWorld(Meter XMeters, Meter ZMeters)
    {
        Meter size = WorldChunkStore.ChunkSizeMeters;
        int cx = (XMeters / size).FloorToInt();
        int cz = (ZMeters / size).FloorToInt();
        return new ChunkCoord(cx, cz);
    }

    public (Meter MinXMeters, Meter MinZMeters) OriginMeters()
    {
        Meter size = WorldChunkStore.ChunkSizeMeters;
        return (size * Fraction.Of(ChunkX), size * Fraction.Of(ChunkZ));
    }

    public (Meter CenterXMeters, Meter CenterZMeters) CenterMeters()
    {
        Meter size = WorldChunkStore.ChunkSizeMeters;
        Fraction half = Fraction.Of(0.5);
        return (size * (Fraction.Of(ChunkX) + half), size * (Fraction.Of(ChunkZ) + half));
    }
}

/// <summary>Physical feature archetypes projected from 64 m ecohydrology cells, geology, and player structures.</summary>
public enum FeatureKind
{
    ConiferTree,
    DeciduousTree,
    DeadfallLog,
    Boulder,
    RockOverhang,
    BrushPatch,
    WaterSeep,
    TrailCairn,
    AnimalSign,
}

/// <summary>Provenance of a committed 64 m cell feature snapshot.</summary>
public enum ChunkDetailLevel
{
    Procedural,
    /// <summary>DEPRECATED (Phase D2): Retained solely until godot/LlmWorldAuthor.cs is deleted.</summary>
    LlmAuthored,
}

/// <summary>One concrete physical object committed into 64 m cell state, grounded on <see cref="TerrainField"/>.</summary>
public sealed class WorldFeature
{
    public string Id { get; set; } = "";
    public FeatureKind Kind { get; set; }
    public ulong EcoStableId { get; set; }
    public PlantGuild? EcoGuild { get; set; }
    public Meter XMeters { get; set; } = Meter.Zero;
    public Meter ZMeters { get; set; } = Meter.Zero;
    public Fraction ScaleFrac { get; set; } = Fraction.One;
    public Meter HeightMeters { get; set; } = Meter.Create(2.0);
    public Fraction YawRadians { get; set; } = Fraction.Zero;
    public Fraction LeanFrac { get; set; } = Fraction.Zero;
    public Fraction DeadnessFrac { get; set; } = Fraction.Zero;
    public Fraction WindShelterFrac { get; set; } = Fraction.Zero;
    public Fraction RainShelterFrac { get; set; } = Fraction.Zero;
    public MassKg DryFuelKg { get; set; } = MassKg.Zero;
    public MassKg DampFuelKg { get; set; } = MassKg.Zero;
    public VolumeL WaterYieldL { get; set; } = VolumeL.Zero;
    public string Summary { get; set; } = "";
    public bool IsInspected { get; set; }
    public string InspectionDetail { get; set; } = "";

    public Dictionary<string, object> ToDictionary() => new()
    {
        ["Id"] = Id,
        ["Kind"] = Kind.ToString(),
        ["XMeters"] = XMeters.Meters(),
        ["ZMeters"] = ZMeters.Meters(),
        ["ScaleFrac"] = ScaleFrac,
        ["HeightMeters"] = HeightMeters.Meters(),
        ["YawRadians"] = YawRadians,
        ["LeanFrac"] = LeanFrac,
        ["DeadnessFrac"] = DeadnessFrac,
        ["WindShelterFrac"] = WindShelterFrac,
        ["RainShelterFrac"] = RainShelterFrac,
        ["DryFuelKg"] = DryFuelKg.Kg(),
        ["DampFuelKg"] = DampFuelKg.Kg(),
        ["WaterYieldL"] = WaterYieldL.Litres(),
        ["Summary"] = Summary,
        ["IsInspected"] = IsInspected,
        ["InspectionDetail"] = InspectionDetail,
    };

    public static WorldFeature FromDictionary(Dictionary<string, object> d) => new()
    {
        Id = Convert.ToString(d["Id"]) ?? "",
        Kind = Enum.TryParse(Convert.ToString(d["Kind"]), out FeatureKind k) ? k : FeatureKind.Boulder,
        XMeters = Meter.Meters(Num(d["XMeters"])),
        ZMeters = Meter.Meters(Num(d["ZMeters"])),
        ScaleFrac = Num(d["ScaleFrac"]),
        HeightMeters = Meter.Meters(Num(d["HeightMeters"])),
        YawRadians = Num(d["YawRadians"]),
        LeanFrac = Num(d["LeanFrac"]),
        DeadnessFrac = Num(d["DeadnessFrac"]),
        WindShelterFrac = Num(d["WindShelterFrac"]),
        RainShelterFrac = Num(d["RainShelterFrac"]),
        DryFuelKg = MassKg.Kg(Num(d["DryFuelKg"])),
        DampFuelKg = MassKg.Kg(Num(d["DampFuelKg"])),
        WaterYieldL = VolumeL.L(Num(d["WaterYieldL"])),
        Summary = Convert.ToString(d["Summary"]) ?? "",
        IsInspected = Convert.ToBoolean(d["IsInspected"]),
        InspectionDetail = Convert.ToString(d["InspectionDetail"]) ?? "",
    };

    private static Fraction Num(object o) => o is Fraction f ? f : Fraction.Of(Convert.ToDouble(o));
}

/// <summary>Persistent state of one 64 m × 64 m unified cell view backed by <see cref="EcohydrologyField"/> and geological landmarks.</summary>
public sealed class ChunkState
{
    public ChunkCoord Coord { get; }
    public ChunkDetailLevel DetailLevel { get; set; }
    public string ZoneSummary { get; set; } = "";
    public List<WorldFeature> Features { get; } = new();
    public int Version { get; internal set; } = 1;
    internal bool IsEcoBacked { get; set; }
    internal int EcoFeatureRevision { get; set; }

    public ChunkState(ChunkCoord Coord, ChunkDetailLevel DetailLevel, string ZoneSummary = "")
    {
        this.Coord = Coord;
        this.DetailLevel = DetailLevel;
        this.ZoneSummary = ZoneSummary;
    }

    public Dictionary<string, object> ToDictionary()
    {
        var list = new List<Dictionary<string, object>>(Features.Count);
        foreach (WorldFeature f in Features)
            list.Add(f.ToDictionary());
        return new()
        {
            ["ChunkX"] = Coord.ChunkX,
            ["ChunkZ"] = Coord.ChunkZ,
            ["DetailLevel"] = DetailLevel.ToString(),
            ["ZoneSummary"] = ZoneSummary,
            ["Features"] = list,
        };
    }

    public static ChunkState FromDictionary(Dictionary<string, object> d)
    {
        var coord = new ChunkCoord(Convert.ToInt32(d["ChunkX"]), Convert.ToInt32(d["ChunkZ"]));
        ChunkDetailLevel level = Enum.TryParse(Convert.ToString(d["DetailLevel"]), out ChunkDetailLevel parsed)
            ? parsed : ChunkDetailLevel.Procedural;
        var state = new ChunkState(coord, level, Convert.ToString(d["ZoneSummary"]) ?? "");
        if (d.TryGetValue("Features", out object? raw) && raw is IEnumerable<Dictionary<string, object>> items)
        {
            foreach (var item in items)
                state.Features.Add(WorldFeature.FromDictionary(item));
        }
        return state;
    }
}

/// <summary>DEPRECATED (Phase D2): Retained solely until godot/LlmWorldAuthor.cs is removed; procedural stand scatter is retired.</summary>
public sealed class ForestStand
{
    private int _stemsPerHectare = 900;
    private Fraction _coniferFrac = Fraction.Of(0.75);
    private Fraction _deadnessFrac = Fraction.Of(0.15);

    public Meter OffsetXMeters { get; set; } = Meter.Create(32.0);
    public Meter OffsetZMeters { get; set; } = Meter.Create(32.0);
    public Meter RadiusMeters { get; set; } = Meter.Create(16.0);

    public int StemsPerHectare
    {
        get => _stemsPerHectare;
        set => _stemsPerHectare = Math.Clamp(value, 0, 1500);
    }

    public Fraction ConiferFrac
    {
        get => _coniferFrac;
        set => _coniferFrac = value.Limit01();
    }

    public Meter MinHeightMeters { get; set; } = Meter.Create(7.5);
    public Meter MaxHeightMeters { get; set; } = Meter.Create(14.5);

    public Fraction DeadnessFrac
    {
        get => _deadnessFrac;
        set => _deadnessFrac = value.Limit01();
    }

    public string Summary { get; set; } = "";
}

/// <summary>DEPRECATED (Phase D2): Retained solely until godot/LlmWorldAuthor.cs is removed; procedural clearings are retired.</summary>
public sealed class ForestClearing
{
    public Meter OffsetXMeters { get; set; } = Meter.Create(32.0);
    public Meter OffsetZMeters { get; set; } = Meter.Create(32.0);
    public Meter RadiusMeters { get; set; } = Meter.Create(6.0);
    public string Summary { get; set; } = "";
}

/// <summary>
/// Store of 64 m × 64 m cell feature snapshots backed directly by <see cref="TerrainField.Ecohydrology"/>
/// (history-grown trees, snags, fallen logs, and woody shrubs), deterministic geological boulders/overhangs,
/// trail cairns, water seeps, and persisted player/test fixture features.
/// </summary>
public sealed class WorldChunkStore
{
    /// <summary>Side length of one square 64 m unified cell in metres.</summary>
    public static Meter ChunkSizeMeters { get; } = WatershedHistoryConstants.SubCellSizeMeters;

    private static readonly Fraction TwoPi = Fraction.Of(Math.PI * 2.0);
    private static readonly Fraction HashInvScale = Fraction.One / Fraction.Of((double)(1UL << 53));
    private static readonly Meter MaxAdjEcoTreeHeightMeters = Meter.Create(28.0);

    private readonly Dictionary<ChunkCoord, ChunkState> _chunks = new();
    private int _revision;

    public int CommittedCount => _chunks.Count;
    public int Revision => _revision;

    public bool TryGet(ChunkCoord coord, out ChunkState? state)
        => _chunks.TryGetValue(coord, out state);

    /// <summary>Stores or updates a 64 m cell feature snapshot (including player or test fixture chunks).</summary>
    public void Commit(ChunkState state)
    {
        if (_chunks.TryGetValue(state.Coord, out ChunkState? existing))
            state.Version = existing.Version + 1;
        else
            state.Version = 1;
        _chunks[state.Coord] = state;
        _revision++;
    }

    /// <summary>Locks close-up inspection findings onto a committed feature permanently.</summary>
    public void RecordInspection(ChunkCoord coord, string featureId, string detail,
        MassKg dryFuelKg, MassKg dampFuelKg, Fraction windShelterFrac,
        Fraction rainShelterFrac, VolumeL waterYieldL)
    {
        if (!_chunks.TryGetValue(coord, out ChunkState? chunk)) return;
        foreach (WorldFeature f in chunk.Features)
        {
            if (!string.Equals(f.Id, featureId, StringComparison.Ordinal)) continue;
            f.IsInspected = true;
            f.InspectionDetail = detail;
            f.DryFuelKg = dryFuelKg;
            f.DampFuelKg = dampFuelKg;
            f.WindShelterFrac = windShelterFrac.Limit01();
            f.RainShelterFrac = rainShelterFrac.Limit01();
            f.WaterYieldL = waterYieldL;
            chunk.Version++;
            _revision++;
            return;
        }
    }

    /// <summary>
    /// Returns an existing 64 m cell view (re-syncing ecohydrology features if felled/recruited)
    /// or builds one directly from <see cref="TerrainField.GetCellFeatures"/> + deterministic geological landmarks.
    /// </summary>
    public ChunkState GetOrCreateProcedural(TerrainField terrain, ChunkCoord coord)
    {
        if (_chunks.TryGetValue(coord, out ChunkState? existing))
        {
            SyncEcoFeaturesIfStale(terrain, existing);
            return existing;
        }
        ChunkState built = BuildEcoCellChunk(terrain, coord);
        Commit(built);
        return built;
    }

    /// <summary>Pre-builds any missing 64 m cells in <paramref name="coords"/> in parallel and commits them deterministically.</summary>
    public void EnsureProceduralBatch(TerrainField terrain, IReadOnlyList<ChunkCoord> coords)
    {
        if (coords == null || coords.Count == 0)
            return;
        var missing = new List<ChunkCoord>(coords.Count);
        var seen = new HashSet<ChunkCoord>();
        for (int i = 0; i < coords.Count; i++)
        {
            ChunkCoord c = coords[i];
            if (!_chunks.ContainsKey(c) && seen.Add(c))
                missing.Add(c);
        }
        if (missing.Count == 0)
            return;
        if (missing.Count == 1)
        {
            Commit(BuildEcoCellChunk(terrain, missing[0]));
            return;
        }
        var built = new ChunkState[missing.Count];
        Parallel.For(0, missing.Count, i => built[i] = BuildEcoCellChunk(terrain, missing[i]));
        for (int i = 0; i < built.Length; i++)
            Commit(built[i]);
    }

    /// <summary>
    /// Refreshes the ecohydrology-sourced trees, shrubs, and fallen logs inside an eco-backed
    /// <see cref="ChunkState"/> whenever <see cref="EcoCellFeaturesView.CellFeatureRevision"/> advances
    /// (for example after player tree felling or gap recruitment), preserving geological rocks and fixtures.
    /// </summary>
    public bool SyncEcoFeaturesIfStale(TerrainField terrain, ChunkState chunk)
    {
        if (!chunk.IsEcoBacked || !terrain.HasEcohydrologyCell(chunk.Coord.ChunkX, chunk.Coord.ChunkZ))
            return false;

        EcoCellFeaturesView eco = terrain.GetCellFeatures(chunk.Coord.ChunkX, chunk.Coord.ChunkZ);
        if (eco.CellFeatureRevision == chunk.EcoFeatureRevision)
            return false;

        chunk.Features.RemoveAll(static f => f.EcoStableId != 0UL);
        AppendEcoCellFeatures(chunk, in eco);
        chunk.EcoFeatureRevision = eco.CellFeatureRevision;
        chunk.Version++;
        _revision++;
        return true;
    }

    /// <summary>Finds the nearest committed feature within MaxRangeMeters of (X, Z).</summary>
    public (ChunkCoord Coord, WorldFeature Feature, Meter DistanceMeters)? FindNearestFeature(
        Meter xMeters, Meter zMeters, Meter maxRangeMeters)
    {
        Fraction maxRange = maxRangeMeters.Meters();
        Fraction bestDistSq = maxRange * maxRange;

        ChunkCoord center = ChunkCoord.FromWorld(xMeters, zMeters);
        (ChunkCoord, WorldFeature, Meter)? best = null;

        for (int dz = -1; dz <= 1; dz++)
        {
            for (int dx = -1; dx <= 1; dx++)
            {
                var c = new ChunkCoord(center.ChunkX + dx, center.ChunkZ + dz);
                if (!_chunks.TryGetValue(c, out ChunkState? chunk)) continue;
                foreach (WorldFeature f in chunk.Features)
                {
                    Fraction fx = (f.XMeters - xMeters).Meters();
                    Fraction fz = (f.ZMeters - zMeters).Meters();
                    Fraction d2 = fx * fx + fz * fz;
                    if (d2 <= bestDistSq)
                    {
                        bestDistSq = d2;
                        best = (c, f, Meter.Meters(d2.Sqrt()));
                    }
                }
            }
        }
        return best;
    }

    /// <summary>Builds a compact geological 4x4 grid summary of a 64 m cell.</summary>
    public string DescribeChunkTelemetry(TerrainField terrain, ChunkCoord coord)
    {
        (Meter minX, Meter minZ) = coord.OriginMeters();
        Meter halfCell = Meter.Create(8.0);
        Meter cellSpan = Meter.Create(16.0);

        Meter minE = Meter.Zero;
        Meter maxE = Meter.Zero;
        bool hasElev = false;
        string[,] cells = new string[4, 4];

        for (int iz = 0; iz < 4; iz++)
        {
            Meter zm = minZ + halfCell + cellSpan * Fraction.Of(iz);
            for (int ix = 0; ix < 4; ix++)
            {
                Meter xm = minX + halfCell + cellSpan * Fraction.Of(ix);
                Meter e = terrain.ElevationAt(xm, zm);
                GradePct s = terrain.SteepnessPctAt(xm, zm);
                string surf = terrain.SurfaceAt(xm, zm);

                if (!hasElev)
                {
                    minE = e;
                    maxE = e;
                    hasElev = true;
                }
                else
                {
                    minE = Meter.Min(minE, e);
                    maxE = Meter.Max(maxE, e);
                }
                cells[iz, ix] = $"[{surf} {e:0}m {s:0}%]";
            }
        }

        (Meter cx, Meter cz) = coord.CenterMeters();
        string aspect = terrain.AspectAt(cx, cz);

        var sb = new StringBuilder();
        sb.Append($"Chunk ({coord.ChunkX},{coord.ChunkZ}), 64x64 m, aspect {aspect}, elev {minE:0.0}..{maxE:0.0} m.\n");
        sb.Append("4x4 terrain grid (16x16 m cells, cols X=[0..16,16..32,32..48,48..64]):\n");
        string[] zLabels = { "Z 0..16:", "Z 16..32:", "Z 32..48:", "Z 48..64:" };
        for (int iz = 0; iz < 4; iz++)
        {
            sb.Append(zLabels[iz]);
            for (int ix = 0; ix < 4; ix++)
            {
                sb.Append(' ');
                sb.Append(cells[iz, ix]);
            }
            if (iz < 3) sb.Append('\n');
        }
        return sb.ToString();
    }

    public Dictionary<string, object> ToDictionary()
    {
        var list = new List<Dictionary<string, object>>(_chunks.Count);
        foreach (ChunkState chunk in _chunks.Values)
            list.Add(chunk.ToDictionary());
        return new() { ["Chunks"] = list };
    }

    public static WorldChunkStore FromDictionary(Dictionary<string, object> d)
    {
        var store = new WorldChunkStore();
        if (d.TryGetValue("Chunks", out object? raw) && raw is IEnumerable<Dictionary<string, object>> list)
        {
            foreach (var item in list)
                store.Commit(ChunkState.FromDictionary(item));
        }
        return store;
    }

    /// <summary>DEPRECATED (Phase D2): Procedural stand expansion is retired; trees come from <see cref="TerrainField.GetCellFeatures"/>.</summary>
    public static void ExpandForestStands(
        TerrainField terrain,
        ChunkState state,
        IReadOnlyList<ForestStand> stands,
        IReadOnlyList<ForestClearing> clearings)
    {
        if (terrain is null || state is null)
            return;
        EcoCellFeaturesView eco = terrain.GetCellFeatures(state.Coord.ChunkX, state.Coord.ChunkZ);
        AppendEcoCellFeatures(state, in eco);
        state.IsEcoBacked = true;
        state.EcoFeatureRevision = eco.CellFeatureRevision;
    }

    public static Meter EstimateRockLandmarkRadiusMeters(FeatureKind kind, Meter heightMeters, Fraction scaleFrac)
    {
        if (kind == FeatureKind.Boulder)
        {
            Fraction h = Fraction.Max(Fraction.Of(0.55), heightMeters.Meters());
            Fraction s = Fraction.Max(Fraction.Of(0.5), scaleFrac);
            Fraction span = Fraction.Max(h * Fraction.Of(2.4 * 1.15), s * Fraction.Of(1.4));
            return Meter.Meters(Fraction.Max(Fraction.Of(0.75), span * Fraction.Of(0.71)));
        }
        if (kind == FeatureKind.RockOverhang)
        {
            Fraction h = Fraction.Max(Fraction.Of(2.0), heightMeters.Meters());
            Fraction s = Fraction.Max(Fraction.Of(0.5), scaleFrac);
            return Meter.Meters(Fraction.Max(Fraction.Of(1.6), h * Fraction.Of(1.65)) + Fraction.Of(0.35) * s);
        }
        return Meter.Zero;
    }

    public static Meter EstimateTreeTrunkClearanceRadiusMeters(Meter heightMeters)
        => Meter.Meters(Fraction.Max(Fraction.Of(0.45), Fraction.Of(0.146) * Fraction.Max(Fraction.One, heightMeters.Meters())));

    public static Fraction ClonalAspenThreshold { get; } = Fraction.Of(0.35);

    public static bool IsWaterOrCarvedBedForWoody(TerrainField terrain, Meter xm, Meter zm)
        => !terrain.IsClearOfFluvialChannel(xm, zm, Meter.Create(1.0));

    public static bool IsAspenSiteClearOfRockslide(TerrainField terrain, Meter xm, Meter zm)
    {
        terrain.SampleSite(xm, zm, out _, out GradePct slopePct, out _, out string s0);
        if (s0 is "gravel" or "rock" or "snow" or "road" or "mud" or "sand")
            return false;
        if (slopePct >= GradePct.Pct(24.0))
            return false;

        Meter probe = Meter.Create(3.5);
        if (terrain.SurfaceAt(xm + probe, zm) is "gravel" or "rock") return false;
        if (terrain.SurfaceAt(xm - probe, zm) is "gravel" or "rock") return false;
        if (terrain.SurfaceAt(xm, zm + probe) is "gravel" or "rock") return false;
        if (terrain.SurfaceAt(xm, zm - probe) is "gravel" or "rock") return false;
        return true;
    }

    /// <summary>
    /// DEPRECATED (Phase D2): Retained until TerrainStreamer3D far-ring reads <see cref="EcoCellFeaturesView.AspenLai"/> directly.
    /// Reads emergent aspen LAI share from <see cref="TerrainField.GetCellFeatures"/>.
    /// </summary>
    public static Fraction SampleClonalAspenAffinity(TerrainField terrain, Meter worldXMeters, Meter worldZMeters)
    {
        int subX = WatershedHistoryConstants.WorldToSubCoord(worldXMeters);
        int subZ = WatershedHistoryConstants.WorldToSubCoord(worldZMeters);
        EcoCellFeaturesView eco = terrain.GetCellFeatures(subX, subZ, materializeIfCompacted: false);
        Fraction totalTreeLai = (eco.ConiferLai + eco.AspenLai).Index();
        if (totalTreeLai <= Fraction.Of(0.05))
            return Fraction.Zero;
        return (eco.AspenLai.Index() / totalTreeLai).Limit01();
    }

    /// <summary>
    /// DEPRECATED (Phase D2): Retained solely until godot/TerrainStreamer3D.cs far-ring impostors switch to
    /// <see cref="EcoCellFeaturesView.AspenLai"/> directly.
    /// </summary>
    public static Fraction SampleClonalAspenAffinity(
        int seed, Meter worldXMeters, Meter worldZMeters, GradePct slopePct, Fraction wetnessFrac)
    {
        Fraction clampedSlope = slopePct.Percent().LimitTo(Fraction.Of(3.0), Fraction.Of(24.0));
        Fraction benchBias = (Fraction.Of(13.0) - clampedSlope) * Fraction.Of(0.008);
        Fraction moistBias = (wetnessFrac > Fraction.Of(0.02) && wetnessFrac <= Fraction.Of(0.35))
            ? Fraction.Of(0.18)
            : Fraction.Zero;
        ulong h = HashCoordSeed(unchecked((ulong)(uint)seed), (worldXMeters / Meter.Create(256.0)).FloorToInt(), (worldZMeters / Meter.Create(256.0)).FloorToInt());
        return (HashUnit(h, 41UL) * Fraction.Of(0.55) + benchBias + moistBias).Limit01();
    }

    private static ChunkState BuildEcoCellChunk(TerrainField terrain, ChunkCoord coord)
    {
        (Meter minX, Meter minZ) = coord.OriginMeters();
        (Meter cx, Meter cz) = coord.CenterMeters();
        Meter size = ChunkSizeMeters;

        EcoCellFeaturesView eco = terrain.GetCellFeatures(coord.ChunkX, coord.ChunkZ);
        string centerSurf = terrain.SurfaceAt(cx, cz);
        Meter centerElev = terrain.ElevationAt(cx, cz);

        var chunk = new ChunkState(coord, ChunkDetailLevel.Procedural,
            $"{centerSurf} slope around {centerElev:0} m elevation")
        {
            IsEcoBacked = true,
            EcoFeatureRevision = eco.CellFeatureRevision,
        };

        // 1. Project real history-grown EcoTree, EcoShrubPatch, and EcoFallenLog records directly.
        AppendEcoCellFeatures(chunk, in eco);

        // 2. Place deterministic geological landmarks (boulders, rock overhangs, trail cairns,
        //    water seeps, animal sign) strictly clear of fluvial channels, chunk border tree halos,
        //    and all history-grown EcoTree trunks (zero System.Random, zero procedural woody scatter).
        ReadOnlySpan<EcoTree> ecoTrees = eco.Trees.Span;
        int maxLandmarks = centerSurf == "snow" ? 12 : (centerSurf == "rock" || centerElev >= Meter.Create(165.0)) ? 18 : 14;
        int attempts = 64;
        int placed = 0;
        Meter landmarkMargin = Meter.Create(3.0);
        Meter landmarkSpan = size - Meter.Create(6.0);
        Fraction minLandmarkDistSq = Fraction.Of(9.0);
        Meter maxAdjTrunkRadius = EstimateTreeTrunkClearanceRadiusMeters(MaxAdjEcoTreeHeightMeters);
        ulong baseHash = HashCoordSeed(terrain.WorldSeed, coord.ChunkX, coord.ChunkZ);
        var placedLandmarks = new List<(Meter X, Meter Z, Meter RockRadius)>(maxLandmarks);

        for (int i = 0; i < attempts && placed < maxLandmarks; i++)
        {
            ulong h = ModelMath.SplitMix64(baseHash ^ ((ulong)(uint)i * 0x9E3779B97F4A7C15UL));
            Meter xm = minX + landmarkMargin + landmarkSpan * HashUnit(h, 1UL);
            Meter zm = minZ + landmarkMargin + landmarkSpan * HashUnit(h, 2UL);
            string surf = terrain.SurfaceAt(xm, zm);
            GradePct slopePct = terrain.SteepnessPctAt(xm, zm);

            if (surf == "road")
            {
                if (HashUnit(h, 3UL) < Fraction.Of(0.16))
                {
                    bool roadCrowded = false;
                    for (int k = 0; k < placedLandmarks.Count; k++)
                    {
                        Fraction dx = (placedLandmarks[k].X - xm).Meters();
                        Fraction dz = (placedLandmarks[k].Z - zm).Meters();
                        if (dx * dx + dz * dz < minLandmarkDistSq) { roadCrowded = true; break; }
                    }
                    if (roadCrowded) continue;

                    chunk.Features.Add(new WorldFeature
                    {
                        Id = $"{coord.ChunkX}_{coord.ChunkZ}_geo_{placed}",
                        Kind = FeatureKind.TrailCairn,
                        XMeters = xm,
                        ZMeters = zm,
                        ScaleFrac = Fraction.Of(0.85) + HashUnit(h, 4UL) * Fraction.Of(0.35),
                        HeightMeters = Meter.Create(0.9) + Meter.Create(0.4) * HashUnit(h, 5UL),
                        YawRadians = HashUnit(h, 6UL) * TwoPi,
                        Summary = "Stacked stone trail cairn along the old track.",
                    });
                    placedLandmarks.Add((xm, zm, Meter.Zero));
                    placed++;
                }
                continue;
            }

            WorldFeature? feature = PickGeologicalLandmarkForSite(coord, placed, xm, zm, surf, slopePct, h);
            if (feature is null) continue;

            Meter candRockRadius = EstimateRockLandmarkRadiusMeters(feature.Kind, feature.HeightMeters, feature.ScaleFrac);
            if (candRockRadius > Meter.Zero)
            {
                if (!terrain.IsClearOfFluvialChannel(xm, zm, candRockRadius))
                    continue;

                // Keep rock landmarks inside chunk borders by (candRockRadius + maxAdjTrunkRadius) so
                // no rock can ever overlap an EcoTree trunk in an adjacent 64 m cell.
                Meter edgeClear = candRockRadius + maxAdjTrunkRadius + Meter.Create(0.10);
                if (xm < minX + edgeClear || xm > minX + size - edgeClear
                    || zm < minZ + edgeClear || zm > minZ + size - edgeClear)
                    continue;

                // Keep rock landmarks strictly clear of every history-grown EcoTree trunk in this cell.
                bool hitsTree = false;
                for (int tIdx = 0; tIdx < ecoTrees.Length; tIdx++)
                {
                    ref readonly EcoTree t = ref ecoTrees[tIdx];
                    Meter trunkR = EstimateTreeTrunkClearanceRadiusMeters(t.HeightMeters);
                    Fraction minDist = (candRockRadius + trunkR).Meters();
                    Fraction dx = (t.XMeters - xm).Meters();
                    Fraction dz = (t.ZMeters - zm).Meters();
                    if (dx * dx + dz * dz < minDist * minDist)
                    {
                        hitsTree = true;
                        break;
                    }
                }
                if (hitsTree) continue;
            }

            bool crowded = false;
            for (int k = 0; k < placedLandmarks.Count; k++)
            {
                Fraction dx = (placedLandmarks[k].X - xm).Meters();
                Fraction dz = (placedLandmarks[k].Z - zm).Meters();
                Fraction minSpacing = Fraction.Of(3.0).Max((candRockRadius + placedLandmarks[k].RockRadius).Meters());
                if (dx * dx + dz * dz < minSpacing * minSpacing) { crowded = true; break; }
            }
            if (crowded) continue;

            chunk.Features.Add(feature);
            placedLandmarks.Add((xm, zm, candRockRadius));
            placed++;
        }

        return chunk;
    }

    private static void AppendEcoCellFeatures(ChunkState chunk, in EcoCellFeaturesView eco)
    {
        ReadOnlySpan<EcoTree> trees = eco.Trees.Span;
        for (int i = 0; i < trees.Length; i++)
        {
            ref readonly EcoTree t = ref trees[i];
            bool isConifer = t.Guild is PlantGuild.SubalpineConifer or PlantGuild.MontanePine;
            Meter nominalCrown = t.HeightMeters * Fraction.Of(0.21);
            Fraction scale = nominalCrown > Meter.Create(0.05)
                ? (t.CrownRadiusMeters / nominalCrown).LimitTo(Fraction.Of(0.45), Fraction.Of(1.95))
                : Fraction.One;
            Fraction deadness = t.DeadnessFrac;
            Fraction live = (Fraction.One - deadness).Limit01();
            Fraction windShelter = isConifer
                ? (Fraction.Of(0.18) + live * Fraction.Of(0.28) * Fraction.Min(Fraction.Of(1.2), scale)).LimitTo(Fraction.Of(0.10), Fraction.Of(0.55))
                : (Fraction.Of(0.10) + live * Fraction.Of(0.16)).LimitTo(Fraction.Of(0.05), Fraction.Of(0.35));
            Fraction rainShelter = isConifer
                ? (live * Fraction.Of(0.34)).LimitTo(Fraction.Zero, Fraction.Of(0.45))
                : (live * Fraction.Of(0.18)).LimitTo(Fraction.Zero, Fraction.Of(0.25));
            MassKg dryFuel = MassKg.Kg((t.WoodyBiomassKg.Kg() * (Fraction.Of(0.12) + Fraction.Of(0.55) * deadness)).LimitTo(Fraction.Of(0.2), Fraction.Of(25.0)));
            MassKg dampFuel = MassKg.Kg((t.WoodyBiomassKg.Kg() * (Fraction.Of(0.45) - Fraction.Of(0.25) * deadness)).LimitTo(Fraction.Of(0.2), Fraction.Of(25.0)));

            string summary = t.IsDead
                ? (isConifer ? "Standing dead conifer snag with brittle branches." : "Standing dead aspen trunk with pale peeling bark.")
                : t.Guild switch
                {
                    PlantGuild.SubalpineConifer => "Engelmann spruce / subalpine fir grown from cell history.",
                    PlantGuild.MontanePine => "Colorado montane pine rooted in upland regolith.",
                    _ => "Colorado quaking aspen stem with pale bark.",
                };

            chunk.Features.Add(new WorldFeature
            {
                Id = $"{chunk.Coord.ChunkX}_{chunk.Coord.ChunkZ}_eco_t_{t.StableId:x}",
                Kind = isConifer ? FeatureKind.ConiferTree : FeatureKind.DeciduousTree,
                EcoStableId = t.StableId,
                EcoGuild = t.Guild,
                XMeters = t.XMeters,
                ZMeters = t.ZMeters,
                ScaleFrac = scale,
                HeightMeters = t.HeightMeters,
                YawRadians = t.YawRad.Radians(),
                LeanFrac = t.LeanFrac,
                DeadnessFrac = deadness,
                WindShelterFrac = windShelter,
                RainShelterFrac = rainShelter,
                DryFuelKg = dryFuel,
                DampFuelKg = dampFuel,
                Summary = summary,
            });
        }

        ReadOnlySpan<EcoShrubPatch> shrubs = eco.Shrubs.Span;
        for (int i = 0; i < shrubs.Length; i++)
        {
            ref readonly EcoShrubPatch s = ref shrubs[i];
            Fraction scale = (s.CrownRadiusMeters / Meter.Create(1.1)).LimitTo(Fraction.Of(0.5), Fraction.Of(2.0));
            bool isRiparian = s.Guild == PlantGuild.RiparianShrub;
            chunk.Features.Add(new WorldFeature
            {
                Id = $"{chunk.Coord.ChunkX}_{chunk.Coord.ChunkZ}_eco_s_{s.StableId:x}",
                Kind = FeatureKind.BrushPatch,
                EcoStableId = s.StableId,
                EcoGuild = s.Guild,
                XMeters = s.XMeters,
                ZMeters = s.ZMeters,
                ScaleFrac = scale,
                HeightMeters = s.HeightMeters,
                YawRadians = HashUnit(s.StableId, 7UL) * TwoPi,
                DeadnessFrac = s.DeadnessFrac,
                DryFuelKg = isRiparian ? MassKg.Kg(Fraction.Of(0.4)) : MassKg.Kg(Fraction.Of(1.2)),
                DampFuelKg = isRiparian ? MassKg.Kg(Fraction.Of(2.2)) : MassKg.Kg(Fraction.Of(0.8)),
                Summary = isRiparian
                    ? "Riparian willow and alder thicket stabilizing the moist bank."
                    : "Dry upland sagebrush and currant shrub patch.",
            });
        }

        ReadOnlySpan<EcoFallenLog> logs = eco.FallenLogs.Span;
        for (int i = 0; i < logs.Length; i++)
        {
            ref readonly EcoFallenLog lg = ref logs[i];
            Fraction scale = (lg.LengthMeters / Meter.Create(3.6)).LimitTo(Fraction.Of(0.6), Fraction.Of(2.2));
            Meter diam = Meter.Max(Meter.Create(0.20), lg.RadiusMeters * Fraction.Of(2.0));
            chunk.Features.Add(new WorldFeature
            {
                Id = $"{chunk.Coord.ChunkX}_{chunk.Coord.ChunkZ}_eco_l_{lg.StableId:x}",
                Kind = FeatureKind.DeadfallLog,
                EcoStableId = lg.StableId,
                EcoGuild = lg.Guild,
                XMeters = lg.XMeters,
                ZMeters = lg.ZMeters,
                ScaleFrac = scale,
                HeightMeters = diam,
                YawRadians = lg.FallYawRad.Radians(),
                DeadnessFrac = Fraction.One,
                WindShelterFrac = Fraction.Of(0.25),
                DryFuelKg = lg.DryFuelKg,
                DampFuelKg = lg.DampFuelKg,
                Summary = lg.Source == EcoFallenLogSource.PlayerFelled
                    ? "Felled timber trunk resting beside its fresh stump."
                    : "Wind-thrown or toppled snag trunk with harvestable timber.",
            });
        }
    }

    private static WorldFeature? PickGeologicalLandmarkForSite(
        ChunkCoord coord, int index, Meter xm, Meter zm,
        string surf, GradePct slopePct, ulong h)
    {
        string id = $"{coord.ChunkX}_{coord.ChunkZ}_geo_{index}";
        Fraction yaw = HashUnit(h, 11UL) * TwoPi;
        Fraction r = HashUnit(h, 12UL);

        if (surf == "snow")
        {
            if (r > Fraction.Of(0.36)) return null;
            return new WorldFeature
            {
                Id = id,
                Kind = FeatureKind.Boulder,
                XMeters = xm,
                ZMeters = zm,
                ScaleFrac = Fraction.Of(0.9) + HashUnit(h, 13UL) * Fraction.Of(1.1),
                HeightMeters = Meter.Create(1.1) + Meter.Create(1.4) * HashUnit(h, 14UL),
                YawRadians = yaw,
                WindShelterFrac = Fraction.Of(0.35),
                Summary = "Wind-scoured alpine boulder breaking through the snowpack.",
            };
        }

        if (surf == "rock" || surf == "gravel")
        {
            if (surf == "rock" && slopePct >= GradePct.Pct(20.0) && r < Fraction.Of(0.12))
            {
                return new WorldFeature
                {
                    Id = id,
                    Kind = FeatureKind.RockOverhang,
                    XMeters = xm,
                    ZMeters = zm,
                    ScaleFrac = Fraction.Of(1.1) + HashUnit(h, 13UL) * Fraction.Of(0.9),
                    HeightMeters = Meter.Create(2.1) + Meter.Create(1.2) * HashUnit(h, 14UL),
                    YawRadians = yaw,
                    WindShelterFrac = Fraction.Of(0.55) + HashUnit(h, 15UL) * Fraction.Of(0.25),
                    RainShelterFrac = Fraction.Of(0.50) + HashUnit(h, 16UL) * Fraction.Of(0.30),
                    Summary = "Fractured rock ledge offering partial overhead shelter.",
                };
            }
            if (r < Fraction.Of(0.82))
            {
                return new WorldFeature
                {
                    Id = id,
                    Kind = FeatureKind.Boulder,
                    XMeters = xm,
                    ZMeters = zm,
                    ScaleFrac = Fraction.Of(0.75) + HashUnit(h, 13UL) * Fraction.Of(1.25),
                    HeightMeters = Meter.Create(0.9) + Meter.Create(1.6) * HashUnit(h, 14UL),
                    YawRadians = yaw,
                    WindShelterFrac = Fraction.Of(0.30) + HashUnit(h, 15UL) * Fraction.Of(0.25),
                    Summary = "Angular talus boulder settled on the rocky slope.",
                };
            }
            return null;
        }

        if (surf == "mud" || surf == "sand")
        {
            if (r < Fraction.Of(0.35))
            {
                return new WorldFeature
                {
                    Id = id,
                    Kind = FeatureKind.WaterSeep,
                    XMeters = xm,
                    ZMeters = zm,
                    ScaleFrac = Fraction.Of(0.9) + HashUnit(h, 13UL) * Fraction.Of(0.8),
                    HeightMeters = Meter.Create(0.15),
                    YawRadians = yaw,
                    WaterYieldL = VolumeL.L(Fraction.Of(1.5) + HashUnit(h, 14UL) * Fraction.Of(3.5)),
                    Summary = "Shallow meltwater seep pooling in the valley draw.",
                };
            }
            if (r < Fraction.Of(0.65))
            {
                return new WorldFeature
                {
                    Id = id,
                    Kind = FeatureKind.AnimalSign,
                    XMeters = xm,
                    ZMeters = zm,
                    ScaleFrac = Fraction.One,
                    HeightMeters = Meter.Create(0.2),
                    YawRadians = yaw,
                    Summary = "Hoofprints pressed into the soft bank heading along the draw.",
                };
            }
            return null;
        }

        // Grass and dirt slopes: geological glacial erratics and game sign only (woody vegetation comes from EcohydrologyField).
        if (r < Fraction.Of(0.55))
        {
            return new WorldFeature
            {
                Id = id,
                Kind = FeatureKind.Boulder,
                XMeters = xm,
                ZMeters = zm,
                ScaleFrac = Fraction.Of(0.75) + HashUnit(h, 13UL) * Fraction.Of(0.85),
                HeightMeters = Meter.Create(0.9) + Meter.Create(1.1) * HashUnit(h, 14UL),
                YawRadians = yaw,
                WindShelterFrac = Fraction.Of(0.25),
                Summary = "Mossy glacial erratic half-sunk in the turf.",
            };
        }
        if (r < Fraction.Of(0.75))
        {
            return new WorldFeature
            {
                Id = id,
                Kind = FeatureKind.AnimalSign,
                XMeters = xm,
                ZMeters = zm,
                ScaleFrac = Fraction.One,
                HeightMeters = Meter.Create(0.2),
                YawRadians = yaw,
                Summary = "Game trail scuffs and droppings through the woodland duff.",
            };
        }
        return null;
    }

    private static ulong HashCoordSeed(ulong worldSeed, int chunkX, int chunkZ)
    {
        unchecked
        {
            ulong h = worldSeed * 0x9E3779B97F4A7C15UL;
            h ^= (ulong)(uint)chunkX * 0xBF58476D1CE4E5B9UL;
            h ^= (ulong)(uint)chunkZ * 0x94D049BB133111EBUL;
            return ModelMath.SplitMix64(h);
        }
    }

    private static Fraction HashUnit(ulong h, ulong salt)
    {
        ulong m = ModelMath.SplitMix64(h ^ (salt * 0x9E3779B97F4A7C15UL));
        return Fraction.Of(m >> 11) * HashInvScale;
    }
}
