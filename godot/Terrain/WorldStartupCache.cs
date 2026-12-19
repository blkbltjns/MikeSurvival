using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Runtime.InteropServices;
using Godot;
using MikeSurvival.GpuCompute;
using MikeSurvival.Model;

namespace MikeSurvival.Godot;

/// <summary>
/// Binary startup cache for the most recently generated world's far-ring horizon and
/// initial startup cell meshes/features under <c>res://.world_cache/recent/</c>.
/// Invalidated on format version, GPU watershed cache version, seed, start cell, load radius,
/// origin, initial calendar timestamp (day/hour), weather override, or explicit
/// <c>--fresh-world</c>/<c>--no-world-cache</c> CLI flags (never on DLL timestamp).
/// </summary>
internal sealed class WorldStartupCache
{
    private const uint CacheMagic = 0x4D535743u; // "MSWC"
    private const int FarRingFormatVersion = 59;
    private const int CellFormatVersion = 67;
    private const int MaxArrayElements = 16_000_000;
    private const int MaxShoreCutsPerCell = 262_144;
    private const int StreamBufferBytes = 65536;

    internal readonly struct CacheKey
    {
        public readonly int Seed;
        public readonly int StartCellX;
        public readonly int StartCellZ;
        public readonly int LoadRadiusCells;
        public readonly double CellSizeMeters;
        public readonly double OriginXMeters;
        public readonly double OriginZMeters;
        public readonly double StartDayOfYear;
        public readonly double StartHour;
        public readonly RockiesWeatherOverride WeatherOverride;

        public CacheKey(
            int seed,
            int startCellX,
            int startCellZ,
            int loadRadiusCells,
            double cellSizeMeters,
            double originXMeters,
            double originZMeters,
            double startDayOfYear,
            double startHour,
            RockiesWeatherOverride weatherOverride)
        {
            Seed = seed;
            StartCellX = startCellX;
            StartCellZ = startCellZ;
            LoadRadiusCells = loadRadiusCells;
            CellSizeMeters = cellSizeMeters;
            OriginXMeters = originXMeters;
            OriginZMeters = originZMeters;
            StartDayOfYear = startDayOfYear;
            StartHour = startHour;
            WeatherOverride = weatherOverride;
        }

        public bool Matches(in CacheKey other)
            => Seed == other.Seed
            && WeatherOverride == other.WeatherOverride
            && StartCellX == other.StartCellX
            && StartCellZ == other.StartCellZ
            && LoadRadiusCells == other.LoadRadiusCells
            && Math.Abs(CellSizeMeters - other.CellSizeMeters) < 1e-3
            && Math.Abs(OriginXMeters - other.OriginXMeters) < 1e-3
            && Math.Abs(OriginZMeters - other.OriginZMeters) < 1e-3
            && Math.Abs(StartDayOfYear - other.StartDayOfYear) < 1e-3
            && Math.Abs(StartHour - other.StartHour) < 1e-3;
    }

    internal sealed class AssetRegistry
    {
        private readonly Dictionary<Mesh, string> _meshToKey = new();
        private readonly Dictionary<string, Mesh> _keyToMesh = new(StringComparer.Ordinal);
        private readonly Dictionary<Material, string> _matToKey = new();
        private readonly Dictionary<string, Material> _keyToMat = new(StringComparer.Ordinal);

