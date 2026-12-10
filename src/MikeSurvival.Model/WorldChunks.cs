using System;
using System.Collections.Generic;
using System.Text;
using System.Threading.Tasks;

namespace MikeSurvival.Model;

/// <summary>Grid index of a 64 m × 64 m world chunk.</summary>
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

/// <summary>Parametric physical feature archetypes that both procedural fallback
/// and LLM world authoring can compose inside a chunk.</summary>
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

/// <summary>Authoring provenance of a committed chunk.</summary>
public enum ChunkDetailLevel
{
    Procedural,
    LlmAuthored,
}

/// <summary>One concrete physical object committed into chunk state, grounded
/// on <see cref="TerrainField"/> with survival properties and optional
/// close-up inspection detail.</summary>
public sealed class WorldFeature
{
    public string Id { get; set; } = "";
    public FeatureKind Kind { get; set; }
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

/// <summary>Persistent state of one 64 m × 64 m chunk once observed or authored.</summary>
public sealed class ChunkState
{
    public ChunkCoord Coord { get; }
    public ChunkDetailLevel DetailLevel { get; set; }
    public string ZoneSummary { get; set; } = "";
    public List<WorldFeature> Features { get; } = new();
    public int Version { get; internal set; } = 1;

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

/// <summary>One circular forest stand specification expanded into individual trees
/// inside a 64 m × 64 m chunk.</summary>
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

/// <summary>One natural woodland gap or windthrow clearing where stand trees are suppressed.</summary>
public sealed class ForestClearing
{
    public Meter OffsetXMeters { get; set; } = Meter.Create(32.0);
    public Meter OffsetZMeters { get; set; } = Meter.Create(32.0);
    public Meter RadiusMeters { get; set; } = Meter.Create(6.0);
    public string Summary { get; set; } = "";
}

/// <summary>
/// Persistent store of committed chunks in an infinite world. Holds only chunks
/// that have been observed, procedurally populated, or LLM-authored; supports
/// deterministic procedural fallback, telemetry summarization for LLM prompts,
/// nearby feature inspection lookup, and dictionary persistence.
/// </summary>
public sealed class WorldChunkStore
{
    /// <summary>Side length of one square chunk in metres.</summary>
    public static Meter ChunkSizeMeters { get; } = Meter.Create(64.0);

    private static readonly Fraction Pi = Fraction.Of(Math.PI);
    private static readonly Fraction TwoPi = Fraction.Of(Math.PI * 2.0);

    private readonly Dictionary<ChunkCoord, ChunkState> _chunks = new();
    private int _revision;

    public int CommittedCount => _chunks.Count;
    public int Revision => _revision;

    public bool TryGet(ChunkCoord coord, out ChunkState? state)
        => _chunks.TryGetValue(coord, out state);

    /// <summary>Stores or upgrades a chunk in world state (e.g. from procedural to LLM-authored).</summary>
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

    /// <summary>Returns an existing chunk or commits a deterministic procedural
    /// ecological fallback chunk immediately so rendering never waits on I/O.</summary>
    public ChunkState GetOrCreateProcedural(TerrainField terrain, ChunkCoord coord)
    {
        if (_chunks.TryGetValue(coord, out ChunkState? existing))
            return existing;
        ChunkState built = BuildProceduralChunk(terrain, coord);
        Commit(built);
        return built;
    }

    /// <summary>Pre-builds any missing procedural chunks in <paramref name="coords"/> in parallel
    /// and commits them deterministically in input order.</summary>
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
            Commit(BuildProceduralChunk(terrain, missing[0]));
            return;
        }
        var built = new ChunkState[missing.Count];
        Parallel.For(0, missing.Count, i => built[i] = BuildProceduralChunk(terrain, missing[i]));
        for (int i = 0; i < built.Length; i++)
            Commit(built[i]);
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

    /// <summary>Builds a compact geological 4x4 grid and neighborhood summary of
    /// a chunk for LLM zone authoring prompts.</summary>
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

