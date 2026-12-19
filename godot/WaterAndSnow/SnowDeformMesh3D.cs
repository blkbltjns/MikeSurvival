using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Godot;

namespace MikeSurvival.Godot;

/// <summary>
/// Real 3D GPU-displaced high-resolution local snow patch (192x192 quads = 73,728 triangles over 18x18 m,
/// aligned to 25 cm terrain posts, with 3.125 cm central spacing) that snaps in 1.0 m world increments
/// around the camera/survivor inside Cascade 0 (20x20 m), carving real 3D boot postholes, raised broken
/// collars, fluffy powder banks, and side-slope kick-step benches with 3D micro-grain value noise and
/// 2D snow scan atlas shading.
/// </summary>
public sealed partial class SnowDeformMesh3D : Node3D
{
    private const int GridCells = 192;
    private const int GridVerts = GridCells + 1;
    private const float PatchSpanMeters = 18.0f;
    private const float PatchHalfSpanMeters = PatchSpanMeters * 0.5f;
    private const int BaseTexSize = 73; // 18 m at 0.25 m including both edge posts
    private const int MaskSide = BaseTexSize - 1;
    private const double ReCenterHysteresisMeters = 1.5;

    public delegate void SampleBaseSnowSurface(
        double worldXMeters,
        double worldZMeters,
        out float surfaceYMeters,
        out float snowDepthMeters,
        out float canopyShade,
        out float slopeMask);

    private readonly Image _baseImage;
    private readonly ImageTexture _baseTexture;
    private readonly float[] _baseGrid = new float[BaseTexSize * BaseTexSize * 4];
    private readonly byte[] _baseBytes = new byte[BaseTexSize * BaseTexSize * 4 * sizeof(float)];
    private readonly byte[] _quarters = new byte[MaskSide * MaskSide];
    private readonly byte[] _nextQuarters = new byte[MaskSide * MaskSide];
    private readonly bool[] _visited = new bool[BaseTexSize * BaseTexSize];
    private readonly Image _maskImage = Image.CreateEmpty(MaskSide, MaskSide, false, Image.Format.R8);
    private readonly ImageTexture _mask;
    private readonly ImageTexture _blankTrackTexture;
    private readonly ImageTexture _blankClodShadowTexture;
    private readonly MeshInstance3D _meshInstance;
    private readonly Dictionary<MeshInstance3D, Cut> _cuts = new();
    private readonly List<MeshInstance3D> _release = new();
    private readonly int[] _cellIndex = new int[GridCells * GridCells];

    private global::Godot.Collections.Array? _gridArrays;
    private int[]? _allIndices;
    private WeakReference<WildernessAssets>? _assetsOwner;
    private uint _tracksRevision, _terrainRevision, _hydroRevision;
    private bool _hasCenter;
    private bool _baseHasMissingSamples;
    private double _lastMissingRetrySeconds;
    private double _centerWorldXMeters;
    private double _centerWorldZMeters;
    private bool _hasSnowInPatch;
    private float _patchMinYMeters = -2.0f;
    private float _patchMaxYMeters = 2.0f;
    private bool _trackTexBound;

    public ShaderMaterial Material { get; }
    public bool IsPatchActive => _hasCenter && _hasSnowInPatch;

