using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using Godot;
using MikeSurvival.Model;

namespace MikeSurvival.Godot;

/// <summary>
/// Binary startup cache for the most recently generated world's far-ring horizon and
/// initial startup chunk meshes/features under <c>res://.world_cache/recent/</c>.
/// Invalidated only on format version, topography profile, seed, start chunk, load radius,
/// initial calendar timestamp (day/hour), or explicit <c>--fresh-world</c>/<c>--no-world-cache</c>
/// CLI flags (never on DLL timestamp).
/// </summary>
internal sealed class WorldStartupCache
{
    private const uint CacheMagic = 0x4D535743u; // "MSWC"
    private const int FormatVersion = 9;
    private const int MaxArrayElements = 16_000_000;
    private const int StreamBufferBytes = 65536;

    internal readonly struct CacheKey
    {
        public readonly int TopographyProfile;
        public readonly int Seed;
        public readonly int StartChunkX;
        public readonly int StartChunkZ;
        public readonly int LoadRadiusChunks;
        public readonly double OriginXMeters;
        public readonly double OriginZMeters;
        public readonly double StartDayOfYear;
        public readonly double StartHour;

        public CacheKey(
            TerrainTopographyProfile topographyProfile,
            int seed,
            int startChunkX,
            int startChunkZ,
            int loadRadiusChunks,
            double originXMeters,
            double originZMeters,
            double startDayOfYear,
            double startHour)
        {
            TopographyProfile = (int)topographyProfile;
            Seed = seed;
            StartChunkX = startChunkX;
            StartChunkZ = startChunkZ;
            LoadRadiusChunks = loadRadiusChunks;
            OriginXMeters = originXMeters;
            OriginZMeters = originZMeters;
            StartDayOfYear = startDayOfYear;
            StartHour = startHour;
        }

        public bool Matches(in CacheKey other)
            => TopographyProfile == other.TopographyProfile
            && Seed == other.Seed
            && StartChunkX == other.StartChunkX
            && StartChunkZ == other.StartChunkZ
            && LoadRadiusChunks == other.LoadRadiusChunks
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

        public AssetRegistry(WildernessAssets assets, Mesh trackMesh, Material trackMat)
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

            RegisterAsset("Boulder01", assets.Boulder01);
            RegisterAsset("RockMoss01", assets.RockMoss01);
            RegisterAsset("RockMoss02", assets.RockMoss02);
            RegisterAsset("RockFace01", assets.RockFace01);
            RegisterAsset("RockFace02", assets.RockFace02);
            RegisterAsset("DeadTreeTrunk", assets.DeadTreeTrunk);
            RegisterAsset("DeadTreeTrunk02", assets.DeadTreeTrunk02);
            RegisterAsset("TreeStump", assets.TreeStump);
            RegisterAssetArray("StumpVariants", assets.StumpVariants);
            RegisterAsset("DryBranches", assets.DryBranches);
            RegisterAssetArray("DryBranchVariants", assets.DryBranchVariants);
            RegisterAsset("PineRoots", assets.PineRoots);
            RegisterAsset("SingleRoot", assets.SingleRoot);
            RegisterAssetArray("RootVariants", assets.RootVariants);
            RegisterAsset("ScreeRock", assets.ScreeRock);
            RegisterAsset("Rock09", assets.Rock09);
            RegisterAsset("Stone01", assets.Stone01);
            RegisterAssetArray("Stone01Variants", assets.Stone01Variants);
            RegisterAssetArray("BoulderVariants", assets.BoulderVariants);
            RegisterAssetArray("GraniteOutcropVariants", assets.GraniteOutcropVariants);
            RegisterAssetArray("ScreeVariants", assets.ScreeVariants);
            RegisterAssetArray("FastShrubVariants", assets.FastShrubVariants);
            RegisterAssetArray("ShrubVariants", assets.ShrubVariants);
            RegisterAssetArray("WeedVariants", assets.WeedVariants);
            RegisterAssetArray("NettleVariants", assets.NettleVariants);
            RegisterAssetArray("UnderstoryVariants", assets.UnderstoryVariants);
            RegisterAssetArray("GrassTuftVariants", assets.GrassTuftVariants);
            RegisterAssetArray("WildflowerVariants", assets.WildflowerVariants);
            RegisterAssetArray("BarkDebrisVariants", assets.BarkDebrisVariants);

            Mesh[] exposedRoots = WildernessAssets.ExposedRootVariants;
            if (exposedRoots != null)
            {
                for (int i = 0; i < exposedRoots.Length; i++)
                    RegisterMesh($"root:{i}", exposedRoots[i]);
            }

            RegisterMesh("seep_mesh", WildernessAssets.WaterSeepMesh);
            RegisterMesh("near_conifer_impostor", WildernessAssets.NearConiferImpostorMesh);
            RegisterMesh("near_decid_impostor", WildernessAssets.NearDeciduousImpostorMesh);
            RegisterMesh("track_mesh", trackMesh);

            RegisterMaterial("mat:WaterSeep", WildernessAssets.WaterSeepMaterial);
            RegisterMaterial("mat:WetRiverRock", WildernessAssets.WetRiverRockMaterial);
            RegisterMaterial("mat:track", trackMat);
        }

