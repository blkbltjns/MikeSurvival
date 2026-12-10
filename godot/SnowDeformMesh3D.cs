using System;
using Godot;

namespace MikeSurvival.Godot;

/// <summary>
/// Real 3D GPU-displaced high-resolution local snow patch (192x192 quads = 73,728 triangles over 18x18 m,
/// focus-warped to ~2.9 cm vertex spacing at center relaxing smoothly to ~22 cm at borders) that snaps in
/// 1.0 m world increments around the camera/survivor inside Cascade 0 (20x20 m), carving real 3D boot
/// postholes, raised broken collars, fluffy powder banks, and side-slope kick-step benches with real GPU
/// directional shadows and world-space triplanar granular snow shading.
/// </summary>
public sealed partial class SnowDeformMesh3D : Node3D
{
    public const int GridCells = 192;
    public const int GridVerts = GridCells + 1;
    public const float PatchSpanMeters = 18.0f;
    public const float PatchHalfSpanMeters = PatchSpanMeters * 0.5f;
    public const int BaseTexSize = 48;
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
    private readonly MeshInstance3D _meshInstance;

    public ShaderMaterial Material { get; }
    public Shader Shader { get; }

    private bool _hasCenter;
    private bool _baseHasMissingSamples;
    private double _lastMissingRetrySec;
    private double _centerWorldXMeters;
    private double _centerWorldZMeters;
    private bool _hasSnowInPatch;
    private float _patchMinYMeters = -2.0f;
    private float _patchMaxYMeters = 2.0f;
    private bool _trackTexBound;

    public double CenterWorldXMeters => _centerWorldXMeters;
    public double CenterWorldZMeters => _centerWorldZMeters;
    public bool IsPatchActive => _hasCenter && _hasSnowInPatch;

