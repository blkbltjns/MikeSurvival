using System;
using System.IO;
using System.Security.Cryptography;
using Godot;
using MikeSurvival.Model;

namespace MikeSurvival.Godot;

public sealed partial class WildernessAssets
{
    // Calibrated against the Xfrog CL08 pine bark roughness reference (design/shell-design.md).
    private const float EngelmannSpruceBarkRoughness = 0.82111456f;

    // Optional local wood/bark override textures live outside res:// and are never
    // serialized by the asset baker. Each species override is verified by SHA-256 independently.
    public void BindOptionalWoodOverrides()
    {
        BindOptionalConiferBark(
            TreeSpecies.EngelmannSpruce,
            folder: "engelmann",
            prefix: "Bark01",
            colorHash: "64333f8279398155549c3ff6ce7b737a69193b43a3b27100c1e426081ecbee67",
            normalHash: "45067afa20c7ce4fb38329cba4cd09310894d3dcb931b0c73a1d0e7a0e44441b",
            roughness: EngelmannSpruceBarkRoughness,
            tileSizeMeters: new Vector2(0.75f, 3.0f));
        BindOptionalConiferBark(
            TreeSpecies.LodgepolePine,
            folder: "lodgepole",
            prefix: "Pine",
            colorHash: "0e5595ceefcd3658fd8738a9acffacc0494d63e9ecfd08c259a9a62009b0f323",
            normalHash: "bf55ae685b455ee968742d6b32aaff9bc5d927addba9888ddca6679ddd5bd788",
            roughness: 1.0f,
            tileSizeMeters: null,
            specular: 0.0f);
        BindOptionalFallenPineWood();
    }

