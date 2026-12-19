using System;
using Godot;
using MikeSurvival.Model;

namespace MikeSurvival.Godot;

public partial class TerrainStreamer3D
{
    private const byte SurfGrass = 0;
    private const byte SurfDirt = 1;
    private const byte SurfRock = 2;
    private const byte SurfSnow = 3;
    private const byte SurfGravel = 4;
    private const byte SurfRoad = 5;
    private const byte SurfSand = 6;
    private const byte SurfMud = 7;

    // Understory light response. Forest-floor light is the Beer-Lambert transmitted fraction through the
    // crown-shade mask and the cell canopy. Shade-tolerant understory (grouseberry/whortleberry, sedges,
    // ferns, wildflowers) persists at a small fraction of full light under spruce-fir, so density is floored.
    private const float ShadeTolerantUnderstoryFloor = 0.20f;           // [D] minimum density multiplier in deep shade
    private const float WildflowerLightLowFrac = 0.35f;                 // [D] wildflowers need more light than sedges
    private const float WildflowerLightHighFrac = 0.80f;                // [D]
    private const float WildflowerShadeFloor = 0.08f;                   // [D]
    private const float RockSoilPocketMaxSlope = 0.55f;                 // rise/run (~29 deg): regolith does not rest on steeper rock
    private const float RockSoilPocketConcavityLowM = 0.02f;            // [D] neighbor-mean minus center height where soil begins to collect
    private const float RockSoilPocketConcavityHighM = 0.15f;           // [D]
    private const float ConiferLitterRadiusBaseM = 0.8f;                // [D] trunk flare + duff mound
    private const float ConiferLitterRadiusPerHeightM = 0.09f;          // [D] spruce-fir crown radius ~ 0.1 x height (drip zone)
    private const float ConiferLitterRadiusMinM = 1.2f;                 // [D]
    private const float ConiferLitterRadiusMaxM = 3.2f;                 // [D]
    private const float ConiferLitterMaxCover = 0.42f;                  // [D] fraction of ground under crown that is duff at trunk
    private const float ConiferLitterPatchCellM = 1.5f;                 // [D] patch scale of duff vs. moss/wildflower/grass mosaic
    private const float KrummholzMaxHeightM = 4.0f;                     // [D] wind-stunted stems at treeline
    private const float KrummholzMaxLeanRad = 0.20f;                    // [D] wind-flagging lean
    private const float RockTreeSafetyMarginM = 0.60f;
    private const int SubCellSplitInstanceThreshold = 96;

    private static readonly Meter OpenWaterDepthThresholdMeters = SnowpackPhysics.OpenWaterSnowMeltDepthMeters;
    private static readonly Fraction OpenWaterWetnessThreshold = Fraction.Of(0.005);

    // Mean ring radii (m) from the bark-off snag mesh; the basal ring is at y = 0.
    private static readonly float[] SnagBoleRadiiM =
    {
        0.277288f, 0.251241f, 0.231850f, 0.216994f, 0.205412f, 0.196170f,
        0.188589f, 0.182292f, 0.176915f, 0.172127f, 0.167880f, 0.163790f,
        0.159801f, 0.156010f, 0.152347f, 0.148949f, 0.145930f, 0.142912f,
        0.139869f, 0.136780f, 0.133390f, 0.130553f, 0.127902f, 0.125308f,
        0.122754f, 0.120227f, 0.118014f, 0.116068f, 0.114130f, 0.112338f,
        0.110154f, 0.107701f, 0.105591f, 0.103492f, 0.101384f, 0.099287f,
        0.097269f, 0.095441f, 0.093647f, 0.091794f, 0.089954f, 0.087701f,
        0.085478f, 0.083238f, 0.080965f, 0.078688f, 0.076369f
    };