    public SnowDeformMesh3D()
    {
        _baseImage = Image.CreateEmpty(BaseTexSize, BaseTexSize, false, Image.Format.Rgbaf);
        _baseTexture = ImageTexture.CreateFromImage(_baseImage);

        Shader = new Shader { Code = BuildSnowDeformShaderCode() };
        Material = new ShaderMaterial { Shader = Shader };
        Material.SetShaderParameter("u_base_surf_tex", _baseTexture);
        Material.SetShaderParameter("u_patch_span_m", PatchSpanMeters);
        Material.SetShaderParameter("u_patch_world_center_xz", Vector2.Zero);
        Material.SetShaderParameter("u_snow_track_origin_xz", Vector2.Zero);
        Material.SetShaderParameter("u_snow_track_span_m", SnowTracks3D.NearSpanMeters);
        Material.SetShaderParameter("u_snow_track_enabled", 0.0f);
        Material.SetShaderParameter("u_snow_freshness", 0.85f);
        Material.SetShaderParameter("u_snow_melt", 0.15f);
        Material.SetShaderParameter("u_sun_dir", new Vector3(0.45f, 0.72f, 0.53f).Normalized());
        Material.SetShaderParameter("u_sun_direct_frac", 0.88f);

        Image blankTrack = Image.CreateEmpty(4, 4, false, Image.Format.Rgbaf);
        blankTrack.Fill(new Color(0f, 0f, 0f, 0f));
        Material.SetShaderParameter("u_snow_track_tex", ImageTexture.CreateFromImage(blankTrack));

        Image blankChunkShadow = Image.CreateEmpty(4, 4, false, Image.Format.R8);
        blankChunkShadow.Fill(new Color(0f, 0f, 0f, 1f));
        Material.SetShaderParameter("u_chunk_shadow_tex", ImageTexture.CreateFromImage(blankChunkShadow));
        Material.SetShaderParameter("u_chunk_shadow_enabled", 0.0f);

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

    public void BindChunkShadowTexture(ImageTexture chunkShadowTex)
    {
        if (chunkShadowTex == null)
            return;
        Material.SetShaderParameter("u_chunk_shadow_tex", chunkShadowTex);
        Material.SetShaderParameter("u_chunk_shadow_enabled", 1.0f);
    }

    public void SetChunkShadowEnabled(bool enabled)
    {
        Material.SetShaderParameter("u_chunk_shadow_enabled", enabled ? 1.0f : 0.0f);
    }

    public void SetAtmosphere(Vector3 sunDir, float sunDirectFrac, float snowFreshness, float snowMelt)
    {
        Material.SetShaderParameter("u_sun_dir", sunDir);
        Material.SetShaderParameter("u_sun_direct_frac", Math.Clamp(sunDirectFrac, 0.0f, 1.0f));
        Material.SetShaderParameter("u_snow_freshness", Math.Clamp(snowFreshness, 0.0f, 1.0f));
        Material.SetShaderParameter("u_snow_melt", Math.Clamp(snowMelt, 0.0f, 1.0f));
    }

    public void Update(
        double focusWorldXMeters,
        double focusWorldZMeters,
        double originXMeters,
        double originZMeters,
        SnowTracks3D tracks3D,
        ShaderMaterial terrainMaterial,
        SampleBaseSnowSurface sampleBaseSurface)
    {
        if (sampleBaseSurface == null)
            return;

        if (tracks3D != null && !_trackTexBound)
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
            double nowSec = System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency;
            if (nowSec - _lastMissingRetrySec >= 0.25)
            {
                _lastMissingRetrySec = nowSec;
                needRecenter = true;
            }
        }

        if (needRecenter)
        {
            _centerWorldXMeters = Math.Round(focusWorldXMeters);
            _centerWorldZMeters = Math.Round(focusWorldZMeters);
            _hasCenter = true;
            RebuildBaseSurfaceTexture(sampleBaseSurface);
        }

        if (Visible && _hasSnowInPatch)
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

            if (tracks3D != null)
            {
                Material.SetShaderParameter(
                    "u_snow_track_origin_xz",
                    new Vector2(
                        (float)(tracks3D.NearOriginWorldXMeters - originXMeters),
                        (float)(tracks3D.NearOriginWorldZMeters - originZMeters)));
                Material.SetShaderParameter("u_snow_track_enabled", 1.0f);
            }

            if (terrainMaterial != null)
            {
                terrainMaterial.SetShaderParameter(
                    "u_deform_patch_origin_xz",
                    new Vector2(
                        localCenterX - PatchHalfSpanMeters,
                        localCenterZ - PatchHalfSpanMeters));
                terrainMaterial.SetShaderParameter("u_deform_patch_span_m", PatchSpanMeters);
                terrainMaterial.SetShaderParameter("u_deform_patch_enabled", 1.0f);
            }
        }
        else
        {
            _meshInstance.Visible = false;
            if (terrainMaterial != null)
                terrainMaterial.SetShaderParameter("u_deform_patch_enabled", 0.0f);
        }
    }

    private void RebuildBaseSurfaceTexture(SampleBaseSnowSurface sampleBaseSurface)
    {
        double minWorldX = _centerWorldXMeters - PatchHalfSpanMeters;
        double minWorldZ = _centerWorldZMeters - PatchHalfSpanMeters;
        double invDenom = 1.0 / (BaseTexSize - 1);

        float minY = float.PositiveInfinity;
        float maxY = float.NegativeInfinity;
        float maxSnowDepth = 0.0f;
        bool hadMissingSamples = false;

        for (int iz = 0; iz < BaseTexSize; iz++)
        {
            double wz = minWorldZ + (iz * invDenom) * PatchSpanMeters;
            int row = iz * BaseTexSize;
            for (int ix = 0; ix < BaseTexSize; ix++)
            {
                double wx = minWorldX + (ix * invDenom) * PatchSpanMeters;
                sampleBaseSurface(wx, wz, out float surfY, out float snowDepthM, out float canopyShade, out float slopeMask);
                if (!float.IsFinite(surfY))
                {
                    hadMissingSamples = true;
                    surfY = 0.0f;
                    snowDepthM = 0.0f;
                    canopyShade = 0.0f;
                    slopeMask = 0.0f;
                }
                else
                {
                    if (surfY < minY) minY = surfY;
                    if (surfY > maxY) maxY = surfY;
                    if (snowDepthM > maxSnowDepth) maxSnowDepth = snowDepthM;
                }

                int o = (row + ix) * 4;
                _baseGrid[o + 0] = surfY;
                _baseGrid[o + 1] = MathF.Max(0.0f, snowDepthM);
                _baseGrid[o + 2] = Math.Clamp(canopyShade, 0.0f, 1.0f);
                _baseGrid[o + 3] = Math.Clamp(slopeMask, 0.0f, 1.0f);
            }
        }

        _baseHasMissingSamples = hadMissingSamples;
        _hasSnowInPatch = maxSnowDepth > 0.015f && float.IsFinite(minY) && float.IsFinite(maxY);
        if (_hasSnowInPatch)
        {
            _patchMinYMeters = minY;
            _patchMaxYMeters = maxY;
            Buffer.BlockCopy(_baseGrid, 0, _baseBytes, 0, _baseBytes.Length);
            _baseImage.SetData(BaseTexSize, BaseTexSize, false, Image.Format.Rgbaf, _baseBytes);
            _baseTexture.Update(_baseImage);
        }
    }

    private static ArrayMesh BuildPatchGridMesh()
    {
        int totalVerts = GridVerts * GridVerts;
        int totalIndices = GridCells * GridCells * 6;
        var verts = new Vector3[totalVerts];
        var normals = new Vector3[totalVerts];
        var uvs = new Vector2[totalVerts];
        var indices = new int[totalIndices];

        float invCells = 1.0f / GridCells;
        for (int iz = 0; iz < GridVerts; iz++)
        {
            float v = iz * invCells;
            float sv = v * 2.0f - 1.0f;
            float sz = sv * (0.31f + 0.69f * sv * sv);
            float z = sz * PatchHalfSpanMeters;
            float uvV = 0.5f + 0.5f * sz;
            int row = iz * GridVerts;
            for (int ix = 0; ix < GridVerts; ix++)
            {
                float u = ix * invCells;
                float su = u * 2.0f - 1.0f;
                float sx = su * (0.31f + 0.69f * su * su);
                float x = sx * PatchHalfSpanMeters;
                float uvU = 0.5f + 0.5f * sx;
                int idx = row + ix;
                verts[idx] = new Vector3(x, 0.0f, z);
                normals[idx] = Vector3.Up;
                uvs[idx] = new Vector2(uvU, uvV);
            }
        }

        int k = 0;
        for (int iz = 0; iz < GridCells; iz++)
        {
            int row = iz * GridVerts;
            for (int ix = 0; ix < GridCells; ix++)
            {
                int i00 = row + ix;
                int i10 = i00 + 1;
                int i01 = i00 + GridVerts;
                int i11 = i01 + 1;
                indices[k++] = i00;
                indices[k++] = i10;
                indices[k++] = i11;
                indices[k++] = i00;
                indices[k++] = i11;
                indices[k++] = i01;
            }
        }

        var arrays = new global::Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = verts;
        arrays[(int)Mesh.ArrayType.Normal] = normals;
        arrays[(int)Mesh.ArrayType.TexUV] = uvs;
        arrays[(int)Mesh.ArrayType.Index] = indices;

        var mesh = new ArrayMesh();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        return mesh;
    }

    private static string BuildSnowDeformShaderCode() => @"