    private void BindOptionalConiferBark(
        TreeSpecies species,
        string folder,
        string prefix,
        string colorHash,
        string normalHash,
        float roughness,
        Vector2? tileSizeMeters,
        float? specular = null)
    {
        string directory = $"user://personal-materials/{folder}/";
        if (!Directory.Exists(ProjectSettings.GlobalizePath(directory)))
            return;

        ImageTexture? albedoTex = null;
        ImageTexture? normalTex = null;
        try
        {
            albedoTex = LoadOptionalWoodMap(folder, $"{prefix}-base.png", colorHash, isNormalMap: false);
            normalTex = LoadOptionalWoodMap(folder, $"{prefix}-normal.png", normalHash, isNormalMap: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            albedoTex?.Dispose();
            normalTex?.Dispose();
            GD.PushWarning($"Keeping default {species} bark. {ex.Message}");
            return;
        }

        _optionalWoodOverrideTextures.Add(albedoTex);
        _optionalWoodOverrideTextures.Add(normalTex);

        // A complete cylindrical scan fits one turn around the lower stem.
        // A metrically scaled bark tile uses its own nominal pitch.
        foreach (MeshAsset[] tier in new[] { ConiferTreeVariants, ConiferTreeLod2Variants })
        {
            foreach (MeshAsset tree in tier)
            {
                if (tree?.Parts == null || tree.Parts.Count == 0)
                    continue;
                Mesh mesh = tree.Parts[0].Mesh;
                if (mesh == null || mesh.GetSurfaceCount() == 0)
                    continue;
                if (mesh.SurfaceGetMaterial(0) is not ShaderMaterial source)
                    continue;

                ShaderMaterial bark = CreateBarkOverrideMaterial(
                    source, albedoTex, normalTex, roughness, tileSizeMeters, specular);
                RegisterGroundSeamMaterial(bark);
                tree.BindBark(species, 0, bark);

                if (mesh.GetSurfaceCount() > 1
                    && mesh.SurfaceGetMaterial(1) is ShaderMaterial branchSource
                    && ReferenceEquals(branchSource.Shader, _treeBarkSeamShader))
                {
                    ShaderMaterial branchBark = CreateBarkOverrideMaterial(
                        branchSource, albedoTex, normalTex, roughness, tileSizeMeters, specular);
                    RegisterGroundSeamMaterial(branchBark);
                    tree.BindBark(species, 1, branchBark);
                }
            }
        }
    }

    private static ShaderMaterial CreateBarkOverrideMaterial(
        ShaderMaterial source,
        ImageTexture albedoTex,
        ImageTexture normalTex,
        float roughness,
        Vector2? tileSizeMeters,
        float? specular)
    {
        var bark = (ShaderMaterial)source.Duplicate(false);
        bark.SetShaderParameter("u_albedo_tex", albedoTex);
        bark.SetShaderParameter("u_normal_tex", normalTex);
        bark.SetShaderParameter("u_has_normal", 1.0f);
        bark.SetShaderParameter("u_normal_scale", 1.0f);
        bark.SetShaderParameter("u_has_ao", 0.0f);
        bark.SetShaderParameter("u_has_roughness", 0.0f);
        bark.SetShaderParameter("u_has_disp", 0.0f);
        bark.SetShaderParameter("u_roughness", roughness);
        if (specular is float strength)
            bark.SetShaderParameter("u_specular", strength);
        if (tileSizeMeters is Vector2 tileSize)
            bark.SetShaderParameter("u_bark_tile_size_m", tileSize);
        else
            bark.SetShaderParameter("u_bark_whole_stem", true);
        return bark;
    }

    private void BindOptionalFallenPineWood()
    {
        const string folder = "fallen-pine";
        if (!Directory.Exists(ProjectSettings.GlobalizePath($"user://personal-materials/{folder}/")))
            return;
        if (FallenDeadSnag?.Parts == null || FallenDeadSnag.Parts.Count == 0)
            return;

        Mesh snagMesh = FallenDeadSnag.Parts[0].Mesh;
        if (snagMesh == null || snagMesh.GetSurfaceCount() == 0)
            return;
        if (snagMesh.SurfaceGetMaterial(0) is not ShaderMaterial source)
            return;

        ImageTexture? albedoTex = null;
        ImageTexture? normalTex = null;
        ImageTexture? ormTex = null;
        try
        {
            albedoTex = LoadOptionalWoodMap(
                folder,
                "Wood-base.png",
                "b1628c41b64ea9e4a381c28703e2759ad9dd2bf5d8baa425b0d0b26cf8888caf",
                isNormalMap: false);
            normalTex = LoadOptionalWoodMap(
                folder,
                "Wood-normal.png",
                "69e3c0da7f951e15a7a6077fbf67733dbb9843773c15851a832373ae64a4284e",
                isNormalMap: true);
            // Packed ORM map channel layout: R = Ambient Occlusion, G = Roughness, B = Metallic.
            ormTex = LoadOptionalWoodMap(
                folder,
                "Wood-orm.png",
                "345d5d453c0acfa882055b3f33567e270a3c0e1818cc42fdcfcf3c4d3047d589",
                isNormalMap: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            albedoTex?.Dispose();
            normalTex?.Dispose();
            ormTex?.Dispose();
            GD.PushWarning($"Keeping default fallen pine wood. {ex.Message}");
            return;
        }

        _optionalWoodOverrideTextures.Add(albedoTex);
        _optionalWoodOverrideTextures.Add(normalTex);
        _optionalWoodOverrideTextures.Add(ormTex);

        // Share one surface binding across the three pine species.
        var wood = (ShaderMaterial)source.Duplicate(false);
        wood.SetShaderParameter("u_stripped_albedo", albedoTex);
        wood.SetShaderParameter("u_stripped_normal", normalTex);
        wood.SetShaderParameter("u_stripped_orm_tex", ormTex);
        wood.SetShaderParameter("u_weathered_scan", 1.0f);
        RegisterGroundSeamMaterial(wood);
        FallenDeadSnag.BindBark(TreeSpecies.LodgepolePine, 0, wood);
        FallenDeadSnag.ShareBarkVariant(TreeSpecies.LimberPine, TreeSpecies.LodgepolePine);
        FallenDeadSnag.ShareBarkVariant(TreeSpecies.PonderosaPine, TreeSpecies.LodgepolePine);
    }

    private static ImageTexture LoadOptionalWoodMap(string folder, string file, string expectedSha256, bool isNormalMap)
    {
        string path = ProjectSettings.GlobalizePath($"user://personal-materials/{folder}/{file}");
        byte[] rawBytes = File.ReadAllBytes(path);
        if (!Convert.ToHexString(SHA256.HashData(rawBytes)).Equals(expectedSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Unexpected {folder} map {file}");
        using var image = new Image();
        if (image.LoadPngFromBuffer(rawBytes) != Error.Ok || image.GenerateMipmaps(isNormalMap) != Error.Ok)
            throw new InvalidDataException($"Cannot decode {folder} map {file}");
        return ImageTexture.CreateFromImage(image);
    }
}
