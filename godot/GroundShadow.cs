using System;
using Godot;

namespace MikeSurvival.Godot;

/// <summary>The survivor's own shadow, drawn on its own so it can follow the
/// feet every frame while the ground under it is drawn only when the light
/// changes. A soft ellipse at the feet: long when the sun stands low, and
/// pulled the other way from the sun.</summary>
public partial class GroundShadow : Node2D
{
    private const int Points = 22;
    private readonly Vector2[] _shadowPolygon = new Vector2[Points];

    private float _x;
    private float _y;
    private float _lightStrength = 1f;
    private float _sunLean;
    private bool _shown;

    /// <summary>Where the feet are this frame, and how the sun stands.</summary>
    public void Update(float x, float y, double hour)
    {
        _x = x;
        _y = y;
        float Elevation = Palette.Elevation(hour);
        _lightStrength = Mathf.Clamp(Elevation * 1.6f + 0.35f, 0.12f, 1.0f);
        _sunLean = -Palette.Azimuth(hour) * 2.0f + 1.0f;
        _shown = true;
        QueueRedraw();
    }

    public override void _Draw()
    {
        if (!_shown) return;
        float Long = 20f + 46f * (1.0f - _lightStrength);
        for (int i = 0; i < Points; i++)
        {
            float T = i / (float)Points * MathF.Tau;
            _shadowPolygon[i] = new Vector2(_x + MathF.Cos(T) * Long
                - _sunLean * Long * 0.55f,
                _y + MathF.Sin(T) * 4.5f + 1.0f);
        }
        DrawColoredPolygon(_shadowPolygon,
            new Color(0.05f, 0.06f, 0.09f, 0.34f * _lightStrength));
    }
}