        public AssetRegistry(WildernessAssets assets, Mesh trackMesh, Material trackMat, TerrainStreamer3D.PineRemnants remnants)
        {
            RegisterAsset("ConiferTree", assets.ConiferTree);
            RegisterAssetArray("ConiferTreeVariants", assets.ConiferTreeVariants);
            RegisterAssetArray("ConiferTreeLod2Variants", assets.ConiferTreeLod2Variants);
            RegisterAsset("ConiferSapling", assets.ConiferSapling);
            RegisterAsset("DeciduousTree", assets.DeciduousTree);
            RegisterAssetArray("DeciduousTreeVariants", assets.DeciduousTreeVariants);
            RegisterAssetArray("DeciduousTreeLod2Variants", assets.DeciduousTreeLod2Variants);
            RegisterAsset("DeadSnag", assets.DeadSnag);
            RegisterAsset("FallenDeadSnag", assets.FallenDeadSnag);
            RegisterAsset("StandingWithTwigs", remnants.Standing);
            RegisterMesh("PineNeedleSpray", remnants.Spray);

            RegisterAsset("Boulder01", assets.Boulder01);
            RegisterAsset("DeadTreeTrunk", assets.DeadTreeTrunk);
            RegisterAsset("TreeStump", assets.TreeStump);
            RegisterAssetArray("StumpVariants", assets.StumpVariants);
            RegisterAsset("DryBranches", assets.DryBranches);
            RegisterAssetArray("DryBranchVariants", assets.DryBranchVariants);
            RegisterAsset("PineRoots", assets.PineRoots);
            RegisterAsset("SingleRoot", assets.SingleRoot);
            RegisterAssetArray("RootVariants", assets.RootVariants);
            RegisterAssetArray("Stone01Variants", assets.Stone01Variants);
            RegisterAssetArray("BoulderVariants", assets.BoulderVariants);
            RegisterAssetArray("GraniteOutcropVariants", assets.GraniteOutcropVariants);
            RegisterAssetArray("ScreeVariants", assets.ScreeVariants);
            RegisterAssetArray("FastShrubVariants", assets.FastShrubVariants);
            RegisterAssetArray("ShrubVariants", assets.ShrubVariants);
            RegisterAssetArray("RiparianShrubVariants", assets.RiparianShrubVariants);
            RegisterAssetArray("NettleVariants", assets.NettleVariants);
            RegisterAssetArray("UnderstoryVariants", assets.UnderstoryVariants);
            RegisterAssetArray("GrassTuftVariants", assets.GrassTuftVariants);
            RegisterAssetArray("WildflowerVariants", assets.WildflowerVariants);
            RegisterAssetArray("BarkDebrisVariants", assets.BarkDebrisVariants);

            Mesh[]? exposedRoots = assets.ExposedRootVariants;
            if (exposedRoots != null)
            {
                for (int i = 0; i < exposedRoots.Length; i++)
                    RegisterMesh($"root:{i}", exposedRoots[i]);
            }

            RegisterMesh("near_conifer_impostor", assets.NearConiferImpostorMesh);
            RegisterMesh("near_deciduous_impostor", assets.NearDeciduousImpostorMesh);
            RegisterMesh("track_mesh", trackMesh);

            RegisterMaterial("mat:WetRiverRock", assets.WetRiverRockMaterial);
            RegisterMaterial("mat:track", trackMat);
        }

        private void RegisterAssetArray(string prefix, WildernessAssets.MeshAsset?[]? arr)
        {
            if (arr == null)
                return;
            for (int i = 0; i < arr.Length; i++)
                RegisterAsset($"{prefix}[{i}]", arr[i]);
        }

        private void RegisterAsset(string prefix, WildernessAssets.MeshAsset? asset)
        {
            if (asset == null)
                return;
            if (asset.BarkVariants != null)
            {
                // Re-key the shared mesh when species overrides are bound so cached cells
                // never restore pre-override meshes for overridden species.
                var species = new List<TreeSpecies>(asset.BarkVariants.Keys);
                species.Sort();
                prefix += ":bark=" + string.Join(",", species);
                foreach (TreeSpecies key in species)
                    RegisterAsset($"{prefix}:{key}", asset.BarkVariants[key]);
            }
            if (asset.Parts != null)
            {
                for (int p = 0; p < asset.Parts.Count; p++)
                    RegisterMesh($"asset:{prefix}:p{p}", asset.Parts[p].Mesh);
            }
            if (asset.RootBarkMaterial != null)
                RegisterMaterial($"mat:rootbark:{prefix}", asset.RootBarkMaterial);
        }

        private void RegisterMesh(string key, Mesh? mesh)
        {
            if (mesh == null)
                return;
            if (!_meshToKey.ContainsKey(mesh))
                _meshToKey[mesh] = key;
            _keyToMesh[key] = mesh;
        }

        private void RegisterMaterial(string key, Material? mat)
        {
            if (mat == null)
                return;
            if (!_matToKey.ContainsKey(mat))
                _matToKey[mat] = key;
            _keyToMat[key] = mat;
        }

        public bool TryGetMeshKey(Mesh? mesh, out string key)
        {
            if (mesh != null && _meshToKey.TryGetValue(mesh, out string? found))
            {
                key = found;
                return true;
            }
            key = "";
            return false;
        }

        public bool TryGetMesh(string key, [NotNullWhen(true)] out Mesh? mesh)
        {
            if (_keyToMesh.TryGetValue(key, out Mesh? found))
            {
                mesh = found;
                return true;
            }
            mesh = null;
            return false;
        }