    public SnowDeformMesh3D()
    {
        _baseImage = Image.CreateEmpty(BaseTexSize, BaseTexSize, false, Image.Format.Rgbaf);
        _baseTexture = ImageTexture.CreateFromImage(_baseImage);
        _maskImage.Fill(Colors.Black);
        _mask = ImageTexture.CreateFromImage(_maskImage);

        Shader shader = GD.Load<Shader>("res://Shaders/snow_deform.gdshader");
        Material = new ShaderMaterial { Shader = shader };
        Material.SetShaderParameter("u_base_surf_tex", _baseTexture);
        Material.SetShaderParameter("u_track_quarters", _mask);
        Material.SetShaderParameter("u_patch_span_m", PatchSpanMeters);
        Material.SetShaderParameter("u_patch_world_center_xz", Vector2.Zero);
        Material.SetShaderParameter("u_snow_track_origin_xz", Vector2.Zero);
        Material.SetShaderParameter("u_snow_track_span_m", SnowTracks3D.NearSpanMeters);
        Material.SetShaderParameter("u_snow_track_enabled", 0.0f);
        Material.SetShaderParameter("u_snow_freshness", 0.85f);
        Material.SetShaderParameter("u_asl_datum_m", 2400.0f);
        Material.SetShaderParameter("u_sun_dir", new Vector3(0.45f, 0.72f, 0.53f).Normalized());
        Material.SetShaderParameter("u_sun_direct_frac", 0.88f);

        using (Image blankTrack = Image.CreateEmpty(4, 4, false, Image.Format.Rgbaf))
        {
            blankTrack.Fill(new Color(0f, 0f, 0f, 0f));
            _blankTrackTexture = ImageTexture.CreateFromImage(blankTrack);
        }
        Material.SetShaderParameter("u_snow_track_tex", _blankTrackTexture);

        using (Image blankClodShadow = Image.CreateEmpty(4, 4, false, Image.Format.R8))
        {
            blankClodShadow.Fill(new Color(0f, 0f, 0f, 1f));
            _blankClodShadowTexture = ImageTexture.CreateFromImage(blankClodShadow);
        }
        Material.SetShaderParameter("u_clod_shadow_tex", _blankClodShadowTexture);
        Material.SetShaderParameter("u_clod_shadow_enabled", 0.0f);

        ArrayMesh gridMesh = BuildPatchGridMesh();
        _meshInstance = new MeshInstance3D
        {
            Name = "SnowDeformPatchMesh",
            Mesh = gridMesh,
            MaterialOverride = Material,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.On,
            CustomAabb = new Aabb(
                new Vector3(-PatchHalfSpanMeters - 1.0f, -16.0f, -PatchHalfSpanMeters - 1.0f),
                new Vector3(PatchSpanMeters + 2.0f, 32.0f, PatchSpanMeters + 2.0f)),
            Visible = false,
        };
        AddChild(_meshInstance);
    }

    public void ForceRebuild()
    {
        _hasCenter = false;
    }

    public void AttachAssets(WildernessAssets? assets)
    {
        _assetsOwner = assets != null ? new WeakReference<WildernessAssets>(assets) : null;
        assets?.RegisterSnowDeformMaterial(Material);
    }

    public void BindClodShadowTexture(ImageTexture? clodShadowTex)
    {
        if (clodShadowTex == null)
            return;
        Material.SetShaderParameter("u_clod_shadow_tex", clodShadowTex);
        Material.SetShaderParameter("u_clod_shadow_enabled", 1.0f);
    }

    public void SetClodShadowEnabled(bool enabled)
    {
        Material.SetShaderParameter("u_clod_shadow_enabled", enabled ? 1.0f : 0.0f);
    }

    public void SetAslDatum(float valleyDatumAslMeters)
        => Material.SetShaderParameter("u_asl_datum_m", valleyDatumAslMeters);

    public void SetAtmosphere(Vector3 sunDir, float sunDirectFrac, float snowFreshness)
    {
        Material.SetShaderParameter("u_sun_dir", sunDir);
        Material.SetShaderParameter("u_sun_direct_frac", Math.Clamp(sunDirectFrac, 0.0f, 1.0f));
        Material.SetShaderParameter("u_snow_freshness", Math.Clamp(snowFreshness, 0.0f, 1.0f));
    }