shader_type spatial;
render_mode blend_mix, depth_draw_opaque, cull_back, diffuse_burley, specular_schlick_ggx;

uniform sampler2D u_base_surf_tex : filter_linear, repeat_disable;
uniform sampler2D u_snow_track_tex : filter_linear, repeat_disable;
uniform sampler2D u_chunk_shadow_tex : filter_linear, repeat_disable;
uniform float u_chunk_shadow_enabled = 0.0;
uniform vec2 u_snow_track_origin_xz = vec2(0.0, 0.0);
uniform float u_snow_track_span_m = 20.0;
uniform float u_snow_track_enabled = 1.0;
uniform float u_patch_span_m = 18.0;
uniform vec2 u_patch_world_center_xz = vec2(0.0, 0.0);
uniform float u_snow_freshness = 0.85;
uniform float u_snow_melt = 0.15;
uniform vec3 u_sun_dir = vec3(0.45, 0.72, 0.53);
uniform float u_sun_direct_frac = 0.88;

varying vec3 v_world_pos;
varying vec3 v_tri_pos;
varying vec3 v_world_nrm;
varying vec4 v_track_data;
varying vec4 v_snow_meta;

vec4 sample_track_bspline(vec2 uv) {
    vec2 tex_size = vec2(1024.0);
    vec2 inv_size = vec2(1.0 / 1024.0);
    vec2 tc = uv * tex_size - 0.5;
    vec2 i0 = floor(tc);
    vec2 f = tc - i0;
    vec2 f2 = f * f;
    vec2 f3 = f2 * f;
    vec2 omf = 1.0 - f;
    vec2 w0 = (omf * omf * omf) * (1.0 / 6.0);
    vec2 w1 = (3.0 * f3 - 6.0 * f2 + 4.0) * (1.0 / 6.0);
    vec2 w2 = (-3.0 * f3 + 3.0 * f2 + 3.0 * f + 1.0) * (1.0 / 6.0);
    vec2 w3 = f3 * (1.0 / 6.0);
    vec2 s0 = w0 + w1;
    vec2 s1 = w2 + w3;
    vec2 f0 = w1 / s0;
    vec2 f1 = w3 / s1;
    vec2 t0 = clamp((i0 - 0.5 + f0) * inv_size, vec2(0.001), vec2(0.999));
    vec2 t1 = clamp((i0 + 1.5 + f1) * inv_size, vec2(0.001), vec2(0.999));
    return (textureLod(u_snow_track_tex, vec2(t0.x, t0.y), 0.0) * s0.x
          + textureLod(u_snow_track_tex, vec2(t1.x, t0.y), 0.0) * s1.x) * s0.y
         + (textureLod(u_snow_track_tex, vec2(t0.x, t1.y), 0.0) * s0.x
          + textureLod(u_snow_track_tex, vec2(t1.x, t1.y), 0.0) * s1.x) * s1.y;
}

float eval_deformed_surface_fast(
    vec2 uv_p,
    vec2 patch_local_origin_xz,
    out vec4 out_track,
    out vec4 out_meta) {
    vec2 uvc = clamp(uv_p, vec2(0.0), vec2(1.0));
    vec2 base_uv = (uvc * 47.0 + 0.5) / 48.0;
    vec4 base_s = textureLod(u_base_surf_tex, base_uv, 0.0);
    float surf_y = base_s.r;
    float snow_d = max(base_s.g, 0.0);
    float canopy_shade = clamp(base_s.b, 0.0, 1.0);
    float slope_mask = clamp(base_s.a, 0.0, 1.0);

    float edge_dist = min(min(uvc.x, 1.0 - uvc.x), min(uvc.y, 1.0 - uvc.y));
    float patch_fade = smoothstep(0.0, 0.22, edge_dist);
    float snow_ok = smoothstep(0.015, 0.06, snow_d) * slope_mask;

    vec4 tr = vec4(0.0);
    if (u_snow_track_enabled > 0.5 && snow_ok > 0.001) {
        vec2 local_xz = patch_local_origin_xz + uvc * u_patch_span_m;
        vec2 tr_uv = (local_xz - u_snow_track_origin_xz) / max(u_snow_track_span_m, 1.0);
        if (tr_uv.x > 0.002 && tr_uv.x < 0.998 && tr_uv.y > 0.002 && tr_uv.y < 0.998) {
            float tr_edge = smoothstep(0.002, 0.03, min(min(tr_uv.x, 1.0 - tr_uv.x), min(tr_uv.y, 1.0 - tr_uv.y)));
            tr = textureLod(u_snow_track_tex, tr_uv, 0.0) * tr_edge;
        }
    }

    float depth_m = min(tr.r, snow_d * 0.94) * snow_ok;
    float rim_m = tr.g * snow_ok;
    float final_y;
    if (snow_d < 0.015 || slope_mask < 0.5) {
        final_y = surf_y - 0.25;
    } else {
        float apron_lift = 0.005 * smoothstep(0.0, 0.008, edge_dist) * (1.0 - smoothstep(0.085, 0.115, edge_dist));
        final_y = surf_y + (rim_m - depth_m) * patch_fade + apron_lift;
    }

    out_track = vec4(depth_m * patch_fade, rim_m * patch_fade, tr.b, tr.a);
    out_meta = vec4(snow_d, canopy_shade, slope_mask, patch_fade);
    return final_y;
}