        public bool TryGetMaterialKey(Material? mat, out string key)
        {
            if (mat == null)
            {
                key = "";
                return true;
            }
            if (_matToKey.TryGetValue(mat, out string? found))
            {
                key = found;
                return true;
            }
            key = "";
            return false;
        }

        public bool TryGetMaterial(string key, out Material? mat)
        {
            if (string.IsNullOrEmpty(key))
            {
                mat = null;
                return true;
            }
            if (_keyToMat.TryGetValue(key, out Material? found))
            {
                mat = found;
                return true;
            }
            mat = null;
            return false;
        }
    }

    private readonly string _cacheDir;
    private readonly string _farRingPath;
    private readonly string _cellsPath;

    public WorldStartupCache(string cacheDir)
    {
        _cacheDir = cacheDir;
        _farRingPath = Path.Combine(cacheDir, "far_ring.bin");
        _cellsPath = Path.Combine(cacheDir, "cells.bin");
    }

    public static string DefaultCacheDir()
        => ProjectSettings.GlobalizePath("res://.world_cache/recent");

    public bool HasMatchingFarRingHeader(in CacheKey expected)
    {
        try
        {
            if (!File.Exists(_farRingPath))
                return false;
            using var fs = new FileStream(_farRingPath, FileMode.Open, System.IO.FileAccess.Read, FileShare.Read);
            using var br = new BinaryReader(fs);
            return TryReadHeader(br, FarRingFormatVersion, out CacheKey actual) && actual.Matches(expected);
        }
        catch
        {
            return false;
        }
    }

    public bool TryLoadFarRing(in CacheKey expected, [NotNullWhen(true)] out TerrainStreamer3D.PreparedFarRing? farRing)
    {
        farRing = null;
        try
        {
            if (!File.Exists(_farRingPath))
                return false;

            using var fs = new FileStream(_farRingPath, FileMode.Open, System.IO.FileAccess.Read, FileShare.Read, StreamBufferBytes);
            using var br = new BinaryReader(fs);

            if (!TryReadHeader(br, FarRingFormatVersion, out CacheKey actual) || !actual.Matches(expected))
                return false;

            var data = new TerrainStreamer3D.PreparedFarRing
            {
                OriginXMeters = br.ReadDouble(),
                OriginZMeters = br.ReadDouble(),
                Verts = ReadUnmanagedArray<Vector3>(br) ?? Array.Empty<Vector3>(),
                Normals = ReadUnmanagedArray<Vector3>(br) ?? Array.Empty<Vector3>(),
                Tangents = ReadUnmanagedArray<float>(br) ?? Array.Empty<float>(),
                Colors = ReadUnmanagedArray<Color>(br) ?? Array.Empty<Color>(),
                Custom0 = ReadUnmanagedArray<float>(br) ?? Array.Empty<float>(),
                Custom1 = ReadUnmanagedArray<float>(br) ?? Array.Empty<float>(),
                Custom2 = ReadUnmanagedArray<float>(br) ?? Array.Empty<float>(),
                Custom3 = ReadUnmanagedArray<float>(br) ?? Array.Empty<float>(),
                Uvs = ReadUnmanagedArray<Vector2>(br) ?? Array.Empty<Vector2>(),
                Uvs2 = ReadUnmanagedArray<Vector2>(br) ?? Array.Empty<Vector2>(),
                Indices = ReadUnmanagedArray<int>(br) ?? Array.Empty<int>(),
                TriangleCount = br.ReadInt32(),
                ConiferXforms = ReadTransformList(br),
                ConiferColors = ReadColorList(br),
                DecidXforms = ReadTransformList(br),
                DecidColors = ReadColorList(br),
                BoulderXforms = ReadTransformList(br),
                OutcropXforms = ReadTransformList(br),
                FromCache = true,
                HasCompleteStageBData = true,
                Failed = false,
            };

            if (!double.IsFinite(data.OriginXMeters) || !double.IsFinite(data.OriginZMeters)
                || !AreMandatoryMeshArraysValid(
                    data.Verts, data.Normals, data.Tangents, data.Colors,
                    data.Custom0, data.Custom1, data.Custom2, data.Custom3,
                    data.Uvs, data.Uvs2, data.Indices)
                || data.TriangleCount != data.Indices.Length / 3
                || data.ConiferXforms.Count != data.ConiferColors.Count
                || data.DecidXforms.Count != data.DecidColors.Count)
            {
                return false;
            }

            farRing = data;
            return true;
        }
        catch (Exception ex)
        {
            GD.PrintErr($"[WorldStartupCache] Far-ring cache load fallback: {ex.Message}");
            farRing = null;
            return false;
        }
    }