    public void Update(
        double focusWorldXMeters,
        double focusWorldZMeters,
        double originXMeters,
        double originZMeters,
        SnowTracks3D tracks3D,
        ShaderMaterial? terrainMaterial,
        SampleBaseSnowSurface sampleBaseSurface,
        TerrainStreamer3D? streamer = null,
        uint hydroRevision = 0,
        MeshInstance3D? benchMesh = null)
    {
        _ = terrainMaterial; // Clod shadow binding on terrainMaterial is owned by SnowClods3D.

        if (!Visible || sampleBaseSurface == null || tracks3D == null || !tracks3D.HasNearDeformation)
        {
            // Without visibility or local footprints, terrain carries the full snowpack.
            ReleaseTerrain();
            return;
        }

        if (!_trackTexBound)
        {
            Material.SetShaderParameter("u_snow_track_tex", tracks3D.NearTexture);
            Material.SetShaderParameter("u_snow_track_span_m", SnowTracks3D.NearSpanMeters);
            Material.SetShaderParameter("u_snow_track_enabled", 1.0f);
            _trackTexBound = true;
        }

        bool needRecenter = !_hasCenter
            || Math.Abs(focusWorldXMeters - _centerWorldXMeters) >= ReCenterHysteresisMeters
            || Math.Abs(focusWorldZMeters - _centerWorldZMeters) >= ReCenterHysteresisMeters;

        if (!needRecenter && _baseHasMissingSamples)
        {
            double nowSeconds = Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
            if (nowSeconds - _lastMissingRetrySeconds >= 0.25)
            {
                _lastMissingRetrySeconds = nowSeconds;
                needRecenter = true;
            }
        }

        if (needRecenter)
        {
            _centerWorldXMeters = Math.Round(focusWorldXMeters);
            _centerWorldZMeters = Math.Round(focusWorldZMeters);
            _hasCenter = true;
        }

        uint terrainRevision = streamer?.SnowGeometryRevision ?? 0;
        if (needRecenter || _terrainRevision != terrainRevision || _tracksRevision != tracks3D.NearRevision || _hydroRevision != hydroRevision)
        {
            _terrainRevision = terrainRevision;
            _tracksRevision = tracks3D.NearRevision;
            _hydroRevision = hydroRevision;
            RebuildBaseSurfaceTexture(sampleBaseSurface, tracks3D, streamer, benchMesh);
        }

        if (_hasSnowInPatch)
        {
            float localCenterX = (float)(_centerWorldXMeters - originXMeters);
            float localCenterZ = (float)(_centerWorldZMeters - originZMeters);
            Position = new Vector3(localCenterX, 0.0f, localCenterZ);
            _meshInstance.Visible = true;
            _meshInstance.CustomAabb = new Aabb(
                new Vector3(-PatchHalfSpanMeters - 0.5f, _patchMinYMeters - 2.0f, -PatchHalfSpanMeters - 0.5f),
                new Vector3(PatchSpanMeters + 1.0f, MathF.Max(4.0f, _patchMaxYMeters - _patchMinYMeters + 4.0f), PatchSpanMeters + 1.0f));

            Material.SetShaderParameter(
                "u_patch_world_center_xz",
                new Vector2((float)_centerWorldXMeters, (float)_centerWorldZMeters));
            Material.SetShaderParameter(
                "u_snow_track_origin_xz",
                new Vector2(
                    (float)(tracks3D.NearOriginWorldXMeters - originXMeters),
                    (float)(tracks3D.NearOriginWorldZMeters - originZMeters)));
        }
        else if (_cuts.Count > 0 || _meshInstance.Visible)
        {
            ReleaseTerrain();
        }
    }

    // The unmodified mesh is retained by the terrain streamer. A footprint cut
    // replaces its index buffer only, without editing the solver or source arrays.
    private sealed class Cut : IDisposable
    {
        public int LocalQuarterX;
        public int LocalQuarterZ;
        public bool Wanted;
        internal readonly ArrayMesh Native;
        internal readonly ArrayMesh CutMesh = new();

        private readonly global::Godot.Collections.Array _arrays;
        private readonly int[] _indices;
        private readonly int[] _qx;
        private readonly int[] _qz;
        private readonly List<int> _holes = new();
        private readonly List<int> _requested = new();

        public Cut(ArrayMesh mesh)
        {
            Native = mesh;
            _arrays = mesh.SurfaceGetArrays(0);
            _indices = _arrays[(int)Mesh.ArrayType.Index].AsInt32Array();
            Vector3[] points = _arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            _qx = new int[_indices.Length / 3];
            _qz = new int[_qx.Length];
            for (int t = 0; t < _qx.Length; t++)
            {
                Vector3 a = points[_indices[t * 3]];
                Vector3 b = points[_indices[t * 3 + 1]];
                Vector3 c = points[_indices[t * 3 + 2]];
                // Vertical skirts have zero projected XZ area and remain intact.
                if ((b.X - a.X) * (c.Z - a.Z) == (c.X - a.X) * (b.Z - a.Z))
                {
                    _qx[t] = int.MinValue;
                    continue;
                }
                _qx[t] = (int)MathF.Floor((a.X + b.X + c.X) * (4f / 3f));
                _qz[t] = (int)MathF.Floor((a.Z + b.Z + c.Z) * (4f / 3f));
            }
        }