        private void RegisterAssetArray(string prefix, WildernessAssets.MeshAsset[] arr)
        {
            if (arr == null)
                return;
            for (int i = 0; i < arr.Length; i++)
                RegisterAsset($"{prefix}[{i}]", arr[i]);
        }

        private void RegisterAsset(string prefix, WildernessAssets.MeshAsset asset)
        {
            if (asset == null)
                return;
            if (asset.Parts != null)
            {
                for (int p = 0; p < asset.Parts.Count; p++)
                    RegisterMesh($"asset:{prefix}:p{p}", asset.Parts[p].Mesh);
            }
            if (asset.RootBarkMaterial != null)
                RegisterMaterial($"mat:rootbark:{prefix}", asset.RootBarkMaterial);
        }

        private void RegisterMesh(string key, Mesh mesh)
        {
            if (mesh == null)
                return;
            if (!_meshToKey.ContainsKey(mesh))
                _meshToKey[mesh] = key;
            _keyToMesh[key] = mesh;
        }

        private void RegisterMaterial(string key, Material mat)
        {
            if (mat == null)
                return;
            if (!_matToKey.ContainsKey(mat))
                _matToKey[mat] = key;
            _keyToMat[key] = mat;
        }

        public bool TryGetMeshKey(Mesh mesh, out string key)
        {
            if (mesh != null && _meshToKey.TryGetValue(mesh, out key))
                return true;
            key = "";
            return false;
        }

        public bool TryGetMesh(string key, out Mesh mesh)
            => _keyToMesh.TryGetValue(key, out mesh);

        public bool TryGetMaterialKey(Material mat, out string key)
        {
            if (mat == null)
            {
                key = "";
                return true;
            }
            if (_matToKey.TryGetValue(mat, out key))
                return true;
            key = "";
            return false;
        }