        // Include committed neighbors so ecological transitions stay coherent across borders.
        var neighborNotes = new List<string>();
        int[] offs = { -1, 0, 1 };
        foreach (int dz in offs)
        {
            foreach (int dx in offs)
            {
                if (dx == 0 && dz == 0) continue;
                var n = new ChunkCoord(coord.ChunkX + dx, coord.ChunkZ + dz);
                if (_chunks.TryGetValue(n, out ChunkState? nc) && nc.ZoneSummary.Length > 0)
                    neighborNotes.Add($"({dx:+0;-0;0},{dz:+0;-0;0}): {nc.ZoneSummary}");
            }
        }
        if (neighborNotes.Count > 0)
        {
            sb.Append("\nNearby committed zones: ");
            sb.Append(string.Join(" | ", neighborNotes.GetRange(0, Math.Min(4, neighborNotes.Count))));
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

    /// <summary>Expands circular <see cref="ForestStand"/> specifications into
    /// non-overlapping multi-age trees while respecting <see cref="ForestClearing"/>
    /// gaps, terrain surfaces, slope/treeline thinning, and existing landmarks.</summary>
    public static void ExpandForestStands(
        TerrainField terrain,
        ChunkState state,
        IReadOnlyList<ForestStand> stands,
        IReadOnlyList<ForestClearing> clearings)
    {
        if (stands is null || stands.Count == 0)
            return;

        Meter cellSize = Meter.Create(2.2);
        Fraction minConiferSpacingSq = Fraction.Of(2.1 * 2.1);
        Fraction minAspenSpacingSq = Fraction.Of(1.20 * 1.20);
        Fraction minLandmarkClearanceSq = Fraction.Of(2.4 * 2.4);
        const int maxExpandedTreesPerChunk = 460;
        const byte gridLandmark = 0;
        const byte gridConifer = 1;
        const byte gridDeciduous = 2;

        (Meter minX, Meter minZ) = state.Coord.OriginMeters();
        Meter size = ChunkSizeMeters;
        Meter minCoord = Meter.Create(0.35);
        Meter maxCoord = size - Meter.Create(0.35);

        var grid = new Dictionary<(int Gx, int Gz), List<(Meter Ox, Meter Oz, byte Kind)>>();
        var rockClearances = new List<(Meter Ox, Meter Oz, Meter RadiusMeters)>();
        int existingTrees = 0;
        foreach (WorldFeature f in state.Features)
        {
            Meter fx = f.XMeters - minX;
            Meter fz = f.ZMeters - minZ;
            byte gridKind = f.Kind switch
            {
                FeatureKind.ConiferTree => gridConifer,
                FeatureKind.DeciduousTree => gridDeciduous,
                _ => gridLandmark,
            };
            if (gridKind != gridLandmark) existingTrees++;
            AddToSpatialGrid(grid, cellSize, fx, fz, gridKind);

            Meter rockR = EstimateRockLandmarkRadiusMeters(f.Kind, f.HeightMeters, f.ScaleFrac);
            if (rockR > Meter.Zero)
                rockClearances.Add((fx, fz, rockR));
        }

        int expandedTrees = 0;
        int standIdCounter = existingTrees;
        Fraction half = Fraction.Of(0.5);

        var cursors = new List<StandExpansionCursor>(stands.Count);
        for (int sIdx = 0; sIdx < stands.Count; sIdx++)
        {
            ForestStand stand = stands[sIdx];
            Meter standOx = stand.OffsetXMeters;
            Meter standOz = stand.OffsetZMeters;
            Meter radius = stand.RadiusMeters.LimitTo(Meter.Create(1.0), Meter.Create(40.0));
            int stemsPerHa = Math.Clamp(stand.StemsPerHectare, 0, 1500);
            if (stemsPerHa <= 0) continue;

            Fraction coniferFrac = stand.ConiferFrac.Limit01();
            Fraction deadFrac = stand.DeadnessFrac.Limit01();
            Meter minH = stand.MinHeightMeters.LimitTo(Meter.Create(3.5), Meter.Create(14.0));
            Meter maxH = stand.MaxHeightMeters.LimitTo(minH + Meter.Create(0.5), Meter.Create(17.5));
            bool isAspenGrove = coniferFrac < Fraction.Of(0.45);
            Fraction densityBoost = isAspenGrove ? Fraction.Of(1.45) : Fraction.One;

            Fraction inChunkFrac = EstimateDiskInChunkFraction(standOx, standOz, radius, minCoord, maxCoord);
            if (inChunkFrac <= Fraction.Zero) continue;

            Fraction radiusM = radius.Meters();
            Fraction areaHa = Pi * radiusM * radiusM / Fraction.Of(10000.0);
            int diskTarget = (int)(areaHa * Fraction.Of(stemsPerHa) * densityBoost).RoundToLong();
            int inChunkTarget = (int)(Fraction.Of(diskTarget) * inChunkFrac).RoundToLong();
            if (inChunkTarget <= 0) continue;

            int maxAttempts = Math.Min(1400, Math.Max(diskTarget * 2, inChunkTarget * 2 + 16));
            cursors.Add(new StandExpansionCursor
            {
                StandIndex = sIdx,
                StandOx = standOx,
                StandOz = standOz,
                Radius = radius,
                ConiferFrac = coniferFrac,
                DeadFrac = deadFrac,
                MinH = minH,
                MaxH = maxH,
                IsAspenGrove = isAspenGrove,
                InChunkTarget = inChunkTarget,
                MaxAttempts = maxAttempts,
            });
        }

        const int attemptsPerRound = 16;
        while (expandedTrees < maxExpandedTreesPerChunk)
        {
            bool anyActive = false;
            for (int cIdx = 0; cIdx < cursors.Count && expandedTrees < maxExpandedTreesPerChunk; cIdx++)
            {
                StandExpansionCursor cursor = cursors[cIdx];
                if (cursor.AttemptIdx >= cursor.MaxAttempts || cursor.AcceptedInStand >= cursor.InChunkTarget)
                    continue;

                anyActive = true;
                int sIdx = cursor.StandIndex;
                Meter standOx = cursor.StandOx;
                Meter standOz = cursor.StandOz;
                Meter radius = cursor.Radius;
                int inChunkTarget = cursor.InChunkTarget;
                int maxAttempts = cursor.MaxAttempts;

                int roundEnd = Math.Min(maxAttempts, cursor.AttemptIdx + attemptsPerRound);
                for (int i = cursor.AttemptIdx;
                    i < roundEnd && cursor.AcceptedInStand < inChunkTarget && expandedTrees < maxExpandedTreesPerChunk;
                    i++)
                {
                    cursor.AttemptIdx = i + 1;

                    Fraction hR = StandHash01(terrain.Seed ^ (sIdx * 7919 + i * 101), state.Coord.ChunkX, state.Coord.ChunkZ);
                    Fraction hAng = StandHash01(terrain.Seed ^ (sIdx * 6553 + i * 197), state.Coord.ChunkZ, state.Coord.ChunkX);

                    // Vogel spiral + jitter produces well-distributed deterministic Poisson-like coverage.
                    Meter baseR = radius * ((Fraction.Of(i) + half) / Fraction.Of(maxAttempts)).Sqrt();
                    Meter r = (baseR + (radius * Fraction.Of(0.14)) * (hR - half)).LimitTo(Meter.Zero, radius);
                    Fraction theta = Fraction.Of(i) * Fraction.Of(2.399963229728653) + (hAng - half) * Fraction.Of(0.45);
                    Meter ox = standOx + r * theta.Cos();
                    Meter oz = standOz + r * theta.Sin();

                    if (!TryPlaceStandTree(
                        terrain, state, clearings, grid, cellSize, rockClearances,
                        minCoord, maxCoord, minX, minZ,
                        minConiferSpacingSq, minAspenSpacingSq, minLandmarkClearanceSq,
                        cursor, sIdx, i, ox, oz,
                        isAspenSucker: false,
                        ref standIdCounter, ref expandedTrees,
                        out bool placedAsAspenInGrove))
                    {
                        continue;
                    }

                    // Clonal quaking aspen groves send up companion sucker stems 1.25–1.90 m away.
                    if (placedAsAspenInGrove
                        && cursor.AcceptedInStand < inChunkTarget && expandedTrees < maxExpandedTreesPerChunk)
                    {
                        Fraction hCloneRoll = StandHash01(terrain.Seed ^ (sIdx * 4099 + i * 503), 83, cursor.AcceptedInStand);
                        if (hCloneRoll < Fraction.Of(0.35))
                        {
                            Fraction hCloneAng = StandHash01(terrain.Seed ^ (sIdx * 4327 + i * 607), 89, cursor.AcceptedInStand);
                            Fraction hCloneDist = StandHash01(terrain.Seed ^ (sIdx * 4591 + i * 709), 97, cursor.AcceptedInStand);
                            Fraction cloneAng = hCloneAng * TwoPi;
                            Meter cloneDist = Meter.Create(1.25) + Meter.Create(0.65) * hCloneDist;
                            Meter cox = ox + cloneDist * cloneAng.Cos();
                            Meter coz = oz + cloneDist * cloneAng.Sin();

                            TryPlaceStandTree(
                                terrain, state, clearings, grid, cellSize, rockClearances,
                                minCoord, maxCoord, minX, minZ,
                                minConiferSpacingSq, minAspenSpacingSq, minLandmarkClearanceSq,
                                cursor, sIdx, i, cox, coz,
                                isAspenSucker: true,
                                ref standIdCounter, ref expandedTrees,
                                out _);
                        }
                    }
                }
            }
            if (!anyActive)
                break;
        }
    }

    private static bool TryPlaceStandTree(
        TerrainField terrain,
        ChunkState state,
        IReadOnlyList<ForestClearing> clearings,
        Dictionary<(int Gx, int Gz), List<(Meter Ox, Meter Oz, byte Kind)>> grid,
        Meter cellSize,
        List<(Meter Ox, Meter Oz, Meter RadiusMeters)> rockClearances,
        Meter minCoord,
        Meter maxCoord,
        Meter minX,
        Meter minZ,
        Fraction minConiferSpacingSq,
        Fraction minAspenSpacingSq,
        Fraction minLandmarkClearanceSq,
        StandExpansionCursor cursor,
        int sIdx,
        int sampleIdx,
        Meter ox,
        Meter oz,
        bool isAspenSucker,
        ref int standIdCounter,
        ref int expandedTrees,
        out bool placedAsAspenInGrove)
    {
        placedAsAspenInGrove = false;
        if (ox < minCoord || ox > maxCoord || oz < minCoord || oz > maxCoord)
            return false;

        int clearingIdx = isAspenSucker ? sampleIdx + 10000 : sampleIdx;
        if (IsInsideClearing(clearings, ox, oz, terrain.Seed, clearingIdx))
            return false;

        // Fast spatial-grid lower-bound rejection before expensive terrain/hydrology sampling:
        // minAspenSpacingSq <= minConiferSpacingSq <= minLandmarkClearanceSq, so any site
        // closer than minAspenSpacingSq to an existing stem/landmark is guaranteed crowded.
        if (IsCrowdedInGrid(grid, cellSize, ox, oz, candidateIsConifer: false, isAspenGrove: true,
                minConiferSpacingSq, minAspenSpacingSq, minLandmarkClearanceSq))
            return false;

        if (isAspenSucker && !IsClearOfRockLandmarks(rockClearances, ox, oz, cursor.MaxH))
            return false;

        Meter xm = minX + ox;
        Meter zm = minZ + oz;
        terrain.SampleSite(xm, zm, out Meter elev, out GradePct slopePct, out WaterSample ws, out string surf);
        if (surf is "rock" or "snow" or "road" or "mud" or "sand"
            || (isAspenSucker && surf == "gravel")
            || IsWaterOrCarvedBed(ws))
            return false;

        bool isConifer;
        bool isSapling;
        if (isAspenSucker)
        {
            if (!IsAspenSiteClearOfRockslideCore(terrain, xm, zm, surf, slopePct))
                return false;
            if (!terrain.IsClearOfFluvialChannel(xm, zm, Meter.Create(1.0)))
                return false;

            Fraction hProb = StandHash01(terrain.Seed ^ (sIdx * 1307 + sampleIdx * 389),
                (int)(ox.Meters() * Fraction.Of(17.0)).RoundToLong(),
                (int)(oz.Meters() * Fraction.Of(17.0)).RoundToLong());
            if (elev < Meter.Create(8.0) || elev > Meter.Create(102.0)
                || SampleClonalAspenAffinity(terrain.Seed, xm, zm, slopePct, ws.WetnessFrac) < ClonalAspenThreshold
                || !PassesStandSiteThinning(surf, elev, slopePct, hProb))
                return false;

            Fraction hAge = StandHash01(terrain.Seed ^ (sampleIdx * 443 + sIdx * 107), 13, (int)(ox.Meters() * Fraction.Of(13.0)).RoundToLong());
            isConifer = false;
            isSapling = hAge < Fraction.Of(0.36);
        }
        else
        {
            Fraction hProb = StandHash01(terrain.Seed ^ (sIdx * 1049 + sampleIdx * 313),
                (int)(ox.Meters() * Fraction.Of(17.0)).RoundToLong(),
                (int)(oz.Meters() * Fraction.Of(17.0)).RoundToLong());
            if (!PassesStandSiteThinning(surf, elev, slopePct, hProb))
                return false;

            Fraction hAge = StandHash01(terrain.Seed ^ (sampleIdx * 409 + sIdx * 97), 11, (int)(ox.Meters() * Fraction.Of(13.0)).RoundToLong());
            Fraction hSpec = StandHash01(terrain.Seed ^ (sampleIdx * 521 + sIdx * 131), 23, (int)(oz.Meters() * Fraction.Of(13.0)).RoundToLong());
            isSapling = surf != "gravel" && hAge < Fraction.Of(0.32);
            Fraction aspenAff = SampleClonalAspenAffinity(terrain.Seed, xm, zm, slopePct, ws.WetnessFrac);
            Fraction thresh = ClonalAspenThreshold;
            bool canBeAspenHere = surf != "gravel"
                && elev >= Meter.Create(8.0) && elev <= Meter.Create(102.0)
                && aspenAff >= thresh
                && IsAspenSiteClearOfRockslideCore(terrain, xm, zm, surf, slopePct);
            bool siteInAspenGrove = cursor.IsAspenGrove && canBeAspenHere;
            Fraction effConiferFrac;
            if (!canBeAspenHere)
            {
                effConiferFrac = Fraction.One;
            }
            else
            {
                Fraction groveT = ((aspenAff - thresh) / Fraction.Of(0.055)).Limit01();
                Fraction groveConifer = Fraction.One - Fraction.Of(0.88) * groveT;
                effConiferFrac = cursor.ConiferFrac.Min(groveConifer);
            }
            isConifer = !canBeAspenHere
                ? true
                : isSapling
                    ? hSpec < (siteInAspenGrove ? effConiferFrac : effConiferFrac.Max(Fraction.Of(0.78)))
                    : hSpec < effConiferFrac;

            if (IsCrowdedInGrid(grid, cellSize, ox, oz, isConifer, siteInAspenGrove,
                    minConiferSpacingSq, minAspenSpacingSq, minLandmarkClearanceSq))
                return false;
            if (!IsClearOfRockLandmarks(rockClearances, ox, oz, cursor.MaxH))
                return false;

            Meter rootClearance = isAspenSucker
                ? Meter.Create(1.0)
                : Meter.Create(1.0 + 0.025 * Math.Clamp(cursor.MaxH.Meters().ToDisplayDouble(), 0.0, 16.0));
            if (!terrain.IsClearOfFluvialChannel(xm, zm, rootClearance))
                return false;

            placedAsAspenInGrove = siteInAspenGrove && !isConifer && surf != "gravel";
        }

        Fraction hHeight = StandHash01(
            terrain.Seed ^ (sampleIdx * (isAspenSucker ? 641 : 613) + sIdx * (isAspenSucker ? 181 : 173)),
            isAspenSucker ? 41 : 37,
            (int)((ox + oz).Meters() * Fraction.Of(11.0)).RoundToLong());
        Fraction hDead = StandHash01(
            terrain.Seed ^ (sampleIdx * (isAspenSucker ? 733 : 701) + sIdx * (isAspenSucker ? 223 : 211)),
            isAspenSucker ? 47 : 43,
            (int)((ox - oz).Meters() * Fraction.Of(11.0)).RoundToLong());
        Fraction hDeadVal = StandHash01(
            terrain.Seed ^ (sampleIdx * (isAspenSucker ? 829 : 809) + sIdx * (isAspenSucker ? 263 : 251)),
            isAspenSucker ? 61 : 59,
            isAspenSucker ? sampleIdx + 1 : sampleIdx);
        Fraction hYaw = StandHash01(
            terrain.Seed ^ (sampleIdx * (isAspenSucker ? 929 : 907) + sIdx * (isAspenSucker ? 293 : 281)),
            isAspenSucker ? 71 : 67,
            isAspenSucker ? sIdx + 1 : sIdx);
        Fraction hLean = StandHash01(
            terrain.Seed ^ (sampleIdx * (isAspenSucker ? 997 : 991) + sIdx * (isAspenSucker ? 331 : 317)),
            isAspenSucker ? 79 : 73,
            isAspenSucker ? sampleIdx + sIdx + 1 : sampleIdx + sIdx);

        AddStandTreeFeature(
            state, grid, cellSize, ox, oz, xm, zm, surf,
            isConifer, isSapling, cursor.MinH, cursor.MaxH, cursor.DeadFrac,
            hHeight, hDead, hDeadVal, hYaw, hLean,
            ref standIdCounter);
        cursor.AcceptedInStand++;
        expandedTrees++;
        return true;
    }

    private sealed class StandExpansionCursor
    {
        public int StandIndex { get; init; }
        public Meter StandOx { get; init; }
        public Meter StandOz { get; init; }
        public Meter Radius { get; init; }
        public Fraction ConiferFrac { get; init; }
        public Fraction DeadFrac { get; init; }
        public Meter MinH { get; init; }
        public Meter MaxH { get; init; }
        public bool IsAspenGrove { get; init; }
        public int InChunkTarget { get; init; }
        public int MaxAttempts { get; init; }
        public int AttemptIdx { get; set; }
        public int AcceptedInStand { get; set; }
    }

    public static Meter EstimateRockLandmarkRadiusMeters(FeatureKind kind, Meter heightMeters, Fraction scaleFrac)
    {
        if (kind == FeatureKind.Boulder)
        {
            double h = Math.Max(0.55, heightMeters.Meters().ToDisplayDouble());
            double s = Math.Max(0.5, scaleFrac.ToDisplayDouble());
            double span = Math.Max(h * 2.4 * 1.15, s * 1.4);
            return Meter.Create(Math.Max(0.75, span * 0.71));
        }
        if (kind == FeatureKind.RockOverhang)
        {
            double h = Math.Max(2.0, heightMeters.Meters().ToDisplayDouble());
            double s = Math.Max(0.5, scaleFrac.ToDisplayDouble());
            return Meter.Create(Math.Max(1.6, h * 1.65) + 0.35 * s);
        }
        return Meter.Zero;
    }

    public static Meter EstimateTreeTrunkClearanceRadiusMeters(Meter heightMeters)
        => Meter.Create(Math.Max(0.45, 0.146 * Math.Max(1.0, heightMeters.Meters().ToDisplayDouble())));

    private static bool IsClearOfRockLandmarks(
        List<(Meter Ox, Meter Oz, Meter RadiusMeters)> rockClearances,
        Meter ox,
        Meter oz,
        Meter treeHeightMeters)
    {
        if (rockClearances.Count == 0)
            return true;

        Meter trunkOuterRadius = EstimateTreeTrunkClearanceRadiusMeters(treeHeightMeters);
        for (int i = 0; i < rockClearances.Count; i++)
        {
            var rock = rockClearances[i];
            Fraction minDist = (rock.RadiusMeters + trunkOuterRadius).Meters();
            Fraction dx = (ox - rock.Ox).Meters();
            Fraction dz = (oz - rock.Oz).Meters();
            if (dx * dx + dz * dz < minDist * minDist)
                return false;
        }
        return true;
    }

    public static Fraction ClonalAspenThreshold { get; } = Fraction.Of(0.655);

    public static bool IsWaterOrCarvedBedForWoody(TerrainField terrain, Meter xm, Meter zm)
        => !terrain.IsClearOfFluvialChannel(xm, zm, Meter.Create(1.0));

    private static bool IsWaterOrCarvedBed(WaterSample ws)
        => ws.IsSubmerged
            || ws.BedCarveMeters > Meter.Create(0.05)
            || ws.WetnessFrac > Fraction.Of(0.25);

    public static bool IsAspenSiteClearOfRockslide(TerrainField terrain, Meter xm, Meter zm)
    {
        terrain.SampleSite(xm, zm, out _, out GradePct slopePct, out _, out string s0);
        return IsAspenSiteClearOfRockslideCore(terrain, xm, zm, s0, slopePct);
    }

    private static bool IsAspenSiteClearOfRockslideCore(
        TerrainField terrain, Meter xm, Meter zm, string s0, GradePct slopePct)
    {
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

    public static Fraction SampleClonalAspenAffinity(
        int seed, Meter worldXMeters, Meter worldZMeters, GradePct slopePct, Fraction wetnessFrac)
    {
        Meter scale1 = Meter.Create(290.0);
        Meter scale2 = Meter.Create(135.0);

        int seed1 = seed ^ 0x4A5B6C7D;
        int seed2 = seed ^ 0x1F2E3D4C;
        Fraction n1 = MacroValueNoise2D(worldXMeters / scale1, worldZMeters / scale1, seed1);
        Fraction n2 = MacroValueNoise2D(
            worldXMeters / scale2 + Fraction.Of(17.3),
            worldZMeters / scale2 - Fraction.Of(9.7),
            seed2);
        Fraction patch = n1 * Fraction.Of(0.72) + n2 * Fraction.Of(0.28);

        Fraction clampedSlope = slopePct.Percent().LimitTo(Fraction.Of(3.0), Fraction.Of(24.0));
        Fraction benchBias = (Fraction.Of(13.0) - clampedSlope) * Fraction.Of(0.004);
        Fraction moistDrawBias = (wetnessFrac > Fraction.Of(0.02) && wetnessFrac <= Fraction.Of(0.30))
            ? Fraction.Of(0.035)
            : Fraction.Zero;
        return (patch + benchBias + moistDrawBias).Limit01();
    }

    public static Fraction SampleClonalAspenAffinity(TerrainField terrain, Meter worldXMeters, Meter worldZMeters)
    {
        GradePct slopePct = terrain.SteepnessPctAt(worldXMeters, worldZMeters);
        Fraction wetness = terrain.WaterAt(worldXMeters, worldZMeters).WetnessFrac;
        return SampleClonalAspenAffinity(terrain.Seed, worldXMeters, worldZMeters, slopePct, wetness);
    }

    private static Fraction NextFraction(Random rng) => Fraction.Of(rng.NextDouble());

    private static Fraction MacroValueNoise2D(Fraction x, Fraction z, int seed)
    {
        int ix = x.FloorToInt();
        int iz = z.FloorToInt();
        Fraction fx = x - Fraction.Of(ix);
        Fraction fz = z - Fraction.Of(iz);
        Fraction three = Fraction.Of(3.0);
        Fraction two = Fraction.Of(2.0);
        Fraction ux = fx * fx * (three - two * fx);
        Fraction uz = fz * fz * (three - two * fz);

        Fraction v00 = StandHash01(seed, ix, iz);
        Fraction v10 = StandHash01(seed, ix + 1, iz);
        Fraction v01 = StandHash01(seed, ix, iz + 1);
        Fraction v11 = StandHash01(seed, ix + 1, iz + 1);
        Fraction a = v00 + (v10 - v00) * ux;
        Fraction b = v01 + (v11 - v01) * ux;
        return a + (b - a) * uz;
    }

    private static bool PassesStandSiteThinning(string surf, Meter elev, GradePct slopePct, Fraction hProb)
    {
        if (surf == "gravel")
            return slopePct < GradePct.Pct(18.0) && elev < Meter.Create(165.0) && hProb < Fraction.Of(0.10);

        Fraction elevThin = elev <= Meter.Create(130.0)
            ? Fraction.One
            : (Fraction.One - (elev - Meter.Create(130.0)) / Meter.Create(40.0)).Limit01();
        Fraction slopeThin = slopePct < GradePct.Pct(24.0)
            ? Fraction.One
            : (Fraction.One - (slopePct.Percent() - Fraction.Of(24.0)) / Fraction.Of(10.0)).Limit01();
        return hProb <= elevThin * slopeThin;
    }

    private static void AddStandTreeFeature(
        ChunkState state,
        Dictionary<(int Gx, int Gz), List<(Meter Ox, Meter Oz, byte Kind)>> grid,
        Meter cellSize,
        Meter ox,
        Meter oz,
        Meter xm,
        Meter zm,
        string surf,
        bool isConifer,
        bool isSapling,
        Meter minH,
        Meter maxH,
        Fraction deadFrac,
        Fraction hHeight,
        Fraction hDead,
        Fraction hDeadVal,
        Fraction hYaw,
        Fraction hLean,
        ref int standIdCounter)
    {
        const byte gridConifer = 1;
        const byte gridDeciduous = 2;

        Meter height;
        Fraction deadness;
        Fraction lean;
        if (surf == "gravel")
        {
            isConifer = true;
            isSapling = false;
            height = Meter.Create(2.5) + Meter.Create(2.3) * hHeight;
            deadness = Fraction.Of(0.25) + hDeadVal * Fraction.Of(0.55);
            lean = Fraction.Of(0.28) + hLean * Fraction.Of(0.24);
        }
        else
        {
            deadness = isSapling
                ? (hDead < deadFrac * Fraction.Of(0.35)
                    ? Fraction.Of(0.74) + hDeadVal * Fraction.Of(0.26)
                    : hDeadVal * Fraction.Of(0.18))
                : (hDead < deadFrac
                    ? Fraction.Of(0.74) + hDeadVal * Fraction.Of(0.26)
                    : hDeadVal * Fraction.Of(0.24));
            if (isConifer)
            {
                height = isSapling
                    ? Meter.Create(3.6) + Meter.Create(3.2) * hHeight
                    : minH + (maxH - minH) * hHeight;
                lean = Fraction.Of(0.02) + hLean * Fraction.Of(0.08);
            }
            else
            {
                if (isSapling)
                {
                    height = Meter.Create(4.5) + Meter.Create(3.0) * hHeight;
                }
                else
                {
                    Meter aspenMinH = minH.LimitTo(Meter.Create(8.5), Meter.Create(11.5));
                    Meter aspenMaxH = maxH.LimitTo(aspenMinH + Meter.Create(1.0), Meter.Create(14.5));
                    height = aspenMinH + (aspenMaxH - aspenMinH) * hHeight;
                }
                lean = Fraction.Of(0.01) + hLean * Fraction.Of(0.05);
            }
        }

        Fraction scale = isConifer
            ? (height / Meter.Create(7.5)).LimitTo(Fraction.Of(0.50), Fraction.Of(2.05))
            : (height / Meter.Create(6.5)).LimitTo(Fraction.Of(0.52), Fraction.Of(1.95));
        Fraction windShelter = isConifer
            ? (Fraction.Of(0.18) + (Fraction.One - deadness) * Fraction.Of(0.28) * Fraction.Of(1.2).Min(scale))
                .LimitTo(Fraction.Of(0.10), Fraction.Of(0.55))
            : (Fraction.Of(0.10) + (Fraction.One - deadness) * Fraction.Of(0.16))
                .LimitTo(Fraction.Of(0.05), Fraction.Of(0.35));
        Fraction rainShelter = isConifer
            ? ((Fraction.One - deadness) * Fraction.Of(0.34)).LimitTo(Fraction.Zero, Fraction.Of(0.45))
            : ((Fraction.One - deadness) * Fraction.Of(0.18)).LimitTo(Fraction.Zero, Fraction.Of(0.25));
        Fraction woodKg = (Fraction.Of(1.5) + deadness * Fraction.Of(6.0))
            * scale.LimitTo(Fraction.Of(0.6), Fraction.Of(1.6));
        MassKg dryFuel = MassKg.Kg(
            (woodKg * (Fraction.Of(0.28) + Fraction.Of(0.62) * deadness))
                .LimitTo(Fraction.Of(0.2), Fraction.Of(12.0)));
        MassKg dampFuel = MassKg.Kg(
            (woodKg * (Fraction.Of(0.65) - Fraction.Of(0.30) * deadness))
                .LimitTo(Fraction.Of(0.2), Fraction.Of(12.0)));

        string treeSummary;
        if (surf == "gravel")
            treeSummary = "Stunted, wind-leaned subalpine pine gripping rocky soil.";
        else if (deadness > Fraction.Of(0.72))
            treeSummary = isConifer
                ? "Standing dead spruce snag with brittle lower branches."
                : "Standing dead aspen trunk with pale peeling bark.";
        else if (isSapling)
            treeSummary = isConifer
                ? "Young sub-canopy conifer with dense eye-level boughs."
                : "Young quaking aspen stem crowding the grove understory.";
        else
            treeSummary = isConifer
                ? "Mature conifer rising into the closed woodland canopy."
                : "Slender Colorado quaking aspen with pale white-green bark.";

        state.Features.Add(new WorldFeature
        {
            Id = $"{state.Coord.ChunkX}_{state.Coord.ChunkZ}_stand_{standIdCounter++}",
            Kind = isConifer ? FeatureKind.ConiferTree : FeatureKind.DeciduousTree,
            XMeters = xm,
            ZMeters = zm,
            ScaleFrac = scale,
            HeightMeters = height,
            YawRadians = hYaw * TwoPi,
            LeanFrac = lean,
            DeadnessFrac = deadness,
            WindShelterFrac = windShelter,
            RainShelterFrac = rainShelter,
            DryFuelKg = dryFuel,
            DampFuelKg = dampFuel,
            Summary = treeSummary,
        });

        AddToSpatialGrid(grid, cellSize, ox, oz, isConifer ? gridConifer : gridDeciduous);
    }

    private static Fraction EstimateDiskInChunkFraction(
        Meter cx, Meter cz, Meter radius, Meter minCoord, Meter maxCoord)
    {
        int insideDisk = 0;
        int insideChunk = 0;
        Fraction rM = radius.Meters();
        Fraction rSq = rM * rM;
        const int steps = 7;
        Meter diameter = radius * Fraction.Of(2.0);
        Fraction half = Fraction.Of(0.5);
        Fraction stepsF = Fraction.Of(steps);
        for (int iz = 0; iz < steps; iz++)
        {
            Meter dz = -radius + diameter * ((Fraction.Of(iz) + half) / stepsF);
            Meter z = cz + dz;
            Fraction dzM = dz.Meters();
            for (int ix = 0; ix < steps; ix++)
            {
                Meter dx = -radius + diameter * ((Fraction.Of(ix) + half) / stepsF);
                Fraction dxM = dx.Meters();
                if (dxM * dxM + dzM * dzM > rSq) continue;
                insideDisk++;
                Meter x = cx + dx;
                if (x >= minCoord && x <= maxCoord && z >= minCoord && z <= maxCoord)
                    insideChunk++;
            }
        }
        return insideDisk > 0 ? Fraction.Of(insideChunk) / Fraction.Of(insideDisk) : Fraction.Zero;
    }

    private static bool IsInsideClearing(
        IReadOnlyList<ForestClearing> clearings, Meter ox, Meter oz, int seed, int sampleIdx)
    {
        if (clearings is null || clearings.Count == 0)
            return false;

        for (int cIdx = 0; cIdx < clearings.Count; cIdx++)
        {
            ForestClearing c = clearings[cIdx];
            Meter cx = c.OffsetXMeters;
            Meter cz = c.OffsetZMeters;
            Meter rad = c.RadiusMeters.LimitTo(Meter.Create(1.5), Meter.Create(20.0));
            Fraction dx = (ox - cx).Meters();
            Fraction dz = (oz - cz).Meters();
            Fraction distSq = dx * dx + dz * dz;
            Fraction maxRad = (rad + Meter.Create(1.25)).Meters();
            if (distSq > maxRad * maxRad)
                continue;

            Meter dist = Meter.Meters(distSq.Sqrt());
            Fraction ang = Fraction.Atan2(dz, dx);
            Fraction phase = StandHash01(seed ^ (cIdx * 3571),
                (int)(cx.Meters() * Fraction.Of(10.0)).RoundToLong(),
                (int)(cz.Meters() * Fraction.Of(10.0)).RoundToLong()) * TwoPi;
            Fraction lobe = (ang * Fraction.Of(3.0) + phase).Sin() * Fraction.Of(0.55)
                + (ang * Fraction.Of(5.0) - phase * Fraction.Of(0.7)).Cos() * Fraction.Of(0.45);
            Fraction micro = (StandHash01(seed ^ sampleIdx,
                (int)(ox.Meters() * Fraction.Of(10.0)).RoundToLong(),
                (int)(oz.Meters() * Fraction.Of(10.0)).RoundToLong()) - Fraction.Of(0.5)) * Fraction.Of(0.30);
            Meter jitter = Meter.Meters(
                (lobe * Fraction.Of(1.02) + micro).LimitTo(Fraction.Of(-1.2), Fraction.Of(1.2)));
            if (dist < rad + jitter)
                return true;
        }
        return false;
    }

    private static void AddToSpatialGrid(
        Dictionary<(int Gx, int Gz), List<(Meter Ox, Meter Oz, byte Kind)>> grid,
        Meter cellSize, Meter ox, Meter oz, byte kind)
    {
        var key = ((ox / cellSize).FloorToInt(), (oz / cellSize).FloorToInt());
        if (!grid.TryGetValue(key, out var list))
        {
            list = new List<(Meter, Meter, byte)>(4);
            grid[key] = list;
        }
        list.Add((ox, oz, kind));
    }

    private static bool IsCrowdedInGrid(
        Dictionary<(int Gx, int Gz), List<(Meter Ox, Meter Oz, byte Kind)>> grid,
        Meter cellSize, Meter ox, Meter oz,
        bool candidateIsConifer, bool isAspenGrove,
        Fraction minConiferSpacingSq, Fraction minAspenSpacingSq, Fraction minLandmarkClearanceSq)
    {
        const byte gridLandmark = 0;
        const byte gridConifer = 1;
        int gx = (ox / cellSize).FloorToInt();
        int gz = (oz / cellSize).FloorToInt();

        for (int dz = -2; dz <= 2; dz++)
        {
            for (int dx = -2; dx <= 2; dx++)
            {
                if (!grid.TryGetValue((gx + dx, gz + dz), out var cell))
                    continue;
                for (int k = 0; k < cell.Count; k++)
                {
                    var pt = cell[k];
                    Fraction ddx = (pt.Ox - ox).Meters();
                    Fraction ddz = (pt.Oz - oz).Meters();
                    Fraction d2 = ddx * ddx + ddz * ddz;
                    Fraction minSq = pt.Kind == gridLandmark
                        ? minLandmarkClearanceSq
                        : (candidateIsConifer || pt.Kind == gridConifer || !isAspenGrove)
                            ? minConiferSpacingSq
                            : minAspenSpacingSq;
                    if (d2 < minSq)
                        return true;
                }
            }
        }
        return false;
    }

    private static Fraction StandHash01(int a, int b, int c)
    {
        unchecked
        {
            uint h = (uint)a * 747796405u + (uint)b * 2891336453u + (uint)c * 277803737u + 1u;
            h = ((h >> ((int)(h >> 28) + 4)) ^ h) * 277803737u;
            h ^= h >> 22;
            return Fraction.Of(h & 0x00FFFFFFu) / Fraction.Of(0x01000000u);
        }
    }

    private static ChunkState BuildProceduralChunk(TerrainField terrain, ChunkCoord coord)
    {
        (Meter minX, Meter minZ) = coord.OriginMeters();
        Meter size = ChunkSizeMeters;

        int seed = unchecked(terrain.Seed * 73856093 ^ coord.ChunkX * 19349663 ^ coord.ChunkZ * 83492791);
        var rng = new Random(seed);

        (Meter cx, Meter cz) = coord.CenterMeters();
        string centerSurf = terrain.SurfaceAt(cx, cz);
        Meter centerElev = terrain.ElevationAt(cx, cz);
        var chunk = new ChunkState(coord, ChunkDetailLevel.Procedural,
            $"{centerSurf} slope around {centerElev:0} m elevation");

        // 1. Place ecological landmarks (boulders, rock overhangs, deadfall logs,
        //    brush patches, water seeps, trail cairns, animal sign).
        int maxLandmarks = centerSurf == "snow" ? 16 : (centerSurf == "rock" || centerElev >= Meter.Create(165.0)) ? 22 : 34;
        int attempts = 96;
        int placed = 0;
        Meter landmarkMargin = Meter.Create(3.0);
        Meter landmarkSpan = size - Meter.Create(6.0);
        Fraction minLandmarkDistSq = Fraction.Of(9.0);
        for (int i = 0; i < attempts && placed < maxLandmarks; i++)
        {
            Meter xm = minX + landmarkMargin + landmarkSpan * NextFraction(rng);
            Meter zm = minZ + landmarkMargin + landmarkSpan * NextFraction(rng);
            string surf = terrain.SurfaceAt(xm, zm);
            GradePct slopePct = terrain.SteepnessPctAt(xm, zm);

            // Keep the road tread itself clear of trees/boulders.
            if (surf == "road")
            {
                if (NextFraction(rng) < Fraction.Of(0.16))
                {
                    bool roadCrowded = false;
                    foreach (WorldFeature other in chunk.Features)
                    {
                        Fraction dx = (other.XMeters - xm).Meters();
                        Fraction dz = (other.ZMeters - zm).Meters();
                        if (dx * dx + dz * dz < minLandmarkDistSq) { roadCrowded = true; break; }
                    }
                    if (roadCrowded) continue;

                    chunk.Features.Add(new WorldFeature
                    {
                        Id = $"{coord.ChunkX}_{coord.ChunkZ}_{placed}",
                        Kind = FeatureKind.TrailCairn,
                        XMeters = xm,
                        ZMeters = zm,
                        ScaleFrac = Fraction.Of(0.85) + NextFraction(rng) * Fraction.Of(0.35),
                        HeightMeters = Meter.Create(0.9) + Meter.Create(0.4) * NextFraction(rng),
                        YawRadians = NextFraction(rng) * TwoPi,
                        Summary = "Stacked stone trail cairn along the old track.",
                    });
                    placed++;
                }
                continue;
            }

            WorldFeature? feature = PickLandmarkForSite(coord, placed, xm, zm, surf, slopePct, rng);
            if (feature is null) continue;

            Meter candRockRadius = EstimateRockLandmarkRadiusMeters(feature.Kind, feature.HeightMeters, feature.ScaleFrac);
            if (feature.Kind is FeatureKind.Boulder or FeatureKind.RockOverhang)
            {
                if (!terrain.IsClearOfFluvialChannel(xm, zm, candRockRadius))
                    continue;
            }
            else if (feature.Kind is FeatureKind.BrushPatch or FeatureKind.ConiferTree or FeatureKind.DeciduousTree)
            {
                Meter woodyClearance = feature.Kind == FeatureKind.BrushPatch
                    ? Meter.Create(1.0)
                    : Meter.Create(1.15);
                if (!terrain.IsClearOfFluvialChannel(xm, zm, woodyClearance))
                    continue;
            }

            if (candRockRadius > Meter.Zero)
            {
                // Keep rock landmarks far enough inside chunk borders so their outer radius
                // cannot intersect trees placed at minCoord (0.35 m) inside adjacent chunks.
                Meter maxAdjTrunkRadius = EstimateTreeTrunkClearanceRadiusMeters(Meter.Create(17.5));
                Meter edgeClear = Meter.Meters((candRockRadius + maxAdjTrunkRadius - Meter.Create(0.35)).Meters().Max(candRockRadius.Meters()));
                if (xm < minX + edgeClear || xm > minX + size - edgeClear
                    || zm < minZ + edgeClear || zm > minZ + size - edgeClear)
                    continue;
            }

            // Keep >= 3.0 m spacing between placed landmarks and non-intersecting outer rock radii.
            bool crowded = false;
            foreach (WorldFeature other in chunk.Features)
            {
                Fraction dx = (other.XMeters - xm).Meters();
                Fraction dz = (other.ZMeters - zm).Meters();
                Meter otherRockRadius = EstimateRockLandmarkRadiusMeters(other.Kind, other.HeightMeters, other.ScaleFrac);
                Fraction minSpacing = Fraction.Of(3.0).Max((candRockRadius + otherRockRadius).Meters());
                if (dx * dx + dz * dz < minSpacing * minSpacing) { crowded = true; break; }
            }
            if (crowded) continue;

            chunk.Features.Add(feature);
            placed++;
        }

        // 2. Synthesize 6-7 terrain-driven forest stands spanning corners, chunk borders,
        //    and interior + 1-2 natural clearings so forest canopy crosses 64 m chunk borders seamlessly.
        Fraction centerAspenAff = SampleClonalAspenAffinity(terrain, cx, cz);
        bool isAspenGroveChunk = centerElev >= Meter.Create(8.0)
            && centerElev <= Meter.Create(102.0)
            && centerAspenAff >= ClonalAspenThreshold;

        (Meter BaseX, Meter BaseZ)[] borderPool =
        {
            (Meter.Create(32.0), Meter.Create(2.0)),
            (Meter.Create(32.0), Meter.Create(62.0)),
            (Meter.Create(2.0), Meter.Create(32.0)),
            (Meter.Create(62.0), Meter.Create(32.0)),
        };
        int borderPickA = rng.Next(borderPool.Length);
        int borderPickB = (borderPickA + 1 + rng.Next(borderPool.Length - 1)) % borderPool.Length;

        int standCount = 6 + rng.Next(2); // 6..7
        var stands = new List<ForestStand>(standCount);
        (Meter BaseX, Meter BaseZ)[] anchors =
        {
            (Meter.Create(8.0), Meter.Create(8.0)),
            (Meter.Create(56.0), Meter.Create(8.0)),
            (Meter.Create(8.0), Meter.Create(56.0)),
            (Meter.Create(56.0), Meter.Create(56.0)),
            (Meter.Create(32.0), Meter.Create(32.0)),
            borderPool[borderPickA],
            borderPool[borderPickB],
        };

        Meter minAnchor = Meter.Zero;
        Meter maxAnchor = size;
        Fraction half = Fraction.Of(0.5);
        int woodlandStands = 0;
        for (int s = 0; s < standCount; s++)
        {
            Meter jitterSpan = s < 4 ? Meter.Create(24.0) : Meter.Create(28.0);
            Meter sox = (anchors[s].BaseX + jitterSpan * (NextFraction(rng) - half)).LimitTo(minAnchor, maxAnchor);
            Meter soz = (anchors[s].BaseZ + jitterSpan * (NextFraction(rng) - half)).LimitTo(minAnchor, maxAnchor);
            Meter radius = s == 4
                ? Meter.Create(22.0) + Meter.Create(10.0) * NextFraction(rng)
                : Meter.Create(25.0) + Meter.Create(11.0) * NextFraction(rng);

            if (!EvaluateStandSite(terrain, minX, minZ, sox, soz, out string domSurf, out Meter avgElev, out GradePct avgSlope, out bool isNorth))
                continue;

            if (domSurf is "rock" or "snow" or "road" or "mud" or "sand")
                continue;

            int stemsPerHa;
            Fraction coniferFrac;
            Meter minH;
            Meter maxH;
            Fraction deadFrac;

            if (domSurf == "gravel" || avgElev >= Meter.Create(130.0) || avgSlope >= GradePct.Pct(20.0))
            {
                stemsPerHa = 280 + rng.Next(340); // 280..620
                coniferFrac = Fraction.Of(0.85) + NextFraction(rng) * Fraction.Of(0.15);
                minH = Meter.Create(4.5) + Meter.Create(1.5) * NextFraction(rng);
                maxH = minH + Meter.Create(3.0) + Meter.Create(2.5) * NextFraction(rng);
                deadFrac = Fraction.Of(0.22) + NextFraction(rng) * Fraction.Of(0.16);
            }
            else
            {
                stemsPerHa = 950 + rng.Next(401); // 950..1350
                Fraction standAspenAff = SampleClonalAspenAffinity(terrain, minX + sox, minZ + soz);
                bool makeAspenStand = avgElev >= Meter.Create(8.0) && avgElev <= Meter.Create(102.0)
                    && avgSlope < GradePct.Pct(22.0)
                    && domSurf == "grass"
                    && standAspenAff >= ClonalAspenThreshold;

                if (makeAspenStand)
                {
                    coniferFrac = Fraction.Of(0.08) + NextFraction(rng) * Fraction.Of(0.12); // 0.08..0.20 Colorado clonal aspen grove
                    minH = Meter.Create(8.5) + Meter.Create(1.2) * NextFraction(rng);
                    maxH = Meter.Create(12.8) + Meter.Create(1.7) * NextFraction(rng);
                    deadFrac = Fraction.Of(0.10) + NextFraction(rng) * Fraction.Of(0.08);
                }
                else
                {
                    coniferFrac = Fraction.One; // Pure conifer forest outside clonal aspen groves
                    minH = (isNorth || avgElev >= Meter.Create(95.0))
                        ? Meter.Create(7.4) + Meter.Create(1.6) * NextFraction(rng)
                        : Meter.Create(7.2) + Meter.Create(1.6) * NextFraction(rng);
                    maxH = (isNorth || avgElev >= Meter.Create(95.0))
                        ? Meter.Create(13.2) + Meter.Create(3.0) * NextFraction(rng)
                        : Meter.Create(13.0) + Meter.Create(3.0) * NextFraction(rng);
                    deadFrac = Fraction.Of(0.12) + NextFraction(rng) * Fraction.Of(0.10);
                }
                woodlandStands++;
            }

            stands.Add(new ForestStand
            {
                OffsetXMeters = sox,
                OffsetZMeters = soz,
                RadiusMeters = radius,
                StemsPerHectare = stemsPerHa,
                ConiferFrac = coniferFrac,
                MinHeightMeters = minH,
                MaxHeightMeters = maxH,
                DeadnessFrac = deadFrac,
            });
        }

        var clearings = new List<ForestClearing>();
        if (woodlandStands > 0)
        {
            Meter clearPad = Meter.Create(12.0);
            Meter clearSpan = size - Meter.Create(24.0);
            int clearingCount = 1 + rng.Next(2); // 1..2 small natural gaps
            for (int c = 0; c < clearingCount; c++)
            {
                Meter clearingRadius = isAspenGroveChunk
                    ? Meter.Create(4.4) + Meter.Create(3.4) * NextFraction(rng)
                    : Meter.Create(3.8) + Meter.Create(3.2) * NextFraction(rng);
                clearings.Add(new ForestClearing
                {
                    OffsetXMeters = clearPad + clearSpan * NextFraction(rng),
                    OffsetZMeters = clearPad + clearSpan * NextFraction(rng),
                    RadiusMeters = clearingRadius,
                    Summary = "Natural windthrow clearing in the canopy.",
                });
            }
        }

        if (stands.Count > 0)
            ExpandForestStands(terrain, chunk, stands, clearings);

        return chunk;
    }

    private static bool EvaluateStandSite(
        TerrainField terrain, Meter minX, Meter minZ, Meter ox, Meter oz,
        out string dominantSurface, out Meter avgElev, out GradePct avgSlope,
        out bool isNorthAspect)
    {
        (Meter dx, Meter dz)[] offsets =
        {
            (Meter.Zero, Meter.Zero),
            (Meter.Create(-7.0), Meter.Zero),
            (Meter.Create(7.0), Meter.Zero),
            (Meter.Zero, Meter.Create(-7.0)),
            (Meter.Zero, Meter.Create(7.0)),
        };
        int woodlandHits = 0;
        int gravelHits = 0;
        Meter elevSum = Meter.Zero;
        Fraction slopeSumPct = Fraction.Zero;
        int valid = 0;
        Meter lo = Meter.Create(1.0);
        Meter hi = Meter.Create(63.0);

        foreach (var (dx, dz) in offsets)
        {
            Meter xm = minX + (ox + dx).LimitTo(lo, hi);
            Meter zm = minZ + (oz + dz).LimitTo(lo, hi);
            terrain.SampleSite(xm, zm, out Meter elev, out GradePct slope, out _, out string surf);
            elevSum += elev;
            slopeSumPct += slope.Percent();
            valid++;

            if (surf is "grass" or "dirt") woodlandHits++;
            else if (surf == "gravel" && elev < Meter.Create(165.0) && slope < GradePct.Pct(18.0)) gravelHits++;
        }

        avgElev = valid > 0 ? Meter.Meters(elevSum.Meters() / Fraction.Of(valid)) : Meter.Create(20.0);
        avgSlope = valid > 0 ? GradePct.Percent(slopeSumPct / Fraction.Of(valid)) : GradePct.Pct(0.0);
        string aspect = terrain.AspectAt(minX + ox, minZ + oz);
        isNorthAspect = aspect.Contains("north", StringComparison.OrdinalIgnoreCase);

        if (woodlandHits >= 1)
        {
            dominantSurface = "grass";
            return true;
        }
        if (gravelHits >= 2)
        {
            dominantSurface = "gravel";
            return true;
        }

        dominantSurface = terrain.SurfaceAt(minX + ox, minZ + oz);
        return false;
    }

    private static WorldFeature? PickLandmarkForSite(
        ChunkCoord coord, int index, Meter xm, Meter zm,
        string surf, GradePct slopePct, Random rng)
    {
        string id = $"{coord.ChunkX}_{coord.ChunkZ}_{index}";
        Fraction yaw = NextFraction(rng) * TwoPi;
        Fraction r = NextFraction(rng);

        if (surf == "snow")
        {
            if (r > Fraction.Of(0.34)) return null;
            return new WorldFeature
            {
                Id = id,
                Kind = FeatureKind.Boulder,
                XMeters = xm,
                ZMeters = zm,
                ScaleFrac = Fraction.Of(0.9) + NextFraction(rng) * Fraction.Of(1.1),
                HeightMeters = Meter.Create(1.1) + Meter.Create(1.4) * NextFraction(rng),
                YawRadians = yaw,
                WindShelterFrac = Fraction.Of(0.35),
                Summary = "Wind-scoured alpine boulder breaking through the snowpack.",
            };
        }

        if (surf == "rock" || surf == "gravel")
        {
            if (surf == "rock" && slopePct >= GradePct.Pct(20.0) && r < Fraction.Of(0.09))
            {
                return new WorldFeature
                {
                    Id = id,
                    Kind = FeatureKind.RockOverhang,
                    XMeters = xm,
                    ZMeters = zm,
                    ScaleFrac = Fraction.Of(1.1) + NextFraction(rng) * Fraction.Of(0.9),
                    HeightMeters = Meter.Create(2.1) + Meter.Create(1.2) * NextFraction(rng),
                    YawRadians = yaw,
                    WindShelterFrac = Fraction.Of(0.55) + NextFraction(rng) * Fraction.Of(0.25),
                    RainShelterFrac = Fraction.Of(0.50) + NextFraction(rng) * Fraction.Of(0.30),
                    Summary = "Fractured rock ledge offering partial overhead shelter.",
                };
            }
            if (r < Fraction.Of(0.78))
            {
                return new WorldFeature
                {
                    Id = id,
                    Kind = FeatureKind.Boulder,
                    XMeters = xm,
                    ZMeters = zm,
                    ScaleFrac = Fraction.Of(0.75) + NextFraction(rng) * Fraction.Of(1.25),
                    HeightMeters = Meter.Create(0.9) + Meter.Create(1.6) * NextFraction(rng),
                    YawRadians = yaw,
                    WindShelterFrac = Fraction.Of(0.30) + NextFraction(rng) * Fraction.Of(0.25),
                    Summary = "Angular talus boulder settled on the rocky slope.",
                };
            }
            return null;
        }

        if (surf == "mud" || surf == "sand")
        {
            if (r < Fraction.Of(0.28))
            {
                return new WorldFeature
                {
                    Id = id,
                    Kind = FeatureKind.WaterSeep,
                    XMeters = xm,
                    ZMeters = zm,
                    ScaleFrac = Fraction.Of(0.9) + NextFraction(rng) * Fraction.Of(0.8),
                    HeightMeters = Meter.Create(0.15),
                    YawRadians = yaw,
                    WaterYieldL = VolumeL.L(Fraction.Of(1.5) + NextFraction(rng) * Fraction.Of(3.5)),
                    Summary = "Shallow meltwater seep pooling in the valley draw.",
                };
            }
            if (r < Fraction.Of(0.56))
            {
                return new WorldFeature
                {
                    Id = id,
                    Kind = FeatureKind.DeadfallLog,
                    XMeters = xm,
                    ZMeters = zm,
                    ScaleFrac = Fraction.Of(0.9) + NextFraction(rng) * Fraction.Of(0.6),
                    HeightMeters = Meter.Create(0.5),
                    YawRadians = yaw,
                    DampFuelKg = MassKg.Kg(Fraction.Of(4.0) + NextFraction(rng) * Fraction.Of(5.0)),
                    DryFuelKg = MassKg.Kg(Fraction.Of(0.8) + NextFraction(rng) * Fraction.Of(1.4)),
                    Summary = "Flood-washed timber log resting on the damp valley bank.",
                };
            }
            if (r < Fraction.Of(0.78))
            {
                return new WorldFeature
                {
                    Id = id,
                    Kind = FeatureKind.BrushPatch,
                    XMeters = xm,
                    ZMeters = zm,
                    ScaleFrac = Fraction.Of(0.85) + NextFraction(rng) * Fraction.Of(0.6),
                    HeightMeters = Meter.Create(1.0) + Meter.Create(0.6) * NextFraction(rng),
                    YawRadians = yaw,
                    DampFuelKg = MassKg.Kg(Fraction.Of(1.5) + NextFraction(rng) * Fraction.Of(2.0)),
                    Summary = "Tangled willow and alder brush along the creek flat.",
                };
            }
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

        // Grass and dirt woodland understory landmarks (trees are expanded from ForestStands).
        if (r < Fraction.Of(0.42))
        {
            return new WorldFeature
            {
                Id = id,
                Kind = FeatureKind.DeadfallLog,
                XMeters = xm,
                ZMeters = zm,
                ScaleFrac = Fraction.Of(0.85) + NextFraction(rng) * Fraction.Of(0.75),
                HeightMeters = Meter.Create(0.55),
                YawRadians = yaw,
                WindShelterFrac = Fraction.Of(0.25),
                DryFuelKg = MassKg.Kg(Fraction.Of(2.5) + NextFraction(rng) * Fraction.Of(5.5)),
                DampFuelKg = MassKg.Kg(Fraction.Of(2.0) + NextFraction(rng) * Fraction.Of(3.0)),
                Summary = "Wind-thrown timber trunk with split bark and dry undersides.",
            };
        }
        if (r < Fraction.Of(0.78))
        {
            return new WorldFeature
            {
                Id = id,
                Kind = FeatureKind.BrushPatch,
                XMeters = xm,
                ZMeters = zm,
                ScaleFrac = Fraction.Of(0.85) + NextFraction(rng) * Fraction.Of(0.65),
                HeightMeters = Meter.Create(0.9) + Meter.Create(0.6) * NextFraction(rng),
                YawRadians = yaw,
                DryFuelKg = MassKg.Kg(Fraction.Of(0.8) + NextFraction(rng) * Fraction.Of(1.5)),
                Summary = "Dry scrub and dead twigs suitable for kindling.",
            };
        }
        if (r < Fraction.Of(0.94))
        {
            return new WorldFeature
            {
                Id = id,
                Kind = FeatureKind.Boulder,
                XMeters = xm,
                ZMeters = zm,
                ScaleFrac = Fraction.Of(0.75) + NextFraction(rng) * Fraction.Of(0.85),
                HeightMeters = Meter.Create(0.9) + Meter.Create(1.1) * NextFraction(rng),
                YawRadians = yaw,
                WindShelterFrac = Fraction.Of(0.25),
                Summary = "Mossy glacial erratic half-sunk in the turf.",
            };
        }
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
}