        public void Apply(MeshInstance3D node, int patchLeftQuarters, int patchTopQuarters, byte[] mask)
        {
            int x0 = patchLeftQuarters - LocalQuarterX;
            int z0 = patchTopQuarters - LocalQuarterZ;
            _requested.Clear();
            for (int t = 0; t < _qx.Length; t++)
            {
                if (_qx[t] == int.MinValue)
                    continue;
                int x = _qx[t] - x0;
                int z = _qz[t] - z0;
                if ((uint)x < MaskSide && (uint)z < MaskSide && mask[z * MaskSide + x] != 0)
                    _requested.Add(t * 3);
            }
            if (CollectionsMarshal.AsSpan(_holes).SequenceEqual(CollectionsMarshal.AsSpan(_requested)))
                return;

            _holes.Clear();
            _holes.AddRange(_requested);
            var kept = new int[_indices.Length - 3 * _holes.Count];
            int start = 0;
            int count = 0;
            foreach (int first in _holes)
            {
                Array.Copy(_indices, start, kept, count, first - start);
                count += first - start;
                start = first + 3;
            }
            Array.Copy(_indices, start, kept, count, _indices.Length - start);
            _arrays[(int)Mesh.ArrayType.Index] = kept;
            CutMesh.ClearSurfaces();
            CutMesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, _arrays, null, null, TerrainStreamer3D.TerrainMeshFormatFlags);
            node.Mesh = CutMesh;
        }