        public bool TryGetMaterial(string key, out Material mat)
        {
            if (string.IsNullOrEmpty(key))
            {
                mat = null!;
                return true;
            }
            return _keyToMat.TryGetValue(key, out mat);
        }
    }

    private readonly string _cacheDir;
    private readonly string _farRingPath;
    private readonly string _chunksPath;

    public WorldStartupCache(string cacheDir)
    {
        _cacheDir = cacheDir;
        _farRingPath = Path.Combine(cacheDir, "far_ring.bin");
        _chunksPath = Path.Combine(cacheDir, "chunks.bin");
    }

    public static string DefaultCacheDir()
        => ProjectSettings.GlobalizePath("res://.world_cache/recent");

    public bool HasMatchingFarRingHeader(in CacheKey expected)
        => HasMatchingHeader(_farRingPath, expected);

    private static bool HasMatchingHeader(string path, in CacheKey expected)
    {
        try
        {
            if (!File.Exists(path))
                return false;
            using var fs = new FileStream(path, FileMode.Open, System.IO.FileAccess.Read, FileShare.Read);
            using var br = new BinaryReader(fs);
            return TryReadHeader(br, out CacheKey actual) && actual.Matches(expected);
        }
        catch
        {
            return false;
        }
    }

    public bool TryLoadFarRing(in CacheKey expected, out TerrainStreamer3D.PreparedFarRing farRing)
    {
        farRing = null!;
        try
        {
            if (!File.Exists(_farRingPath))
                return false;

            using var fs = new FileStream(_farRingPath, FileMode.Open, System.IO.FileAccess.Read, FileShare.Read, StreamBufferBytes);
            using var bs = new BufferedStream(fs, StreamBufferBytes);
            using var br = new BinaryReader(bs);

            if (!TryReadHeader(br, out CacheKey actual) || !actual.Matches(expected))
                return false;

            var data = new TerrainStreamer3D.PreparedFarRing
            {
                OriginXMeters = br.ReadDouble(),
                OriginZMeters = br.ReadDouble(),
                Verts = ReadUnmanagedArray<Vector3>(br),
                Normals = ReadUnmanagedArray<Vector3>(br),
                Tangents = ReadUnmanagedArray<float>(br),
                Colors = ReadUnmanagedArray<Color>(br),
                Custom0 = ReadUnmanagedArray<float>(br),
                Custom1 = ReadUnmanagedArray<float>(br),
                Custom2 = ReadUnmanagedArray<float>(br),
                Custom3 = ReadUnmanagedArray<float>(br),
                Uvs = ReadUnmanagedArray<Vector2>(br),
                Uvs2 = ReadUnmanagedArray<Vector2>(br),
                Indices = ReadUnmanagedArray<int>(br),
                TriangleCount = br.ReadInt32(),
                ConiferXforms = ReadTransformList(br),
                ConiferColors = ReadColorList(br),
                DecidXforms = ReadTransformList(br),
                DecidColors = ReadColorList(br),
                Failed = false,
            };

            if (!AreMandatoryMeshArraysValid(
                    data.Verts, data.Normals, data.Tangents, data.Colors,
                    data.Custom0, data.Custom1, data.Custom2, data.Custom3,
                    data.Uvs, data.Uvs2, data.Indices))
                return false;

            farRing = data;
            return true;
        }
        catch (Exception ex)
        {
            GD.PrintErr($"[WorldStartupCache] Far-ring cache load fallback: {ex.Message}");
            farRing = null!;
            return false;
        }
    }

    public void SaveFarRingAtomic(in CacheKey key, TerrainStreamer3D.PreparedFarRing data)
    {
        if (data == null || data.Failed || data.Verts == null || data.Indices == null)
            return;

        CacheKey keyCopy = key;
        SaveAtomic(_farRingPath, "far-ring", bw =>
        {
            WriteHeader(bw, keyCopy);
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
        });
    }

    public bool TryLoadChunks(
        in CacheKey expected,
        AssetRegistry registry,
        out List<TerrainStreamer3D.PreparedChunk> chunks)
    {
        chunks = null!;
        try
        {
            if (!File.Exists(_chunksPath))
                return false;

            using var fs = new FileStream(_chunksPath, FileMode.Open, System.IO.FileAccess.Read, FileShare.Read, StreamBufferBytes);
            using var bs = new BufferedStream(fs, StreamBufferBytes);
            using var br = new BinaryReader(bs);

            if (!TryReadHeader(br, out CacheKey actual) || !actual.Matches(expected))
                return false;

            int count = br.ReadInt32();
            if (count <= 0 || count > 2048)
                return false;

            var list = new List<TerrainStreamer3D.PreparedChunk>(count);
            for (int i = 0; i < count; i++)
            {
                int cx = br.ReadInt32();
                int cz = br.ReadInt32();
                int lodStepM = br.ReadInt32();
                byte outerMask = br.ReadByte();
                int featVer = br.ReadInt32();
                int cellFeatRev = br.ReadInt32();
                int bedRev = br.ReadInt32();
                int carveRev = br.ReadInt32();
                int waterStageRev = br.ReadInt32();
                ulong hashLo = br.ReadUInt64();
                ulong hashHi = br.ReadUInt64();
                float sumCarve = br.ReadSingle();
                float maxAbsCarve = br.ReadSingle();

                var chunk = new TerrainStreamer3D.PreparedChunk
                {
                    Coord = new ChunkCoord(cx, cz),
                    LodStepM = lodStepM,
                    OuterLod2EdgeMask = outerMask,
                    FeatureVersion = featVer,
                    CellFeatureRevision = cellFeatRev,
                    BedRevision = bedRev,
                    MacroCarveRevision = carveRev,
                    WaterStageRevision = waterStageRev,
                    CarveSig = new TerrainStreamer3D.MacroCarveSignature(hashLo, hashHi, sumCarve, maxAbsCarve),
                    Failed = false,
                    Verts = ReadUnmanagedArray<Vector3>(br),
                    Normals = ReadUnmanagedArray<Vector3>(br),
                    Tangents = ReadUnmanagedArray<float>(br),
                    Colors = ReadUnmanagedArray<Color>(br),
                    Custom0 = ReadUnmanagedArray<float>(br),
                    Custom1 = ReadUnmanagedArray<float>(br),
                    Custom2 = ReadUnmanagedArray<float>(br),
                    Custom3 = ReadUnmanagedArray<float>(br),
                    Uvs = ReadUnmanagedArray<Vector2>(br),
                    Uvs2 = ReadUnmanagedArray<Vector2>(br),
                    Indices = ReadUnmanagedArray<int>(br),
                    GridHeights = ReadUnmanagedArray<float>(br),
                    GridSurfaces = ReadUnmanagedArray<byte>(br),
                    LakeVerts = ReadUnmanagedArray<Vector3>(br),
                    LakeNormals = ReadUnmanagedArray<Vector3>(br),
                    LakeCustom0 = ReadUnmanagedArray<float>(br),
                    LakeUvs = ReadUnmanagedArray<Vector2>(br),
                    LakeUvs2 = ReadUnmanagedArray<Vector2>(br),
                    LakeIndices = ReadUnmanagedArray<int>(br),
                    StreamVerts = ReadUnmanagedArray<Vector3>(br),
                    StreamNormals = ReadUnmanagedArray<Vector3>(br),
                    StreamTangents = ReadUnmanagedArray<float>(br),
                    StreamCustom0 = ReadUnmanagedArray<float>(br),
                    StreamUvs = ReadUnmanagedArray<Vector2>(br),
                    StreamUvs2 = ReadUnmanagedArray<Vector2>(br),
                    StreamIndices = ReadUnmanagedArray<int>(br),
                    ExposedRootCount = br.ReadInt32(),
                    GrassTuftCount = br.ReadInt32(),
                };

                if (!AreMandatoryMeshArraysValid(
                        chunk.Verts, chunk.Normals, chunk.Tangents, chunk.Colors,
                        chunk.Custom0, chunk.Custom1, chunk.Custom2, chunk.Custom3,
                        chunk.Uvs, chunk.Uvs2, chunk.Indices)
                    || chunk.GridHeights == null
                    || chunk.GridHeights.Length == 0)
                    return false;

                if (chunk.LakeVerts != null && chunk.LakeVerts.Length > 0)
                {
                    int ln = chunk.LakeVerts.Length;
                    if (chunk.LakeNormals == null || chunk.LakeNormals.Length != ln
                        || chunk.LakeCustom0 == null || chunk.LakeCustom0.Length != ln * 4
                        || chunk.LakeUvs == null || chunk.LakeUvs.Length != ln
                        || chunk.LakeUvs2 == null || chunk.LakeUvs2.Length != ln
                        || chunk.LakeIndices == null)
                        return false;
                }
                if (chunk.StreamVerts != null && chunk.StreamVerts.Length > 0)
                {
                    int sn = chunk.StreamVerts.Length;
                    if (chunk.StreamNormals == null || chunk.StreamNormals.Length != sn
                        || chunk.StreamTangents == null || chunk.StreamTangents.Length != sn * 4
                        || chunk.StreamCustom0 == null || chunk.StreamCustom0.Length != sn * 4
                        || chunk.StreamUvs == null || chunk.StreamUvs.Length != sn
                        || chunk.StreamUvs2 == null || chunk.StreamUvs2.Length != sn
                        || chunk.StreamIndices == null)
                        return false;
                }

                int boulderCount = br.ReadInt32();
                if (boulderCount < 0 || boulderCount > 100_000)
                    return false;
                chunk.DynamicBoulders = new List<TerrainStreamer3D.DynamicBoulderSpec>(boulderCount);
                for (int b = 0; b < boulderCount; b++)
                {
                    chunk.DynamicBoulders.Add(new TerrainStreamer3D.DynamicBoulderSpec(
                        br.ReadDouble(), br.ReadDouble(), br.ReadDouble(), br.ReadDouble()));
                }

                int logCount = br.ReadInt32();
                if (logCount < 0 || logCount > 100_000)
                    return false;
                chunk.DynamicLogs = new List<TerrainStreamer3D.DynamicLogSpec>(logCount);
                for (int l = 0; l < logCount; l++)
                {
                    chunk.DynamicLogs.Add(new TerrainStreamer3D.DynamicLogSpec(
                        br.ReadDouble(), br.ReadDouble(), br.ReadDouble(), br.ReadDouble(),
                        br.ReadDouble(), br.ReadDouble()));
                }

                int bucketCount = br.ReadInt32();
                if (bucketCount < 0 || bucketCount > 100_000)
                    return false;
                chunk.FeatureBuckets = new List<TerrainStreamer3D.PreparedBucket>(bucketCount);
                for (int k = 0; k < bucketCount; k++)
                {
                    string meshKey = br.ReadString();
                    string matKey = br.ReadString();
                    if (!registry.TryGetMesh(meshKey, out Mesh mesh)
                        || !registry.TryGetMaterial(matKey, out Material mat))
                    {
                        return false;
                    }
                    bool castShadow = br.ReadBoolean();
                    float visEnd = br.ReadSingle();
                    float visMargin = br.ReadSingle();
                    float lodBias = br.ReadSingle();
                    List<Transform3D> xforms = ReadTransformList(br);
                    bool hasColors = br.ReadBoolean();
                    List<Color> colors = hasColors ? ReadColorList(br) : null!;
                    chunk.FeatureBuckets.Add(new TerrainStreamer3D.PreparedBucket
                    {
                        Mesh = mesh,
                        Material = mat,
                        Transforms = xforms,
                        Colors = colors,
                        CastShadow = castShadow,
                        VisibilityRangeEndM = visEnd,
                        VisibilityRangeEndMarginM = visMargin,
                        LodBias = lodBias,
                    });
                }

                list.Add(chunk);
            }

            chunks = list;
            return true;
        }
        catch (Exception ex)
        {
            GD.PrintErr($"[WorldStartupCache] Chunks cache load fallback: {ex.Message}");
            chunks = null!;
            return false;
        }
    }

    public void SaveChunksAtomic(
        in CacheKey key,
        AssetRegistry registry,
        IReadOnlyList<TerrainStreamer3D.PreparedChunk> chunks)
    {
        if (chunks == null || chunks.Count == 0)
            return;

        CacheKey keyCopy = key;
        SaveAtomic(_chunksPath, "chunks", bw =>
        {
            WriteHeader(bw, keyCopy);
            bw.Write(chunks.Count);

            for (int i = 0; i < chunks.Count; i++)
            {
                TerrainStreamer3D.PreparedChunk c = chunks[i];
                if (c == null || c.Failed || c.Verts == null || c.Indices == null)
                    throw new InvalidOperationException("Cannot cache failed or incomplete chunk.");

                bw.Write(c.Coord.ChunkX);
                bw.Write(c.Coord.ChunkZ);
                bw.Write(c.LodStepM);
                bw.Write(c.OuterLod2EdgeMask);
                bw.Write(c.FeatureVersion);
                bw.Write(c.CellFeatureRevision);
                bw.Write(c.BedRevision);
                bw.Write(c.MacroCarveRevision);
                bw.Write(c.WaterStageRevision);
                bw.Write(c.CarveSig.HashLo);
                bw.Write(c.CarveSig.HashHi);
                bw.Write(c.CarveSig.SumCarve);
                bw.Write(c.CarveSig.MaxAbsCarve);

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

                WriteUnmanagedArray(bw, c.LakeVerts);
                WriteUnmanagedArray(bw, c.LakeNormals);
                WriteUnmanagedArray(bw, c.LakeCustom0);
                WriteUnmanagedArray(bw, c.LakeUvs);
                WriteUnmanagedArray(bw, c.LakeUvs2);
                WriteUnmanagedArray(bw, c.LakeIndices);

                WriteUnmanagedArray(bw, c.StreamVerts);
                WriteUnmanagedArray(bw, c.StreamNormals);
                WriteUnmanagedArray(bw, c.StreamTangents);
                WriteUnmanagedArray(bw, c.StreamCustom0);
                WriteUnmanagedArray(bw, c.StreamUvs);
                WriteUnmanagedArray(bw, c.StreamUvs2);
                WriteUnmanagedArray(bw, c.StreamIndices);

                bw.Write(c.ExposedRootCount);
                bw.Write(c.GrassTuftCount);

                int boulderCount = c.DynamicBoulders != null ? c.DynamicBoulders.Count : 0;
                bw.Write(boulderCount);
                for (int b = 0; b < boulderCount; b++)
                {
                    TerrainStreamer3D.DynamicBoulderSpec spec = c.DynamicBoulders![b];
                    bw.Write(spec.XMeters);
                    bw.Write(spec.ZMeters);
                    bw.Write(spec.RadiusMeters);
                    bw.Write(spec.HeightMeters);
                }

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
                    WriteTransformList(bw, b.Transforms);
                    bool hasColors = b.Colors != null && b.Transforms != null && b.Colors.Count == b.Transforms.Count;
                    bw.Write(hasColors);
                    if (hasColors)
                        WriteColorList(bw, b.Colors!);
                }
            }
        });
    }

    private void SaveAtomic(string targetPath, string label, Action<BinaryWriter> writeBody)
    {
        string tmpPath = targetPath + $".{System.Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
        try
        {
            Directory.CreateDirectory(_cacheDir);
            using (var fs = new FileStream(tmpPath, FileMode.Create, System.IO.FileAccess.Write, FileShare.None, StreamBufferBytes))
            using (var bs = new BufferedStream(fs, StreamBufferBytes))
            using (var bw = new BinaryWriter(bs))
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
        if (verts == null || indices == null || verts.Length == 0 || indices.Length == 0)
            return false;
        int n = verts.Length;
        return normals != null && normals.Length == n
            && tangents != null && tangents.Length == n * 4
            && colors != null && colors.Length == n
            && custom0 != null && custom0.Length == n * 4
            && custom1 != null && custom1.Length == n * 4
            && custom2 != null && custom2.Length == n * 4
            && custom3 != null && custom3.Length == n * 4
            && uvs != null && uvs.Length == n
            && uvs2 != null && uvs2.Length == n;
    }

    private static void WriteHeader(BinaryWriter bw, in CacheKey key)
    {
        bw.Write(CacheMagic);
        bw.Write(FormatVersion);
        bw.Write(key.TopographyProfile);
        bw.Write(key.Seed);
        bw.Write(key.StartChunkX);
        bw.Write(key.StartChunkZ);
        bw.Write(key.LoadRadiusChunks);
        bw.Write(key.OriginXMeters);
        bw.Write(key.OriginZMeters);
        bw.Write(key.StartDayOfYear);
        bw.Write(key.StartHour);
    }

    private static bool TryReadHeader(BinaryReader br, out CacheKey key)
    {
        key = default;
        if (br.BaseStream.Length < 60)
            return false;
        uint magic = br.ReadUInt32();
        int version = br.ReadInt32();
        if (magic != CacheMagic || version != FormatVersion)
            return false;
        int profile = br.ReadInt32();
        int seed = br.ReadInt32();
        int startCx = br.ReadInt32();
        int startCz = br.ReadInt32();
        int loadRadius = br.ReadInt32();
        double ox = br.ReadDouble();
        double oz = br.ReadDouble();
        double startDoy = br.ReadDouble();
        double startHour = br.ReadDouble();
        key = new CacheKey(
            (TerrainTopographyProfile)profile, seed, startCx, startCz, loadRadius,
            ox, oz, startDoy, startHour);
        return true;
    }

    private static void WriteUnmanagedArray<T>(BinaryWriter bw, T[] arr) where T : unmanaged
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

    private static T[] ReadUnmanagedArray<T>(BinaryReader br) where T : unmanaged
    {
        int len = br.ReadInt32();
        if (len < 0)
            return null!;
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

    private static void WriteColorList(BinaryWriter bw, List<Color> list)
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
        Color[] arr = ReadUnmanagedArray<Color>(br);
        return arr == null ? new List<Color>() : new List<Color>(arr);
    }

    private static void WriteTransformList(BinaryWriter bw, List<Transform3D> list)
    {
        if (list == null)
        {
            bw.Write(-1);
            return;
        }
        int count = list.Count;
        bw.Write(count);
        if (count == 0)
            return;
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
        bw.Write(MemoryMarshal.AsBytes(flat.AsSpan()));
    }

    private static List<Transform3D> ReadTransformList(BinaryReader br)
    {
        int count = br.ReadInt32();
        if (count < 0)
            return new List<Transform3D>();
        if (count > MaxArrayElements / 12)
            throw new InvalidDataException($"Transform count {count} exceeds limit.");
        var result = new List<Transform3D>(count);
        if (count == 0)
            return result;

        var flat = new float[count * 12];
        Span<byte> bytes = MemoryMarshal.AsBytes(flat.AsSpan());
        int totalRead = 0;
        while (totalRead < bytes.Length)
        {
            int n = br.Read(bytes.Slice(totalRead));
            if (n <= 0)
                throw new EndOfStreamException("Unexpected end of transform cache.");
            totalRead += n;
        }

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
