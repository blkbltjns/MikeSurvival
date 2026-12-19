using System;
using Godot;

namespace MikeSurvival.Godot;

public sealed partial class WildernessAssets
{
    private static ImageTexture LoadTreeImpostorTexture(string resPath)
    {
        using Image image = LoadImageFile(resPath)
            ?? throw new System.IO.FileNotFoundException($"Missing required tree impostor texture: {resPath}");
        image.Convert(Image.Format.Rgba8);
        image.GenerateMipmaps();
        return ImageTexture.CreateFromImage(image);
    }

    private ArrayMesh BuildTreeImpostorMesh(
        ImageTexture albedoProjectionTex,
        bool isFarRing,
        ImageTexture crownGeometryTex,
        ImageTexture? shadowMaskTex = null,
        bool isDeciduous = false)
    {
        string shaderPath = isDeciduous
            ? (isFarRing ? "res://Shaders/deciduous_impostor_far.gdshader" : "res://Shaders/deciduous_impostor_near.gdshader")
            : (isFarRing ? "res://Shaders/conifer_impostor_far.gdshader" : "res://Shaders/conifer_impostor_near.gdshader");
        Shader shader = LoadRequiredShader(shaderPath);
        var shaderMaterial = new ShaderMaterial { Shader = shader };

        shaderMaterial.SetShaderParameter("u_albedo", albedoProjectionTex);
        shaderMaterial.SetShaderParameter("u_crown_geometry", crownGeometryTex);
        if (isDeciduous)
        {
            shaderMaterial.SetShaderParameter("u_albedo_color", AspenSummerColor);
            shaderMaterial.SetShaderParameter("u_world_origin_xz", _lastWorldOriginXZ);
            if (!float.IsNaN(_lastSeasonAspenLeaf))
            {
                shaderMaterial.SetShaderParameter("u_aspen_leaf_frac", _lastSeasonAspenLeaf);
                shaderMaterial.SetShaderParameter("u_aspen_autumn_frac", _lastSeasonAspenAutumn);
                shaderMaterial.SetShaderParameter("u_aspen_spring_frac", _lastSeasonAspenSpring);
            }
        }
        if (shadowMaskTex != null)
            shaderMaterial.SetShaderParameter("u_shadow_mask", shadowMaskTex);

        InitSnowUniformDefaults(shaderMaterial, includeSnowDensity: false);
        _treeImpostorMaterials.Add(shaderMaterial);
        if (isDeciduous)
            _deciduousImpostorMaterials.Add(shaderMaterial);

        // The shader rotates this single quad around the instance's own axis.
        var arrays = new global::Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = new Vector3[]
        {
            new(-0.5f, 0f, 0f), new(0.5f, 0f, 0f), new(0.5f, 1f, 0f), new(-0.5f, 1f, 0f),
        };
        arrays[(int)Mesh.ArrayType.Normal] = new[] { Vector3.Back, Vector3.Back, Vector3.Back, Vector3.Back };
        arrays[(int)Mesh.ArrayType.TexUV] = new Vector2[] { new(0, 1), new(1, 1), new(1, 0), new(0, 0) };
        arrays[(int)Mesh.ArrayType.Index] = new[] { 0, 3, 2, 0, 2, 1 };

        var arrayMesh = new ArrayMesh();
        arrayMesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        arrayMesh.SurfaceSetMaterial(0, shaderMaterial);
        arrayMesh.CustomAabb = new Aabb(new Vector3(-0.52f, -0.08f, -0.52f), new Vector3(1.04f, 1.16f, 1.04f));
        return arrayMesh;
    }

    private void EnsureFarImpostorUniforms()
    {
        SetFarTreeImpostorFadeMeters(_impostorFadeInMeters, _impostorFadeOutMeters);
    }

    public void SetFarTreeImpostorFadeMeters(float fadeInMeters, float fadeOutMeters = 1320.0f)
    {
        _impostorFadeInMeters = fadeInMeters;
        _impostorFadeOutMeters = fadeOutMeters;

        static void ApplyToMesh(ArrayMesh? mesh, float fadeIn, float fadeOut)
        {
            if (mesh == null || mesh.GetSurfaceCount() <= 0)
                return;
            if (mesh.SurfaceGetMaterial(0) is ShaderMaterial sm && GodotObject.IsInstanceValid(sm))
            {
                sm.SetShaderParameter("u_impostor_fade_in_m", fadeIn);
                sm.SetShaderParameter("u_impostor_fade_out_m", fadeOut);
            }
        }

        ApplyToMesh(ConiferImpostorMesh, fadeInMeters, fadeOutMeters);
        ApplyToMesh(DeciduousImpostorMesh, fadeInMeters, fadeOutMeters);
        if (TerrainMaterial != null && GodotObject.IsInstanceValid(TerrainMaterial))
            TerrainMaterial.SetShaderParameter("u_impostor_fade_out_m", fadeOutMeters);
    }
}