    public void SaveFarRingAtomic(in CacheKey key, TerrainStreamer3D.PreparedFarRing? data)
    {
        if (data == null || data.Failed || data.Verts == null || data.Indices == null)
            return;

        CacheKey keyCopy = key;
        SaveAtomic(_farRingPath, "far-ring", bw =>
        {
            WriteHeader(bw, FarRingFormatVersion, keyCopy);
            bw.Write(data.OriginXMeters);
            bw.Write(data.OriginZMeters);
            WriteUnmanagedArray(bw, data.Verts);
            WriteUnmanagedArray(bw, data.Normals);
            WriteUnmanagedArray(bw, data.Tangents);
            WriteUnmanagedArray(bw, data.Colors);
            WriteUnmanagedArray(bw, data.Custom0);
            WriteUnmanagedArray(bw, data.Custom1);
            WriteUnmanagedArray(bw, data.Custom2);
            WriteUnmanagedArray(bw, data.Custom3);
            WriteUnmanagedArray(bw, data.Uvs);
            WriteUnmanagedArray(bw, data.Uvs2);
            WriteUnmanagedArray(bw, data.Indices);
            bw.Write(data.TriangleCount);
            WriteTransformList(bw, data.ConiferXforms);
            WriteColorList(bw, data.ConiferColors);
            WriteTransformList(bw, data.DecidXforms);
            WriteColorList(bw, data.DecidColors);
            WriteTransformList(bw, data.BoulderXforms);
            WriteTransformList(bw, data.OutcropXforms);
        });
    }

