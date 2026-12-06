using Godot;

namespace MikeSurvival.Godot;

/// <summary>The air between the camera and the country: a soft darkening at
/// the frame's edges and a thin wash of the hour's own colour over
/// everything, which is what ties the sky, the land, and the survivor
/// together as one image instead of three layers stacked up. Drawn above the
/// world and below the readout, so the numbers stay crisp.</summary>
public partial class Grade : CanvasLayer
{
    /// <summary>How hard the frame darkens at its edges.</summary>
    private const float VignetteStrength = 0.42f;

    /// <summary>How strong the hour's wash is over the finished frame.</summary>
    private const float WashStrength = 0.10f;

    private const string VignetteShader = """
        shader_type canvas_item;
        uniform float strength = 0.4;
        void fragment() {
            float d = distance(UV, vec2(0.5, 0.48));
            float v = smoothstep(0.34, 0.92, d);
            COLOR = vec4(0.02, 0.03, 0.05, v * strength);
        }
        """;

    private ShaderMaterial _vignetteMaterial = new ShaderMaterial();
    private ColorRect _wash = new ColorRect();

    public override void _Ready()
    {
        Layer = 6;
        _vignetteMaterial.Shader = new Shader { Code = VignetteShader };
        _vignetteMaterial.SetShaderParameter("strength", VignetteStrength);
        AddChild(new ColorRect
        {
            Color = Colors.White,
            Material = _vignetteMaterial,
            MouseFilter = Control.MouseFilterEnum.Ignore,
        });
        if (GetChild(0) is ColorRect Frame) Frame.SetAnchorsPreset(
            Control.LayoutPreset.FullRect);
        _wash.Color = new Color(0f, 0f, 0f, 0f);
        _wash.MouseFilter = Control.MouseFilterEnum.Ignore;
        AddChild(_wash);
        _wash.SetAnchorsPreset(Control.LayoutPreset.FullRect);
    }

    /// <summary>Sets the wash to the hour's own colour, so the whole frame
    /// leans warm at dawn and dusk and cold at night.</summary>
    public void Update(Palette.Key look)
    {
        Color Wash = look.SunGlow.Lerp(look.Haze, 0.45f);
        _wash.Color = new Color(Wash.R, Wash.G, Wash.B, WashStrength);
    }
}