float eval_base_surface_y(vec2 uv_p) {
    vec2 uvc = clamp(uv_p, vec2(0.0), vec2(1.0));
    vec2 base_uv = (uvc * 47.0 + 0.5) / 48.0;
    vec4 base_s = textureLod(u_base_surf_tex, base_uv, 0.0);
    float surf_y = base_s.r;
    float snow_d = max(base_s.g, 0.0);
    float slope_mask = clamp(base_s.a, 0.0, 1.0);
    if (snow_d < 0.015 || slope_mask < 0.5) {
        return surf_y - 0.25;
    }
    float edge_dist = min(min(uvc.x, 1.0 - uvc.x), min(uvc.y, 1.0 - uvc.y));
    float apron_lift = 0.005 * smoothstep(0.0, 0.008, edge_dist) * (1.0 - smoothstep(0.085, 0.115, edge_dist));
    return surf_y + apron_lift;
}

void vertex() {
    vec2 patch_center_local_xz = MODEL_MATRIX[3].xz;
    vec2 patch_local_origin_xz = patch_center_local_xz - vec2(u_patch_span_m * 0.5);

    vec4 track_c;
    vec4 meta_c;
    float h_c = eval_deformed_surface_fast(UV, patch_local_origin_xz, track_c, meta_c);

    vec2 sw = UV * 2.0 - vec2(1.0);
    float duv_x = (1.10 / 192.0) * (0.31 + 2.07 * sw.x * sw.x);
    float duv_z = (1.10 / 192.0) * (0.31 + 2.07 * sw.y * sw.y);
    vec2 uv_l = clamp(UV + vec2(-duv_x, 0.0), vec2(0.0), vec2(1.0));
    vec2 uv_r = clamp(UV + vec2( duv_x, 0.0), vec2(0.0), vec2(1.0));
    vec2 uv_u = clamp(UV + vec2(0.0, -duv_z), vec2(0.0), vec2(1.0));
    vec2 uv_d = clamp(UV + vec2(0.0,  duv_z), vec2(0.0), vec2(1.0));
    float h_l, h_r, h_u, h_d;
    if (track_c.x > 0.0002 || track_c.y > 0.0002) {
        vec4 dummy_t;
        vec4 dummy_m;
        h_l = eval_deformed_surface_fast(uv_l, patch_local_origin_xz, dummy_t, dummy_m);
        h_r = eval_deformed_surface_fast(uv_r, patch_local_origin_xz, dummy_t, dummy_m);
        h_u = eval_deformed_surface_fast(uv_u, patch_local_origin_xz, dummy_t, dummy_m);
        h_d = eval_deformed_surface_fast(uv_d, patch_local_origin_xz, dummy_t, dummy_m);
    } else {
        h_l = eval_base_surface_y(uv_l);
        h_r = eval_base_surface_y(uv_r);
        h_u = eval_base_surface_y(uv_u);
        h_d = eval_base_surface_y(uv_d);
    }

    float span_x = max((uv_r.x - uv_l.x) * u_patch_span_m, 0.005);
    float span_z = max((uv_d.y - uv_u.y) * u_patch_span_m, 0.005);
    float dhdx = (h_r - h_l) / span_x;
    float dhdz = (h_d - h_u) / span_z;
    vec3 world_nrm = normalize(vec3(-dhdx, 1.0, -dhdz));

    vec3 local_vert = vec3(VERTEX.x, h_c, VERTEX.z);
    VERTEX = local_vert;
    NORMAL = world_nrm;

    v_world_pos = (MODEL_MATRIX * vec4(local_vert, 1.0)).xyz;
    v_tri_pos = vec3(u_patch_world_center_xz.x + local_vert.x, h_c, u_patch_world_center_xz.y + local_vert.z);
    v_world_nrm = world_nrm;
    v_track_data = track_c;
    v_snow_meta = meta_c;
}

float hash31_snow(vec3 p) {
    p = fract(p * vec3(0.1031, 0.1030, 0.0973));
    p += dot(p, p.yxz + 33.33);
    return fract((p.x + p.y) * p.z);
}

float qnoise3_snow(vec3 p) {
    vec3 i = floor(p);
    vec3 f = fract(p);
    vec3 u = f * f * f * (f * (f * 6.0 - 15.0) + 10.0);
    float n000 = hash31_snow(i + vec3(0.0, 0.0, 0.0));
    float n100 = hash31_snow(i + vec3(1.0, 0.0, 0.0));
    float n010 = hash31_snow(i + vec3(0.0, 1.0, 0.0));
    float n110 = hash31_snow(i + vec3(1.0, 1.0, 0.0));
    float n001 = hash31_snow(i + vec3(0.0, 0.0, 1.0));
    float n101 = hash31_snow(i + vec3(1.0, 0.0, 1.0));
    float n011 = hash31_snow(i + vec3(0.0, 1.0, 1.0));
    float n111 = hash31_snow(i + vec3(1.0, 1.0, 1.0));
    float nx00 = mix(n000, n100, u.x);
    float nx10 = mix(n010, n110, u.x);
    float nx01 = mix(n001, n101, u.x);
    float nx11 = mix(n011, n111, u.x);
    float nxy0 = mix(nx00, nx10, u.y);
    float nxy1 = mix(nx01, nx11, u.y);
    return mix(nxy0, nxy1, u.z);
}