    public bool TryLoadCells(
        in CacheKey expected,
        AssetRegistry registry,
        [NotNullWhen(true)] out List<TerrainStreamer3D.PreparedCell>? cells)
    {
        cells = null;
        try
        {
            if (!File.Exists(_cellsPath))
                return false;

            using var fs = new FileStream(_cellsPath, FileMode.Open, System.IO.FileAccess.Read, FileShare.Read, StreamBufferBytes);
            using var br = new BinaryReader(fs);

            if (!TryReadHeader(br, CellFormatVersion, out CacheKey actual) || !actual.Matches(expected))
                return false;

            int count = br.ReadInt32();
            if (count <= 0 || count > 2048)
                return false;

            var list = new List<TerrainStreamer3D.PreparedCell>(count);
            for (int i = 0; i < count; i++)
            {
                int cx = br.ReadInt32();
                int cz = br.ReadInt32();
                int lodStepM = br.ReadInt32();
                var boundaryMask = new TerrainStreamer3D.CellBoundaryMask(
                    br.ReadByte(), br.ReadByte(), br.ReadByte(), br.ReadByte());
                int featVer = br.ReadInt32();
                int cellFeatRev = br.ReadInt32();
                int bedRev = br.ReadInt32();
                int waterStageRev = br.ReadInt32();
                bool hasDetailedTerrainData = br.ReadBoolean();
                int topTriangleIndexCount = br.ReadInt32();

                var cell = new TerrainStreamer3D.PreparedCell
                {
                    Coord = new CellCoord(cx, cz),
                    LodStepM = lodStepM,
                    BoundaryMask = boundaryMask,
                    FeatureVersion = featVer,
                    CellFeatureRevision = cellFeatRev,
                    BedRevision = bedRev,
                    WaterStageRevision = waterStageRev,
                    HasDetailedTerrainData = hasDetailedTerrainData,
                    TopTriangleIndexCount = topTriangleIndexCount,
                    Failed = false,
                    Verts = ReadUnmanagedArray<Vector3>(br) ?? Array.Empty<Vector3>(),
                    Normals = ReadUnmanagedArray<Vector3>(br) ?? Array.Empty<Vector3>(),
                    Tangents = ReadUnmanagedArray<float>(br) ?? Array.Empty<float>(),
                    Colors = ReadUnmanagedArray<Color>(br) ?? Array.Empty<Color>(),
                    Custom0 = ReadUnmanagedArray<float>(br) ?? Array.Empty<float>(),
                    Custom1 = ReadUnmanagedArray<float>(br) ?? Array.Empty<float>(),
                    Custom2 = ReadUnmanagedArray<float>(br) ?? Array.Empty<float>(),
                    Custom3 = ReadUnmanagedArray<float>(br) ?? Array.Empty<float>(),
                    Uvs = ReadUnmanagedArray<Vector2>(br) ?? Array.Empty<Vector2>(),
                    Uvs2 = ReadUnmanagedArray<Vector2>(br) ?? Array.Empty<Vector2>(),
                    Indices = ReadUnmanagedArray<int>(br) ?? Array.Empty<int>(),
                    GridHeights = ReadUnmanagedArray<float>(br) ?? Array.Empty<float>(),
                    GridSurfaces = ReadUnmanagedArray<byte>(br) ?? Array.Empty<byte>(),
                };

                if (!TryReadShoreSupport(br, out TerrainStreamer3D.ShoreSupportData? shoreSupport))
                    return false;
                cell.ShoreSupport = shoreSupport;
                cell.ExposedRootCount = br.ReadInt32();
                cell.GrassTuftCount = br.ReadInt32();

                if ((lodStepM is not (1 or 2 or 6))
                    || !AreMandatoryMeshArraysValid(
                        cell.Verts, cell.Normals, cell.Tangents, cell.Colors,
                        cell.Custom0, cell.Custom1, cell.Custom2, cell.Custom3,
                        cell.Uvs, cell.Uvs2, cell.Indices)
                    || cell.TopTriangleIndexCount < 0
                    || cell.TopTriangleIndexCount > cell.Indices.Length
                    || (cell.TopTriangleIndexCount % 3) != 0
                    || cell.GridHeights.Length == 0
                    || cell.GridSurfaces.Length != cell.GridHeights.Length)
                {
                    return false;
                }

                int logCount = br.ReadInt32();
                if (logCount < 0 || logCount > 100_000)
                    return false;
                cell.DynamicLogs = new List<TerrainStreamer3D.DynamicLogSpec>(logCount);
                for (int l = 0; l < logCount; l++)
                {
                    cell.DynamicLogs.Add(new TerrainStreamer3D.DynamicLogSpec(
                        br.ReadDouble(), br.ReadDouble(), br.ReadDouble(), br.ReadDouble(),
                        br.ReadDouble(), br.ReadDouble()));
                }

                int bucketCount = br.ReadInt32();
                if (bucketCount < 0 || bucketCount > 100_000)
                    return false;
                cell.FeatureBuckets = new List<TerrainStreamer3D.PreparedBucket>(bucketCount);
                for (int k = 0; k < bucketCount; k++)
                {
                    string meshKey = br.ReadString();
                    string matKey = br.ReadString();
                    if (!registry.TryGetMesh(meshKey, out Mesh? mesh)
                        || !registry.TryGetMaterial(matKey, out Material? mat))
                    {
                        return false;
                    }
                    bool castShadow = br.ReadBoolean();
                    float visEnd = br.ReadSingle();
                    float visMargin = br.ReadSingle();
                    float lodBias = br.ReadSingle();
                    TerrainStreamer3D.BucketLodCategory lodCategory = (TerrainStreamer3D.BucketLodCategory)br.ReadByte();
                    if (!Enum.IsDefined(lodCategory))
                        return false;

                    List<Transform3D> xforms = ReadTransformList(br);
                    bool hasColors = br.ReadBoolean();
                    List<Color>? colors = hasColors ? ReadColorList(br) : null;
                    if (hasColors && (colors == null || colors.Count != xforms.Count))
                        return false;

                    cell.FeatureBuckets.Add(new TerrainStreamer3D.PreparedBucket
                    {
                        Mesh = mesh,
                        Material = mat,
                        Transforms = xforms,
                        Colors = colors,
                        CastShadow = castShadow,
                        VisibilityRangeEndM = visEnd,
                        VisibilityRangeEndMarginM = visMargin,
                        LodBias = lodBias,
                        LodCategory = lodCategory,
                    });
                }

                list.Add(cell);
            }

            cells = list;
            return true;
        }
        catch (Exception ex)
        {
            GD.PrintErr($"[WorldStartupCache] Cells cache load fallback: {ex.Message}");
            cells = null;
            return false;
        }
    }