        public void Dispose()
        {
            _arrays.Dispose();
            CutMesh.Dispose();
        }
    }

    private void Release(MeshInstance3D mesh)
    {
        Cut cut = _cuts[mesh];
        if (IsInstanceValid(mesh) && mesh.Mesh == cut.CutMesh)
            mesh.Mesh = IsInstanceValid(cut.Native) ? cut.Native : null;
        _cuts.Remove(mesh);
        cut.Dispose();
    }

    internal void ReleaseTerrain()
    {
        if (_cuts.Count > 0)
        {
            _release.Clear();
            _release.AddRange(_cuts.Keys);
            foreach (MeshInstance3D node in _release)
                Release(node);
        }
        if (IsInstanceValid(_meshInstance))
            _meshInstance.Visible = false;
        _hasCenter = false;
    }

    public override void _ExitTree()
    {
        ReleaseTerrain();
        if (_assetsOwner != null && _assetsOwner.TryGetTarget(out WildernessAssets? owner))
            owner.ClearSnowDeformMaterialIfMatch(Material);

        if (IsInstanceValid(_meshInstance))
        {
            Mesh? grid = _meshInstance.Mesh;
            _meshInstance.Mesh = null;
            _meshInstance.MaterialOverride = null;
            if (grid != null && IsInstanceValid(grid)) grid.Dispose();
        }

        if (IsInstanceValid(_baseTexture)) _baseTexture.Dispose();
        if (IsInstanceValid(_baseImage)) _baseImage.Dispose();
        if (IsInstanceValid(_mask)) _mask.Dispose();
        if (IsInstanceValid(_maskImage)) _maskImage.Dispose();
        if (IsInstanceValid(_blankTrackTexture)) _blankTrackTexture.Dispose();
        if (IsInstanceValid(_blankClodShadowTexture)) _blankClodShadowTexture.Dispose();
        _gridArrays?.Dispose();
        _gridArrays = null;
        if (IsInstanceValid(Material))
        {
            Material.SetShaderParameter("u_clod_shadow_tex", default(Variant));
            Material.SetShaderParameter("u_clod_shadow_enabled", 0.0f);
            Material.SetShaderParameter("u_snow_track_tex", default(Variant));
            Material.Dispose();
        }
    }

    private void RebuildBaseSurfaceTexture(
        SampleBaseSnowSurface sample,
        SnowTracks3D tracks,
        TerrainStreamer3D? streamer,
        MeshInstance3D? benchMesh)
    {
        double leftMeters = _centerWorldXMeters - PatchHalfSpanMeters;
        double topMeters = _centerWorldZMeters - PatchHalfSpanMeters;
        float minYMeters = float.PositiveInfinity;
        float maxYMeters = float.NegativeInfinity;
        foreach (Cut cut in _cuts.Values) cut.Wanted = false;
        Array.Clear(_visited);
        Array.Clear(_baseGrid);
        _baseHasMissingSamples = false;
        _hasSnowInPatch = false;

        void Post(int x, int z)
        {
            int index = z * BaseTexSize + x;
            if (_visited[index]) return;
            _visited[index] = true;
            sample(leftMeters + x * 0.25, topMeters + z * 0.25, out float y, out float depth, out float shade, out float slope);
            if (!float.IsFinite(y))
            {
                _baseHasMissingSamples = true;
                y = depth = shade = slope = 0f;
            }
            int k = index * 4;
            _baseGrid[k] = y;
            _baseGrid[k + 1] = depth;
            _baseGrid[k + 2] = shade;
            _baseGrid[k + 3] = slope;
        }

        bool Supported(int index) => _baseGrid[4 * index + 1] >= 0.015f && _baseGrid[4 * index + 3] >= 0.5f;

        Array.Clear(_nextQuarters);
        for (int z = 0; z < MaskSide; z++)
        for (int x = 0; x < MaskSide; x++)
        {
            if (_nextQuarters[z * MaskSide + x] != 0) continue;
            double wx = leftMeters + x * 0.25;
            double wz = topMeters + z * 0.25;
            if (!tracks.HasDeformationInQuarterMeterCell(wx, wz)) continue;
            int west = 0, north = 0, n = 4;
            MeshInstance3D? owner = benchMesh;
            ArrayMesh? native;
            if (streamer != null)
            {
                n = streamer.SnowElement(wx + 0.125, wz + 0.125, out MeshInstance3D streamOwner, out ArrayMesh streamNative, out west, out north);
                owner = streamOwner;
                native = streamNative;
            }
            else if (owner != null)
            {
                native = _cuts.TryGetValue(owner, out Cut? active) ? active.Native : owner.Mesh as ArrayMesh;
            }
            else
            {
                continue;
            }

            if (n == 0 || owner == null || native == null) continue;
            int x0 = x - (((int)((wx - west) * 4) % n + n) % n);
            int z0 = z - (((int)((wz - north) * 4) % n + n) % n);
            if (x0 < 0 || z0 < 0 || x0 + n > MaskSide || z0 + n > MaskSide) continue;
            bool allowed = true;
            for (int j = Math.Max(z0 - 1, 0); j <= Math.Min(z0 + n + 1, BaseTexSize - 1); j++)
            for (int i = Math.Max(x0 - 1, 0); i <= Math.Min(x0 + n + 1, BaseTexSize - 1); i++)
            {
                Post(i, j);
                if (i >= x0 && i <= x0 + n && j >= z0 && j <= z0 + n)
                    allowed &= Supported(j * BaseTexSize + i);
            }
            if (!allowed) continue;

            for (int j = z0; j <= z0 + n; j++)
            for (int i = x0; i <= x0 + n; i++)
            {
                float postY = _baseGrid[(j * BaseTexSize + i) * 4];
                if (float.IsFinite(postY))
                {
                    if (postY < minYMeters) minYMeters = postY;
                    if (postY > maxYMeters) maxYMeters = postY;
                }
            }

            for (int j = z0; j < z0 + n; j++)
                _nextQuarters.AsSpan(j * MaskSide + x0, n).Fill(255);
            _hasSnowInPatch = true;
            if (!_cuts.TryGetValue(owner, out Cut? cut) || cut.Native != native || (!cut.Wanted && owner.Mesh != cut.CutMesh))
            {
                if (cut != null) Release(owner);
                _cuts[owner] = cut = new Cut(native) { LocalQuarterX = west * 4, LocalQuarterZ = north * 4 };
            }
            cut.Wanted = true;
        }

        _release.Clear();
        int patchLeftQuarters = (int)Math.Round(leftMeters * 4.0);
        int patchTopQuarters = (int)Math.Round(topMeters * 4.0);
        foreach (KeyValuePair<MeshInstance3D, Cut> pair in _cuts)
        {
            if (!pair.Value.Wanted) _release.Add(pair.Key);
            else pair.Value.Apply(pair.Key, patchLeftQuarters, patchTopQuarters, _nextQuarters);
        }
        foreach (MeshInstance3D mesh in _release) Release(mesh);

        bool changed = !_quarters.AsSpan().SequenceEqual(_nextQuarters);
        if (changed)
        {
            _nextQuarters.CopyTo(_quarters, 0);
            _maskImage.SetData(MaskSide, MaskSide, false, Image.Format.R8, _quarters);
            _mask.Update(_maskImage);
            if (_hasSnowInPatch) UpdateVisibleTriangles();
        }

        if (_hasSnowInPatch)
        {
            if (float.IsFinite(minYMeters) && float.IsFinite(maxYMeters))
            {
                _patchMinYMeters = minYMeters;
                _patchMaxYMeters = maxYMeters;
            }
            Buffer.BlockCopy(_baseGrid, 0, _baseBytes, 0, _baseBytes.Length);
            _baseImage.SetData(BaseTexSize, BaseTexSize, false, Image.Format.Rgbaf, _baseBytes);
            _baseTexture.Update(_baseImage);
        }
    }

    private void UpdateVisibleTriangles()
    {
        if (_gridArrays == null || _allIndices == null || _meshInstance.Mesh is not ArrayMesh mesh)
            return;
        int count = 0;
        foreach (int q in _cellIndex)
            if (_quarters[q] != 0) count += 6;
        var indices = new int[count];
        int write = 0;
        for (int k = 0; k < _cellIndex.Length; k++)
        {
            if (_quarters[_cellIndex[k]] != 0)
            {
                Array.Copy(_allIndices, k * 6, indices, write, 6);
                write += 6;
            }
        }
        _gridArrays[(int)Mesh.ArrayType.Index] = indices;
        mesh.ClearSurfaces();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, _gridArrays);
    }

    private ArrayMesh BuildPatchGridMesh()
    {
        int totalVerts = GridVerts * GridVerts;
        int totalIndices = GridCells * GridCells * 6;
        var verts = new Vector3[totalVerts];
        var normals = new Vector3[totalVerts];
        var uvs = new Vector2[totalVerts];
        var preWarpCoords = new Vector2[totalVerts];
        var indices = new int[totalIndices];

        // Retain the focus warp's vertex budget while landing a mesh line on every
        // quarter-meter post. Subdivide each intervening span uniformly.
        Span<float> axis = stackalloc float[GridVerts];
        int first = 0;
        for (int post = 1; post < BaseTexSize; post++)
        {
            float target = post * 0.25f - PatchHalfSpanMeters;
            int last = first + 1;
            while (last < GridCells)
            {
                float s = 2.0f * (last + 0.5f) / GridCells - 1.0f;
                if (s * (0.31f + 0.69f * s * s) * PatchHalfSpanMeters >= target)
                    break;
                last++;
            }
            for (int vertex = first; vertex <= last; vertex++)
                axis[vertex] = target - 0.25f * (last - vertex) / (last - first);
            first = last;
        }

        // Pack true pre-warp coordinate s in [-1, 1] into UV2 so snow_deform.gdshader's
        // derivative step f'(s) matches the actual warped vertex spacing.
        for (int iz = 0; iz < GridVerts; iz++)
        {
            float z = axis[iz];
            float uvV = 0.5f + z / PatchSpanMeters;
            float sz = 2.0f * iz / GridCells - 1.0f;
            int row = iz * GridVerts;
            for (int ix = 0; ix < GridVerts; ix++)
            {
                float x = axis[ix];
                float uvU = 0.5f + x / PatchSpanMeters;
                float sx = 2.0f * ix / GridCells - 1.0f;
                int idx = row + ix;
                verts[idx] = new Vector3(x, 0.0f, z);
                normals[idx] = Vector3.Up;
                uvs[idx] = new Vector2(uvU, uvV);
                preWarpCoords[idx] = new Vector2(sx, sz);
            }
        }

        int k = 0;
        for (int iz = 0; iz < GridCells; iz++)
        {
            int row = iz * GridVerts;
            for (int ix = 0; ix < GridCells; ix++)
            {
                int quarterX = (int)((PatchHalfSpanMeters + 0.5f * (axis[ix] + axis[ix + 1])) * 4f);
                int quarterZ = (int)((PatchHalfSpanMeters + 0.5f * (axis[iz] + axis[iz + 1])) * 4f);
                _cellIndex[iz * GridCells + ix] = quarterZ * MaskSide + quarterX;
                int i00 = row + ix;
                int i10 = i00 + 1;
                int i01 = i00 + GridVerts;
                int i11 = i01 + 1;
                indices[k++] = i00;
                indices[k++] = i10;
                indices[k++] = i01;
                indices[k++] = i10;
                indices[k++] = i11;
                indices[k++] = i01;
            }
        }

        var arrays = new global::Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = verts;
        arrays[(int)Mesh.ArrayType.Normal] = normals;
        arrays[(int)Mesh.ArrayType.TexUV] = uvs;
        arrays[(int)Mesh.ArrayType.TexUV2] = preWarpCoords;
        arrays[(int)Mesh.ArrayType.Index] = indices;

        _gridArrays = arrays;
        _allIndices = indices;
        var mesh = new ArrayMesh();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        return mesh;
    }
}