vec4 qnoise3_grad(vec3 p) {
    vec3 i = floor(p);
    vec3 f = fract(p);
    vec3 u = f * f * f * (f * (f * 6.0 - 15.0) + 10.0);
    vec3 du = 30.0 * f * f * (f * (f - 2.0) + 1.0);
    float a  = hash31_snow(i + vec3(0.0, 0.0, 0.0));
    float b  = hash31_snow(i + vec3(1.0, 0.0, 0.0));
    float c  = hash31_snow(i + vec3(0.0, 1.0, 0.0));
    float d  = hash31_snow(i + vec3(1.0, 1.0, 0.0));
    float e  = hash31_snow(i + vec3(0.0, 0.0, 1.0));
    float f0 = hash31_snow(i + vec3(1.0, 0.0, 1.0));
    float g  = hash31_snow(i + vec3(0.0, 1.0, 1.0));
    float h  = hash31_snow(i + vec3(1.0, 1.0, 1.0));
    float k0 = a;
    float k1 = b - a;
    float k2 = c - a;
    float k3 = e - a;
    float k4 = a - b - c + d;
    float k5 = a - c - e + g;
    float k6 = a - b - e + f0;
    float k7 = -a + b + c - d + e - f0 - g + h;
    float val = k0 + k1 * u.x + k2 * u.y + k3 * u.z
              + k4 * u.x * u.y + k5 * u.y * u.z + k6 * u.z * u.x
              + k7 * u.x * u.y * u.z;
    vec3 grad = du * vec3(
        k1 + k4 * u.y + k6 * u.z + k7 * u.y * u.z,
        k2 + k5 * u.z + k4 * u.x + k7 * u.z * u.x,
        k3 + k6 * u.x + k5 * u.y + k7 * u.x * u.y);
    return vec4(grad, val);
}

void eval_snow_3d_grain(
    vec3 wp,
    vec3 wn,
    float cam_dist,
    float target_amp,
    float fine_w,
    float wall_micro_w,
    float open_snow_w,
    out vec3 out_pert_wn,
    out vec3 out_vals) {
    mat3 rot2 = mat3(
        vec3( 0.7986355,  0.0000000, -0.6018150),
        vec3( 0.2917657,  0.8746197,  0.3871862),
        vec3( 0.5263593, -0.4848096,  0.6985023)
    );
    float drift_val = qnoise3_snow(wp * 0.35 + vec3(3.7, 1.2, 9.1));
    // Crisp sunlit granular snow crust relief (22 m^-1 & 55 m^-1, matched identically to TerrainMaterial).
    float dimp_fade = 1.0 - smoothstep(18.0, 56.0, cam_dist);
    float grn_fade  = 1.0 - smoothstep(8.0, 32.0, cam_dist);

    vec3 g_raw = vec3(0.0);
    float n1_val = 0.5;
    if (dimp_fade > 0.005) {
        vec4 n1 = qnoise3_grad(wp * 22.0 + vec3(3.1, 1.7, 7.4));
        g_raw += n1.xyz * (target_amp * 0.56 * dimp_fade);
        n1_val = mix(0.5, n1.w, dimp_fade);
    }
    float n2_val = 0.5;
    if (grn_fade > 0.005) {
        vec4 n2 = qnoise3_grad(rot2 * (wp * 55.0) + vec3(7.3, 13.1, 4.7));
        vec3 g2_w = transpose(rot2) * n2.xyz;
        g_raw += g2_w * (target_amp * fine_w * grn_fade);
        n2_val = mix(0.5, n2.w, grn_fade);
    }

    // Fine 78 m^-1 matte granular normal breakup strictly on cohesive/side-slope cut walls, broken rim crests, and dry powder.
    if (wall_micro_w > 0.005 && cam_dist < 15.0) {
        mat3 rot3 = mat3(
            vec3( 0.5877853,  0.8090170,  0.0000000),
            vec3(-0.5200261,  0.3778211,  0.7660444),
            vec3( 0.6197429, -0.4502696,  0.6427876)
        );
        vec4 n3 = qnoise3_grad(rot3 * (wp * 78.0) + vec3(11.9, 5.3, 19.1));
        vec3 g3_w = transpose(rot3) * n3.xyz;
        float micro_fade = 1.0 - smoothstep(4.0, 15.0, cam_dist);
        g_raw += g3_w * (target_amp * wall_micro_w * micro_fade);
    }

    vec3 g_tan = g_raw - wn * dot(g_raw, wn);
    float g_len = length(g_tan);
    if (g_len > target_amp) {
        g_tan *= (target_amp / g_len);
    }

    // Anisotropic wind-drifted alpine sastrugi micro-ripples (~1.8 m & ~0.65 m stretched 2.4:1 across wind, +-0.16 normal slope).
    vec3 g_sast = vec3(0.0);
    if (open_snow_w > 0.005 && cam_dist < 72.0) {
        float sast_fade = open_snow_w * (1.0 - smoothstep(32.0, 72.0, cam_dist));
        const vec2 wind1 = vec2(0.5547002, 0.8320503);
        const vec2 cross1 = vec2(-0.8320503, 0.5547002);
        const vec2 wind2 = vec2(0.3511234, 0.9363292);
        const vec2 cross2 = vec2(-0.9363292, 0.3511234);

        vec3 sp1 = vec3(dot(wp.xz, wind1) * 0.231, wp.y * 0.45, dot(wp.xz, cross1) * 0.556) + vec3(2.3, 0.9, 6.1);
        vec3 sp2 = vec3(dot(wp.xz, wind2) * 0.641, wp.y * 0.90, dot(wp.xz, cross2) * 1.538) + vec3(13.7, 4.2, 8.9);
        vec4 s1 = qnoise3_grad(sp1);
        vec4 s2 = qnoise3_grad(sp2);

        vec2 gs1_xz = wind1 * (s1.x * 0.417) + cross1 * s1.z;
        vec2 gs2_xz = wind2 * (s2.x * 0.417) + cross2 * s2.z;
        vec3 gs_raw = vec3(gs1_xz.x * 0.62 + gs2_xz.x * 0.38, 0.0, gs1_xz.y * 0.62 + gs2_xz.y * 0.38) * (0.245 * sast_fade);
        vec3 gs_tan = gs_raw - wn * dot(gs_raw, wn);
        float sl = length(gs_tan);
        if (sl > 0.175) {
            gs_tan *= (0.175 / sl);
        }
        g_sast = gs_tan;
    }

    out_pert_wn = normalize(wn - g_tan - g_sast);
    out_vals = vec3(drift_val, n1_val, n2_val);
}