    public void SaveCellsAtomic(
        in CacheKey key,
        AssetRegistry registry,
        IReadOnlyList<TerrainStreamer3D.PreparedCell>? cells)
    {
        if (cells == null || cells.Count == 0)
            return;

        CacheKey keyCopy = key;
        SaveAtomic(_cellsPath, "cells", bw =>
        {
            WriteHeader(bw, CellFormatVersion, keyCopy);
            bw.Write(cells.Count);

            for (int i = 0; i < cells.Count; i++)
            {
                TerrainStreamer3D.PreparedCell c = cells[i];
                if (c == null || c.Failed || c.Verts == null || c.Indices == null)
                    throw new InvalidOperationException("Cannot cache failed or incomplete cell.");

                bw.Write(c.Coord.CellX);
                bw.Write(c.Coord.CellZ);
                bw.Write(c.LodStepM);
                bw.Write(c.BoundaryMask.CoarserNeighborEdges);
                bw.Write(c.BoundaryMask.UnrefinedNeighborEdges);
                bw.Write(c.BoundaryMask.CoarserOrUnrefinedCorners);
                bw.Write(c.BoundaryMask.Lod2OuterCorners);
                bw.Write(c.FeatureVersion);
                bw.Write(c.CellFeatureRevision);
                bw.Write(c.BedRevision);
                bw.Write(c.WaterStageRevision);
                bw.Write(c.HasDetailedTerrainData);
                bw.Write(c.TopTriangleIndexCount);

                WriteUnmanagedArray(bw, c.Verts);
                WriteUnmanagedArray(bw, c.Normals);
                WriteUnmanagedArray(bw, c.Tangents);
                WriteUnmanagedArray(bw, c.Colors);
                WriteUnmanagedArray(bw, c.Custom0);
                WriteUnmanagedArray(bw, c.Custom1);
                WriteUnmanagedArray(bw, c.Custom2);
                WriteUnmanagedArray(bw, c.Custom3);
                WriteUnmanagedArray(bw, c.Uvs);
                WriteUnmanagedArray(bw, c.Uvs2);
                WriteUnmanagedArray(bw, c.Indices);
                WriteUnmanagedArray(bw, c.GridHeights);
                WriteUnmanagedArray(bw, c.GridSurfaces);
                WriteShoreSupport(bw, c.ShoreSupport);

                bw.Write(c.ExposedRootCount);
                bw.Write(c.GrassTuftCount);

                int logCount = c.DynamicLogs != null ? c.DynamicLogs.Count : 0;
                bw.Write(logCount);
                for (int l = 0; l < logCount; l++)
                {
                    TerrainStreamer3D.DynamicLogSpec spec = c.DynamicLogs![l];
                    bw.Write(spec.StartXMeters);
                    bw.Write(spec.StartZMeters);
                    bw.Write(spec.EndXMeters);
                    bw.Write(spec.EndZMeters);
                    bw.Write(spec.RadiusMeters);
                    bw.Write(spec.UnderGapFrac);
                }

                int bucketCount = c.FeatureBuckets != null ? c.FeatureBuckets.Count : 0;
                bw.Write(bucketCount);
                for (int k = 0; k < bucketCount; k++)
                {
                    TerrainStreamer3D.PreparedBucket b = c.FeatureBuckets![k];
                    if (!registry.TryGetMeshKey(b.Mesh, out string meshKey))
                        throw new InvalidOperationException("Unregistered feature bucket mesh encountered while caching.");
                    if (!registry.TryGetMaterialKey(b.Material, out string matKey))
                        throw new InvalidOperationException("Unregistered feature bucket material encountered while caching.");

                    bw.Write(meshKey);
                    bw.Write(matKey);
                    bw.Write(b.CastShadow);
                    bw.Write(b.VisibilityRangeEndM);
                    bw.Write(b.VisibilityRangeEndMarginM);
                    bw.Write(b.LodBias);
                    bw.Write((byte)b.LodCategory);
                    WriteTransformList(bw, b.Transforms);
                    bool hasColors = b.Colors != null && b.Transforms != null && b.Colors.Count == b.Transforms.Count;
                    bw.Write(hasColors);
                    if (hasColors)
                        WriteColorList(bw, b.Colors!);
                }
            }
        });
    }

    private static void WriteShoreSupport(BinaryWriter bw, TerrainStreamer3D.ShoreSupportData? support)
    {
        if (support == null || support.IsEmpty)
        {
            bw.Write(false);
            return;
        }
        bw.Write(true);
        WriteUnmanagedArray(bw, support.CellWetMask);
        WriteUnmanagedArray(bw, support.OpenPostBits);
        bw.Write(support.Cuts.Length);
        for (int i = 0; i < support.Cuts.Length; i++)
        {
            TerrainStreamer3D.ShoreCut cut = support.Cuts[i];
            bw.Write(cut.Center);
            bw.Write(cut.AX);
            bw.Write(cut.AZ);
            bw.Write(cut.BX);
            bw.Write(cut.BZ);
        }
    }

