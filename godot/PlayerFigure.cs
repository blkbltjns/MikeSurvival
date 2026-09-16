using System;
using Godot;

namespace MikeSurvival.Godot;

/// <summary>The survivor's figure, drawn from code: head, torso, two legs
/// swinging half a cycle apart, the free arm swinging against them, and the
/// 20 kg can at the hand while it is carried. Main drives the cycle from the
/// distance the body actually moved: <see cref="WalkPhase"/> advances with
/// travel and <see cref="WalkSwingAmount"/> eases toward 1 while moving and 0 while
/// standing, so a standing survivor stands still.</summary>
public partial class PlayerFigure : Node2D
{
    private static readonly Color SkinColor = new Color(0.87f, 0.72f, 0.56f);
    private static readonly Color ShirtColor = new Color(0.20f, 0.45f, 0.75f);
    private static readonly Color PantsColor = new Color(0.24f, 0.24f, 0.30f);
    private static readonly Color BootColor = new Color(0.16f, 0.13f, 0.11f);
    private static readonly Color CanColor = new Color(0.62f, 0.63f, 0.66f);

    /// <summary>Leg swing either side of straight down, in radians, at full
    /// walk amp.</summary>
    private const float MaxLegSwingRad = 0.55f;

    /// <summary>Arm swing either side of straight down, in radians, at full
    /// walk amp.</summary>
    private const float MaxArmSwingRad = 0.40f;

    private const float LegLengthPx = 34.0f;
    private const float ArmLengthPx = 26.0f;

    /// <summary>How far the body rises at the stride's passing position, at
    /// full walk amp.</summary>
    private const float BobPx = 3.0f;

    /// <summary>Direction of travel: +1 right, -1 left.</summary>
    public double Facing { get; set; } = 1.0;

    /// <summary>Whether the 20 kg one-hand can is in the hand.</summary>
    public bool Carrying { get; set; }

    /// <summary>The walk cycle's phase, in radians, advanced by distance
    /// travelled.</summary>
    public float WalkPhase { get; set; } = 0.0f;

    /// <summary>How much of the cycle shows: 1 while walking, easing to 0
    /// while standing.</summary>
    public float WalkSwingAmount { get; set; } = 0.0f;

    public override void _Draw()
    {
        float face = Facing >= 0.0 ? 1.0f : -1.0f;
        float legSwing = MaxLegSwingRad * WalkSwingAmount;
        float armSwing = MaxArmSwingRad * WalkSwingAmount;
        // The body is highest at the stride's passing position, when the
        // swinging leg passes the planted one.
        float bob = -BobPx * WalkSwingAmount * MathF.Abs(MathF.Cos(WalkPhase));

        // Far side first, so the near side reads over it.
        DrawLeg(WalkPhase + MathF.PI, legSwing, bob, true);
        DrawArm(WalkPhase, armSwing, bob, true);

        DrawRect(new Rect2(-7f, -34f + bob, 14f, 22f), ShirtColor);
        DrawCircle(new Vector2(0f, -41f + bob), 7.0f, SkinColor);
        DrawCircle(new Vector2(face * 6f, -40f + bob), 2.0f, SkinColor);

        DrawLeg(WalkPhase, legSwing, bob, false);
        if (Carrying) DrawCanArm(face, bob);
        else DrawArm(WalkPhase + MathF.PI, armSwing, bob, false);
    }

    private void DrawLeg(float phase, float swing, float bob, bool far)
    {
        Color color = far ? PantsColor.Darkened(0.3f) : PantsColor;
        var hip = new Vector2(far ? -3f : 3f, -12f + bob);
        float angle = swing * MathF.Sin(phase);
        var foot = hip + new Vector2(MathF.Sin(angle), MathF.Cos(angle))
            * LegLengthPx;
        DrawLine(hip, foot, color, 6f, true);
        DrawCircle(foot, 3.0f, far ? BootColor.Darkened(0.3f) : BootColor);
    }

    private void DrawArm(float phase, float swing, float bob, bool far)
    {
        Color color = far ? ShirtColor.Darkened(0.3f) : ShirtColor;
        var shoulder = new Vector2(0f, -30f + bob);
        float angle = swing * MathF.Sin(phase);
        var hand = shoulder + new Vector2(MathF.Sin(angle), MathF.Cos(angle))
            * ArmLengthPx;
        DrawLine(shoulder, hand, color, 5f, true);
        DrawCircle(hand, 2.5f, far ? SkinColor.Darkened(0.3f) : SkinColor);
    }

    /// <summary>The carrying arm holds the can steady at the hand while the
    /// free arm swings.</summary>
    private void DrawCanArm(float face, float bob)
    {
        var shoulder = new Vector2(0f, -30f + bob);
        var hand = new Vector2(face * 12f, -24f + bob);
        DrawLine(shoulder, hand, ShirtColor, 5f, true);
        DrawCircle(hand, 2.5f, SkinColor);
        DrawRect(Mirrored(face, 8f, -26f + bob, 8f, 14f), CanColor);
    }

    /// <summary>A rectangle mirrored about the figure's centre line, so the
    /// draw calls never take a negative extent.</summary>
    private static Rect2 Mirrored(float face, float x, float y, float width,
        float height)
        => face >= 0.0f
            ? new Rect2(x, y, width, height)
            : new Rect2(-(x + width), y, width, height);
}