    // Source dimensions (m) shared by the three Colorado conifer forms.
    private const float ColoradoHeightM = 19.425f;
    private const float ColoradoCrownRadiusM = 3.561f;
    private static readonly float[] ColoradoBoleRadiiM =
    {
        0.52f, 0.488f, 0.461f, 0.448f, 0.431f, 0.416f, 0.406f, 0.397f,
        0.386f, 0.372f, 0.361f, 0.357f, 0.356f, 0.351f, 0.339f, 0.324f,
        0.310f, 0.300f, 0.290f, 0.278f, 0.265f, 0.255f, 0.249f, 0.244f,
        0.236f, 0.223f, 0.209f, 0.196f, 0.185f, 0.174f, 0.161f, 0.148f,
        0.136f, 0.127f, 0.117f, 0.105f, 0.094f,
    };

    // Species is authoritative for retained bark. Unidentified records keep
    // their source classification, independent of the selected silhouette.
    private static bool UsesAspenBark(WorldFeature feature) => feature.Species switch
    {
        TreeSpecies.QuakingAspen => true,
        TreeSpecies.LodgepolePine or TreeSpecies.LimberPine or TreeSpecies.PonderosaPine
            or TreeSpecies.EngelmannSpruce or TreeSpecies.SubalpineFir => false,
        _ => feature.Kind is FeatureKind.TreeStump or FeatureKind.DeadfallLog
            ? feature.EcoGuild == PlantGuild.QuakingAspen
            : feature.Kind == FeatureKind.DeciduousTree,
    };

    // The surfaces of each fallen stem share a decay fraction, water content,
    // source substrate, and lightning state. These channels encode shader state, not tint.
    internal static Color FallenStemState(
        byte decay,
        float woodMoisture,
        bool isAspen,
        bool isCharred,
        EcoFallenLogSource cause)
    {
        float substrate = cause == EcoFallenLogSource.SnagFall ? (isAspen ? 0.25f : 0f) : isAspen ? 0.5f : 1f;
        return new Color(decay / 255f, woodMoisture, substrate, isCharred ? 0.20f : 1f);
    }

    private static readonly Color AspenLightningColor = new Color(0.54f, 0.50f, 0.46f, 0.20f);

    private static int AspenVariant(uint hash) => (int)((hash >> 4) & 1u);

    private static Color AspenImpostorVariant(uint hash, bool lightningScarred = false)
    {
        Color bark = lightningScarred ? AspenLightningColor : Colors.White;
        bark.A = AspenVariant(hash);
        return bark;
    }

    private static Color ComputeConiferImpostorTint(uint tintHash, float cureFrac)
    {
        float t1 = (tintHash & 0xFFu) / 255.0f;
        float t2 = ((tintHash >> 8) & 0xFFu) / 255.0f;
        float paletteRoll = ((tintHash >> 16) & 0xFFu) / 255.0f;
        float cureWarm = Math.Clamp(cureFrac, 0.0f, 1.0f) * 0.04f;

        Color baseTint;
        if (paletteRoll < 0.09f)
        {
            float v = 0.64f + t1 * 0.14f;
            baseTint = new Color(v * 1.02f, v * 0.98f, v * 0.93f);
        }
        else if (paletteRoll < 0.38f)
        {
            baseTint = new Color(
                0.62f + t1 * 0.14f,
                0.65f + t2 * 0.13f,
                0.50f + t1 * 0.12f);
        }
        else if (paletteRoll < 0.72f)
        {
            baseTint = new Color(
                0.48f + t1 * 0.12f,
                0.57f + t2 * 0.13f,
                0.53f + t1 * 0.12f);
        }
        else
        {
            baseTint = new Color(
                0.54f + t1 * 0.12f,
                0.63f + (t1 * 0.5f + t2 * 0.5f) * 0.13f,
                0.54f + t2 * 0.12f);
        }

        return new Color(
            Math.Clamp(baseTint.R + cureWarm, 0f, 0.95f),
            Math.Clamp(baseTint.G + cureWarm * 0.45f, 0f, 0.95f),
            Math.Clamp(baseTint.B - cureWarm * 0.35f, 0f, 0.95f));
    }
}