    private static bool TryReadShoreSupport(BinaryReader br, [NotNullWhen(true)] out TerrainStreamer3D.ShoreSupportData? support)
    {
        support = null;
        bool hasShore = br.ReadBoolean();
        if (!hasShore)
        {
            support = TerrainStreamer3D.ShoreSupportData.Empty;
            return true;
        }
        byte[]? wetMask = ReadUnmanagedArray<byte>(br);
        byte[]? openBits = ReadUnmanagedArray<byte>(br);
        if (wetMask == null || openBits == null
            || wetMask.Length != TerrainStreamer3D.ShoreWetMaskBytes
            || openBits.Length != TerrainStreamer3D.ShoreOpenPostBitBytes)
        {
            return false;
        }
        int cutCount = br.ReadInt32();
        if (cutCount < 0 || cutCount > MaxShoreCutsPerCell)
            return false;
        var cuts = cutCount == 0 ? Array.Empty<TerrainStreamer3D.ShoreCut>() : new TerrainStreamer3D.ShoreCut[cutCount];
        for (int i = 0; i < cutCount; i++)
            cuts[i] = new TerrainStreamer3D.ShoreCut(br.ReadInt32(), br.ReadSingle(), br.ReadSingle(), br.ReadSingle(), br.ReadSingle());

        support = new TerrainStreamer3D.ShoreSupportData(wetMask, openBits, cuts);
        return true;
    }

    private void SaveAtomic(string targetPath, string label, Action<BinaryWriter> writeBody)
    {
        string tmpPath = targetPath + $".{System.Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
        try
        {
            Directory.CreateDirectory(_cacheDir);
            using (var fs = new FileStream(tmpPath, FileMode.Create, System.IO.FileAccess.Write, FileShare.None, StreamBufferBytes))
            using (var bw = new BinaryWriter(fs))
            {
                writeBody(bw);
                bw.Flush();
            }
            File.Move(tmpPath, targetPath, overwrite: true);
        }
        catch (Exception ex)
        {
            GD.PrintErr($"[WorldStartupCache] Failed saving {label} cache: {ex.Message}");
            TryDeleteQuietly(tmpPath);
        }
    }

    private static bool AreMandatoryMeshArraysValid(
        Vector3[] verts,
        Vector3[] normals,
        float[] tangents,
        Color[] colors,
        float[] custom0,
        float[] custom1,
        float[] custom2,
        float[] custom3,
        Vector2[] uvs,
        Vector2[] uvs2,
        int[] indices)
    {
        if (verts == null || indices == null || verts.Length == 0 || indices.Length == 0 || (indices.Length % 3) != 0)
            return false;
        int n = verts.Length;
        if (normals == null || normals.Length != n
            || tangents == null || tangents.Length != n * 4
            || colors == null || colors.Length != n
            || custom0 == null || custom0.Length != n * 4
            || custom1 == null || custom1.Length != n * 4
            || custom2 == null || custom2.Length != n * 4
            || custom3 == null || custom3.Length != n * 4
            || uvs == null || uvs.Length != n
            || uvs2 == null || uvs2.Length != n)
        {
            return false;
        }
        for (int i = 0; i < indices.Length; i++)
        {
            if ((uint)indices[i] >= (uint)n)
                return false;
        }
        return true;
    }

    private static void WriteHeader(BinaryWriter bw, int formatVersion, in CacheKey key)
    {
        bw.Write(CacheMagic);
        bw.Write(formatVersion);
        bw.Write(GpuWatershedCompute.DiskCacheVersion);
        bw.Write(key.Seed);
        bw.Write(key.StartCellX);
        bw.Write(key.StartCellZ);
        bw.Write(key.LoadRadiusCells);
        bw.Write(key.CellSizeMeters);
        bw.Write(key.OriginXMeters);
        bw.Write(key.OriginZMeters);
        bw.Write(key.StartDayOfYear);
        bw.Write(key.StartHour);
        bw.Write((int)key.WeatherOverride);
    }

