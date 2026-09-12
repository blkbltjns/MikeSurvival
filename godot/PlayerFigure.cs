using Godot;

namespace MikeSurvival.Godot;

/// <summary>The survivor's figure, drawn from code: head, torso, legs, and the
/// 20 kg can at the hand while it is carried. Faces the direction of
/// travel.</summary>
public partial class PlayerFigure : Node2D
{
    private static readonly Color SkinColor = new Color(0.87f, 0.72f, 0.56f);
    private static readonly Color ShirtColor = new Color(0.20f, 0.45f, 0.75f);
    private static readonly Color PantsColor = new Color(0.24f, 0.24f, 0.30f);
    private static readonly Color CanColor = new Color(0.62f, 0.63f, 0.66f);

    /// <summary>Direction of travel: +1 right, -1 left.</summary>
    public double Facing { get; set; } = 1.0;

    /// <summary>Whether the 20 kg one-hand can is in the hand.</summary>
    public bool Carrying { get; set; }

    public override void _Draw()
    {
        float face = Facing >= 0.0 ? 1.0f : -1.0f;
        DrawRect(Mirrored(face, -7f, -34f, 14f, 22f), ShirtColor);
        DrawRect(Mirrored(face, -6f, -12f, 5f, 34f), PantsColor);
        DrawRect(Mirrored(face, 1f, -12f, 5f, 34f), PantsColor);
        DrawCircle(new Vector2(0f, -41f), 7.0f, SkinColor);
        if (Carrying) DrawRect(Mirrored(face, 9f, -22f, 8f, 14f), CanColor);
    }

    /// <summary>A rectangle mirrored about the figure's centre line, so the
    /// draw calls never take a negative extent.</summary>
    private static Rect2 Mirrored(float face, float x, float y, float width,
        float height)
        => face >= 0.0f
            ? new Rect2(x, y, width, height)
            : new Rect2(-(x + width), y, width, height);
}