float eval_snow_sparkle(vec3 wp, vec3 pert_wn, vec3 view_dir, vec3 sun_dir, float snow_fresh, float sun_direct_frac, float cam_dist, float lo_thr, float hi_thr) {
    if (cam_dist >= 26.0 || sun_direct_frac <= 0.005 || snow_fresh <= 0.005) {
        return 0.0;
    }
    vec3 half_vec = normalize(sun_dir + view_dir);
    float sun_facet = smoothstep(0.76, 0.98, dot(pert_wn, half_vec));
    if (sun_facet <= 0.002) {
        return 0.0;
    }
    mat3 rot2 = mat3(
        vec3( 0.7986355,  0.0000000, -0.6018150),
        vec3( 0.2917657,  0.8746197,  0.3871862),
        vec3( 0.5263593, -0.4848096,  0.6985023)
    );
    float grn_fade = 1.0 - smoothstep(6.0, 26.0, cam_dist);
    float crystal_a = qnoise3_snow(wp * 58.0 + view_dir * 0.45 + vec3(5.1, 8.7, 2.3));
    float crystal_b = qnoise3_snow(rot2 * (wp * 124.0) - view_dir * 0.55 + vec3(13.4, 2.9, 6.8));
    return sun_facet * smoothstep(lo_thr, hi_thr, crystal_a * 0.52 + crystal_b * 0.48)
         * snow_fresh * sun_direct_frac * grn_fade;
}