    private static bool TryReadHeader(BinaryReader br, int expectedFormatVersion, out CacheKey key)
    {
        key = default;
        if (br.BaseStream.Length < 72)
            return false;
        uint magic = br.ReadUInt32();
        int version = br.ReadInt32();
        if (magic != CacheMagic || version != expectedFormatVersion || br.ReadInt32() != GpuWatershedCompute.DiskCacheVersion)
            return false;
        int seed = br.ReadInt32();
        int startCx = br.ReadInt32();
        int startCz = br.ReadInt32();
        int loadRadius = br.ReadInt32();
        double cellSizeM = br.ReadDouble();
        double ox = br.ReadDouble();
        double oz = br.ReadDouble();
        double startDoy = br.ReadDouble();
        double startHour = br.ReadDouble();
        key = new CacheKey(
            seed, startCx, startCz, loadRadius,
            cellSizeM, ox, oz, startDoy, startHour, (RockiesWeatherOverride)br.ReadInt32());
        return true;
    }

    private static void WriteUnmanagedArray<T>(BinaryWriter bw, T[]? arr) where T : unmanaged
    {
        if (arr == null)
        {
            bw.Write(-1);
            return;
        }
        bw.Write(arr.Length);
        if (arr.Length > 0)
            bw.Write(MemoryMarshal.AsBytes(arr.AsSpan()));
    }

    private static T[]? ReadUnmanagedArray<T>(BinaryReader br) where T : unmanaged
    {
        int len = br.ReadInt32();
        if (len < 0)
            return null;
        if (len > MaxArrayElements)
            throw new InvalidDataException($"Array length {len} exceeds limit.");
        if (len == 0)
            return Array.Empty<T>();
        var arr = new T[len];
        Span<byte> bytes = MemoryMarshal.AsBytes(arr.AsSpan());
        int totalRead = 0;
        while (totalRead < bytes.Length)
        {
            int n = br.Read(bytes.Slice(totalRead));
            if (n <= 0)
                throw new EndOfStreamException("Unexpected end of cache file.");
            totalRead += n;
        }
        return arr;
    }

    private static void WriteColorList(BinaryWriter bw, List<Color>? list)
    {
        if (list == null)
        {
            bw.Write(-1);
            return;
        }
        bw.Write(list.Count);
        if (list.Count > 0)
            bw.Write(MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(list)));
    }

    private static List<Color> ReadColorList(BinaryReader br)
    {
        Color[]? arr = ReadUnmanagedArray<Color>(br);
        return arr == null ? new List<Color>() : new List<Color>(arr);
    }

    private static void WriteTransformList(BinaryWriter bw, List<Transform3D>? list)
    {
        if (list == null)
        {
            bw.Write(-1);
            return;
        }
        int count = list.Count;
        var flat = new float[count * 12];
        for (int i = 0; i < count; i++)
        {
            Transform3D t = list[i];
            int k = i * 12;
            flat[k + 0] = t.Basis.X.X;
            flat[k + 1] = t.Basis.X.Y;
            flat[k + 2] = t.Basis.X.Z;
            flat[k + 3] = t.Basis.Y.X;
            flat[k + 4] = t.Basis.Y.Y;
            flat[k + 5] = t.Basis.Y.Z;
            flat[k + 6] = t.Basis.Z.X;
            flat[k + 7] = t.Basis.Z.Y;
            flat[k + 8] = t.Basis.Z.Z;
            flat[k + 9] = t.Origin.X;
            flat[k + 10] = t.Origin.Y;
            flat[k + 11] = t.Origin.Z;
        }
        WriteUnmanagedArray(bw, flat);
    }

    private static List<Transform3D> ReadTransformList(BinaryReader br)
    {
        float[]? flat = ReadUnmanagedArray<float>(br);
        if (flat == null || flat.Length == 0)
            return new List<Transform3D>();
        if ((flat.Length % 12) != 0)
            throw new InvalidDataException($"Corrupt transform float count {flat.Length}.");

        int count = flat.Length / 12;
        var result = new List<Transform3D>(count);
        for (int i = 0; i < count; i++)
        {
            int k = i * 12;
            var basis = new Basis(
                new Vector3(flat[k + 0], flat[k + 1], flat[k + 2]),
                new Vector3(flat[k + 3], flat[k + 4], flat[k + 5]),
                new Vector3(flat[k + 6], flat[k + 7], flat[k + 8]));
            var origin = new Vector3(flat[k + 9], flat[k + 10], flat[k + 11]);
            result.Add(new Transform3D(basis, origin));
        }
        return result;
    }

    private static void TryDeleteQuietly(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
            // Ignore cleanup errors on temp files.
        }
    }
}