void fragment() {
    float snow_d = v_snow_meta.x;
    float canopy_shade = v_snow_meta.y;
    float patch_fade = v_snow_meta.w;

    float cam_dist = length(v_world_pos - CAMERA_POSITION_WORLD);
    float snow_fresh = clamp(u_snow_freshness, 0.0, 1.0);
    vec3 wn = normalize(v_world_nrm);

    float frag_d = v_track_data.x;
    float frag_rim = v_track_data.y;
    float frag_sharp = v_track_data.z;
    float frag_posthole = v_track_data.w;
    float raw_d = 0.0;
    float raw_rim = 0.0;
    float bspline_sharp = frag_sharp;
    vec2 tr_uv = (v_world_pos.xz - u_snow_track_origin_xz) / max(u_snow_track_span_m, 1.0);
    bool tr_valid = u_snow_track_enabled > 0.5 && tr_uv.x > 0.002 && tr_uv.x < 0.998 && tr_uv.y > 0.002 && tr_uv.y < 0.998;
    if (tr_valid) {
        vec4 tr_f = sample_track_bspline(tr_uv);
        raw_d = min(tr_f.r, snow_d * 0.94);
        raw_rim = tr_f.g;
        frag_d = mix(frag_d, raw_d * patch_fade, 0.65);
        frag_rim = mix(frag_rim, raw_rim * patch_fade, 0.65);
        bspline_sharp = clamp(tr_f.b, 0.0, 1.0);
        frag_sharp = max(frag_sharp, tr_f.b);
        frag_posthole = max(frag_posthole, tr_f.a);
    }

    float in_pit = smoothstep(0.006, 0.032, frag_d);
    float on_rim = smoothstep(0.004, 0.025, frag_rim) * (1.0 - in_pit * 0.85);
    float in_disturbed = max(in_pit, on_rim);
    float wall_t = smoothstep(0.06, 0.50, 1.0 - wn.y) * max(in_pit, on_rim * 0.5);
    float steep_wall = smoothstep(0.78, 0.34, abs(wn.y)) * max(in_pit, on_rim * 0.65);

    float wall_sharp = clamp(bspline_sharp, 0.0, 1.0);
    float cohesive_t = smoothstep(0.15, 0.55, wall_sharp);
    float fluffy_zone = (1.0 - cohesive_t) * in_disturbed;
    float apron_scuff = smoothstep(0.003, 0.015, max(frag_rim, frag_d)) * cohesive_t * (1.0 - in_pit * 0.45);
    float cohesive_wall_w = clamp(max(steep_wall, wall_t * 0.85) * cohesive_t, 0.0, 1.0);
    float cohesive_rim_w = clamp(on_rim * cohesive_t, 0.0, 1.0);

    float disturbed_w = clamp(max(steep_wall, max(wall_t * 0.85, max(on_rim * 0.85, apron_scuff * 0.60))), 0.0, 1.0);
    float fluffy_amp = mix(0.145, 0.185, wall_t);
    float amp_disturbed = mix(fluffy_amp, mix(0.22, 0.38, disturbed_w), cohesive_t);
    float target_amp = mix(0.20, amp_disturbed, in_disturbed);

    vec3 pert_wn;
    vec3 det_c;
    float cohesive_grain_w = max(cohesive_wall_w, cohesive_rim_w * 0.88);
    float fine_grain_w = mix(mix(0.46, 0.54, cohesive_grain_w), 0.62, fluffy_zone);
    float wall_micro_w = clamp(0.26 * cohesive_wall_w + 0.22 * cohesive_rim_w + 0.24 * fluffy_zone, 0.0, 0.34);
    float open_snow_w = clamp(1.0 - in_disturbed * 0.85, 0.0, 1.0);
    eval_snow_3d_grain(v_tri_pos, wn, cam_dist, target_amp, fine_grain_w, wall_micro_w, open_snow_w, pert_wn, det_c);

    // Physical ~0.84-0.87 fresh snow albedo with crisp +-0.035 fine micro-variation (keeps cast shadows smooth & clean sky-blue).
    float alb_grain_w = mix(1.0, 0.78, fluffy_zone);
    vec3 snow_alb = vec3(0.84, 0.87, 0.91)
                  * (1.0 + (0.040 * det_c.z - 0.020) * alb_grain_w)
                  * (1.0 + (0.030 * det_c.y - 0.015) * alb_grain_w)
                  * (0.988 + 0.024 * det_c.x);
    snow_alb *= 1.0 - 0.042 * steep_wall * cohesive_t * (1.0 - det_c.y) + 0.032 * steep_wall * cohesive_t * det_c.z;
    snow_alb *= 1.0 - 0.032 * cohesive_rim_w * (1.0 - det_c.y) + 0.028 * cohesive_rim_w * det_c.z;
    snow_alb *= 1.0 + 0.028 * apron_scuff * (det_c.z - 0.5);

    vec3 view_dir = normalize(CAMERA_POSITION_WORLD - v_world_pos);
    vec3 sun_dir = normalize(u_sun_dir);
    float snow_glint = eval_snow_sparkle(v_tri_pos, pert_wn, view_dir, sun_dir, snow_fresh, u_sun_direct_frac, cam_dist, 0.62, 0.87);

    float r_eff = mix(mix(0.16, 0.26, frag_posthole), 0.36, fluffy_zone);
    float sky_vf = 1.0 - frag_d / sqrt(frag_d * frag_d + r_eff * r_eff);
    float deep_t = smoothstep(0.04, 0.52, frag_d) * (1.0 - sky_vf) * in_pit;
    vec3 cavity_tint = mix(vec3(0.64, 0.75, 0.90), vec3(0.74, 0.85, 0.97), fluffy_zone);
    snow_alb *= mix(vec3(1.0), cavity_tint, deep_t * mix(0.62, 0.58, fluffy_zone));

    float shaft_t = smoothstep(0.34, 0.52, frag_d)
                  * smoothstep(0.32, 0.72, frag_posthole)
                  * cohesive_t
                  * (1.0 - fluffy_zone)
                  * (1.0 - smoothstep(0.12, 0.30, sky_vf))
                  * smoothstep(0.22, 0.78, wn.y)
                  * smoothstep(0.65, 0.98, patch_fade)
                  * in_pit;
    snow_alb *= mix(vec3(1.0), vec3(0.26, 0.30, 0.34), shaft_t);

    float shallow_pack = 1.0 - smoothstep(0.12, 0.18, snow_d);
    float punch_through = smoothstep(snow_d * 0.86, snow_d * 0.94, frag_d) * shallow_pack * (1.0 - wall_t * 0.85);
    if (punch_through > 0.005) {
        snow_alb = mix(snow_alb, vec3(0.11, 0.085, 0.06), punch_through * 0.65);
    }

    snow_alb *= mix(vec3(1.0), vec3(0.58, 0.65, 0.76), canopy_shade * 0.72);

    float mid_ao = mix(0.82, 0.89, fluffy_zone);
    float ao_final = mix(mix(1.0, mid_ao, deep_t), 0.40, shaft_t);

    if (patch_fade < 0.99 && tr_valid && (raw_d > 0.002 || raw_rim > 0.002)) {
        float handoff_w = 1.0 - patch_fade;
        float h_pit = smoothstep(0.003, 0.038, raw_d);
        float h_rim = smoothstep(0.002, 0.020, raw_rim) * (1.0 - h_pit);
        const float h_texel = 4.0 / 1024.0;
        vec2 hl = textureLod(u_snow_track_tex, clamp(tr_uv + vec2(-h_texel, 0.0), vec2(0.002), vec2(0.998)), 0.0).rg;
        vec2 hr = textureLod(u_snow_track_tex, clamp(tr_uv + vec2( h_texel, 0.0), vec2(0.002), vec2(0.998)), 0.0).rg;
        vec2 hu = textureLod(u_snow_track_tex, clamp(tr_uv + vec2(0.0, -h_texel), vec2(0.002), vec2(0.998)), 0.0).rg;
        vec2 hd = textureLod(u_snow_track_tex, clamp(tr_uv + vec2(0.0,  h_texel), vec2(0.002), vec2(0.998)), 0.0).rg;
        float hh_l = hl.g - min(hl.r, snow_d * 0.94);
        float hh_r = hr.g - min(hr.r, snow_d * 0.94);
        float hh_u = hu.g - min(hu.r, snow_d * 0.94);
        float hh_d = hd.g - min(hd.r, snow_d * 0.94);
        float h_step = max(u_snow_track_span_m * h_texel, 0.05);
        float h_dhdx = clamp((hh_r - hh_l) / (2.0 * h_step), -1.8, 1.8);
        float h_dhdz = clamp((hh_d - hh_u) / (2.0 * h_step), -1.8, 1.8);
        vec3 h_raw_pert = vec3(-h_dhdx * 1.25, 0.0, -h_dhdz * 1.25);
        vec3 h_tan_pert = h_raw_pert - pert_wn * dot(h_raw_pert, pert_wn);
        vec3 h_world_nrm = normalize(pert_wn + h_tan_pert);
        float h_nrm_w = clamp(max(h_pit, h_rim * 0.78) * handoff_w, 0.0, 1.0);
        pert_wn = normalize(mix(pert_wn, h_world_nrm, h_nrm_w));

        snow_alb *= mix(vec3(1.0), vec3(0.95, 0.97, 0.995), h_pit * handoff_w * 0.50);
        ao_final = min(ao_final, mix(1.0, 0.91, h_pit * handoff_w));
    }

    float n_dot_v = dot(pert_wn, view_dir);
    if (n_dot_v < 0.14) {
        pert_wn = normalize(pert_wn + view_dir * (0.14 - n_dot_v));
    }

    float snow_rgh = clamp(mix(0.76, 0.87, wall_t) + 0.08 * apron_scuff - 0.09 * frag_sharp * (1.0 - wall_t) * in_pit, 0.56, 0.95);
    snow_rgh = mix(snow_rgh, clamp(0.86 + 0.06 * det_c.z, 0.84, 0.92), max(cohesive_wall_w * 0.90, cohesive_rim_w * 0.65));
    snow_rgh = mix(snow_rgh, 0.92, fluffy_zone * 0.92);
    float wall_glint = snow_glint * (1.0 - cohesive_wall_w * 0.75) * (1.0 - shaft_t * 0.90) * (1.0 - fluffy_zone * 0.55);
    snow_rgh = mix(snow_rgh, 0.10, wall_glint * 0.92);

    NORMAL = normalize((VIEW_MATRIX * vec4(pert_wn, 0.0)).xyz);
    ALBEDO = snow_alb;
    ROUGHNESS = snow_rgh;
    SPECULAR = clamp(mix(0.11, 0.05, fluffy_zone) + wall_glint * 0.82, 0.0, 0.95);
    AO = ao_final;
    AO_LIGHT_AFFECT = 0.12;
    vec3 open_backlight = vec3(0.32, 0.42, 0.54) * mix(0.78, 1.0, snow_fresh);
    BACKLIGHT = mix(open_backlight, vec3(0.42, 0.52, 0.64), fluffy_zone) * (1.0 - shaft_t * 0.88);
}

void light() {
    // Apply analytical 3D snow-clod directional shadow strictly to direct directional sunlight ATTENUATION
    // (zero effect on ambient skylight, zero double-darkening inside monolith/tree cast shadows, seamless 18 m match to TerrainMaterial).
    float atten = ATTENUATION;
    if (LIGHT_IS_DIRECTIONAL && u_chunk_shadow_enabled > 0.5) {
        vec2 sh_uv = (v_world_pos.xz - u_snow_track_origin_xz) / max(u_snow_track_span_m, 1.0);
        if (sh_uv.x > 0.002 && sh_uv.x < 0.998 && sh_uv.y > 0.002 && sh_uv.y < 0.998) {
            float sh_edge = smoothstep(0.002, 0.03, min(min(sh_uv.x, 1.0 - sh_uv.x), min(sh_uv.y, 1.0 - sh_uv.y)));
            float chunk_sh = texture(u_chunk_shadow_tex, sh_uv).r * sh_edge * smoothstep(0.0, 0.12, v_snow_meta.w);
            atten *= (1.0 - clamp(chunk_sh * 1.15, 0.0, 0.96));
        }
    }

    // Exact Godot 4 Burley diffuse + BACKLIGHT matching TerrainMaterial's void light() identically.
    float ndl = max(dot(NORMAL, LIGHT), 0.0);
    float ndv = max(dot(NORMAL, VIEW), 0.0);
    vec3 vh = VIEW + LIGHT;
    float vh_len = length(vh);
    vec3 h = vh_len > 0.0001 ? (vh / vh_len) : NORMAL;
    float ldh = max(dot(LIGHT, h), 0.0);
    float fd90_m1 = 2.0 * ldh * ldh * ROUGHNESS - 0.5;
    float omv = 1.0 - ndv;
    float omv5 = omv * omv * omv * omv * omv;
    float oml = 1.0 - ndl;
    float oml5 = oml * oml * oml * oml * oml;
    float fd_v = 1.0 + fd90_m1 * omv5;
    float fd_l = 1.0 + fd90_m1 * oml5;
    float diff_brdf = (1.0 / PI) * fd_v * fd_l * ndl;
    float back_ndl = max(dot(NORMAL, -LIGHT), 0.0);
    DIFFUSE_LIGHT += LIGHT_COLOR * atten * (diff_brdf + BACKLIGHT * (back_ndl / PI));

    // Exact Godot 4 Schlick-GGX specular micro-facet sparkle strictly gated by atten.
    if (ndl > 0.0) {
        float ndh = max(dot(NORMAL, h), 0.0);
        float a = max(ROUGHNESS * ROUGHNESS, 0.002);
        float a2 = a * a;
        float d_denom = (ndh * a2 - ndh) * ndh + 1.0;
        float D = a2 / max(PI * d_denom * d_denom, 0.00001);
        float lambda_v = ndl * sqrt((-ndv * a2 + ndv) * ndv + a2);
        float lambda_l = ndv * sqrt((-ndl * a2 + ndl) * ndl + a2);
        float V = 0.5 / max(lambda_v + lambda_l, 0.0001);
        float f0 = 0.04 * SPECULAR_AMOUNT;
        float omh = 1.0 - ldh;
        float F = f0 + (1.0 - f0) * (omh * omh * omh * omh * omh);
        SPECULAR_LIGHT += LIGHT_COLOR * atten * ndl * (D * V * F);
    }
}
";
}
