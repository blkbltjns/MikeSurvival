using System;
using Godot;

namespace MikeSurvival.Godot;

/// <summary>The survivor, drawn from code as a body rather than a symbol:
/// hips, a tapering trunk, shoulders, a neck and head, and two limbs apiece
/// with knees and elbows, each segment a tapered shape so the figure carries
/// weight. Supports walking, backpack weight, one-hand carry, and seated
/// resting/sleeping postures.</summary>
public partial class PlayerFigure : Node2D
{
    private static readonly Color SkinBase = new Color(0.83f, 0.66f, 0.51f);
    private static readonly Color ShirtBase = new Color(0.22f, 0.40f, 0.62f);
    private static readonly Color PantsBase = new Color(0.25f, 0.26f, 0.32f);
    private static readonly Color BootBase = new Color(0.19f, 0.15f, 0.12f);
    private static readonly Color HairBase = new Color(0.20f, 0.15f, 0.11f);
    private static readonly Color CanBase = new Color(0.60f, 0.63f, 0.66f);
    private static readonly Color PackBase = new Color(0.30f, 0.38f, 0.24f);

    // The body's build, in pixels, feet at this node's origin.
    private const float HipY = -32.5f;
    private const float ShoulderY = -54f;
    private const float NeckY = -57.5f;
    private const float HeadY = -62f;
    private const float HeadRadius = 4.9f;
    private const float ThighPx = 15.5f;
    private const float ShinPx = 15.5f;
    private const float UpperArmPx = 11f;
    private const float ForearmPx = 11f;
    private const float HipHalfWidth = 4.6f;
    private const float ShoulderHalfWidth = 6.6f;

    private float Stride = 1.0f;

    /// <summary>Direction of travel: +1 right, -1 left.</summary>
    public double Facing { get; set; } = 1.0;

    /// <summary>Whether the 20 kg one-hand can is in the hand.</summary>
    public bool Carrying { get; set; }

    /// <summary>Backpack load in kg; draws a pack on the back when > 0.</summary>
    public double PackKg { get; set; }

    /// <summary>Whether the survivor is currently sleeping or sitting to rest.</summary>
    public bool IsSleeping { get; set; }
    public bool IsResting { get; set; }

    /// <summary>The walk cycle's phase, in radians, advanced by distance
    /// travelled.</summary>
    public float WalkPhase { get; set; }

    /// <summary>How much of the cycle shows: 1 while walking, easing to 0
    /// while standing.</summary>
    public float WalkSwingAmount { get; set; }

    /// <summary>The grade underfoot, percent, signed for the direction of
    /// travel: the body leans into a climb.</summary>
    public double GradePct { get; set; }

    /// <summary>The legs' strength as a fraction of fresh: the body slouches
    /// as it falls.</summary>
    public double LegsStrengthFrac { get; set; } = 1.0;

    /// <summary>Whether the body is out of fuel: the deepest slouch, and the
    /// slowest arms.</summary>
    public bool OutOfFuel { get; set; }

    /// <summary>The hour's light, so the figure is lit like the ground it
    /// stands on.</summary>
    public Palette.Key Look { get; set; } = Palette.At(12.0);

    /// <summary>The pace the body was credited, in km/h.</summary>
    public double PaceKmh { get; set; } = 5.0;

    /// <summary>Which side the sun stands on: +1 to the right, -1 to the
    /// left.</summary>
    public float SunSide { get; set; } = 1f;

    public override void _Draw()
    {
        float Face = Facing >= 0.0 ? 1.0f : -1.0f;
        Color Skin = Palette.Lit(SkinBase, Look);
        Color Shirt = Palette.Lit(ShirtBase, Look);
        Color Pants = Palette.Lit(PantsBase, Look);
        Color Boot = Palette.Lit(BootBase, Look);
        Color Hair = Palette.Lit(HairBase, Look);
        Color Can = Palette.Lit(CanBase, Look);
        Color Pack = Palette.Lit(PackBase, Look);
        Color Far = new Color(0.62f, 0.66f, 0.76f, 1f);

        if ((IsSleeping || IsResting) && WalkSwingAmount < 0.1f)
        {
            DrawSeated(Face, Skin, Shirt, Pants, Boot, Hair, Pack, Far);
            return;
        }

        float Swing = WalkSwingAmount;
        Stride = Mathf.Clamp(0.76f + 0.048f * (float)PaceKmh, 0.70f, 1.24f);
        float Breath = MathF.Sin(WalkPhase * 0.5f) * 0.6f * (1.0f - Swing);
        float PackLean = PackKg > 0.5 ? Mathf.Clamp((float)PackKg * 0.004f, 0f, 0.10f) : 0f;
        float Lean = Mathf.Clamp((float)GradePct * 0.045f, -0.14f, 0.30f)
            + Slouch() * 0.16f + PackLean;
        float Bob = -3.8f * Swing * MathF.Abs(MathF.Cos(WalkPhase));
        float SlouchPx = Slouch() * 3.7f;

        var Hip = new Vector2(0f, HipY + Bob);
        var Shoulder = new Vector2(Face * Lean * 9.0f - Face * SlouchPx * 0.35f,
            ShoulderY + Bob + MathF.Abs(Lean) * 1.6f);
        var Neck = new Vector2(Shoulder.X + Face * Lean * 3.0f,
            NeckY + Bob + MathF.Abs(Lean) * 1.8f);
        var Head = new Vector2(Neck.X + Face * (Lean * 2.0f + SlouchPx * 0.22f),
            HeadY + Bob + MathF.Abs(Lean) * 2.0f + SlouchPx * 0.5f + Breath * 0.3f);

        if (PackKg > 0.5)
            DrawBackpack(Hip, Shoulder, Face, Pack);

        // Far side first, so the near side reads over it.
        DrawLeg(Hip, WalkPhase + MathF.PI, Face, Pants.Lerp(Far, 0.45f),
            Boot.Lerp(Far, 0.45f));
        DrawArm(Shoulder, WalkPhase + MathF.PI,
            Shirt.Lerp(Far, 0.45f), Skin.Lerp(Far, 0.45f));

        DrawTrunk(Hip, Shoulder, Shirt, Pants, Face, Pack);
        DrawHead(Neck, Head, Skin, Hair, Face);

        DrawLeg(Hip, WalkPhase, Face, Pants, Boot);
        if (Carrying) DrawCanArm(Shoulder, Face, Shirt, Skin, Can);
        else DrawArm(Shoulder, WalkPhase, Shirt, Skin);

        DrawRim(Hip, Shoulder, Head, Shirt, Skin);
    }

    private void DrawSeated(float face, Color skin, Color shirt, Color pants,
        Color boot, Color hair, Color pack, Color far)
    {
        var Hip = new Vector2(-face * 3f, -6f);
        float droop = IsSleeping ? 5.5f : 2.0f;
        var Shoulder = new Vector2(Hip.X + face * (IsSleeping ? 3.5f : 1.5f), -26f + droop);
        var Neck = Shoulder + new Vector2(face * 2.0f, -3.0f);
        var Head = Neck + new Vector2(face * (IsSleeping ? 3.2f : 1.2f), IsSleeping ? -2.0f : -4.2f);

        if (PackKg > 0.5)
            DrawBackpack(Hip, Shoulder, face, pack);

        var Knee = Hip + new Vector2(face * 12f, -5f);
        var Foot = new Vector2(Knee.X + face * 4f, -1f);
        DrawTaper(Hip, Knee, 4.0f, 3.0f, pants.Lerp(far, 0.35f));
        DrawTaper(Knee, Foot, 3.0f, 2.3f, pants.Lerp(far, 0.35f));

        DrawTrunk(Hip, Shoulder, shirt, pants, face, pack);
        DrawHead(Neck, Head, skin, hair, face);

        var NearKnee = Hip + new Vector2(face * 13f, -6.5f);
        var NearFoot = new Vector2(NearKnee.X + face * 3.5f, -1f);
        DrawTaper(Hip, NearKnee, 4.0f, 3.0f, pants);
        DrawTaper(NearKnee, NearFoot, 3.0f, 2.3f, pants);
        DrawRect(new Rect2(NearFoot.X - 2f, NearFoot.Y - 1f, 6f, 2.8f), boot);

        var Elbow = Shoulder + new Vector2(face * 5f, 9f);
        var Hand = NearKnee + new Vector2(0f, -1.5f);
        DrawTaper(Shoulder, Elbow, 3.1f, 2.3f, shirt);
        DrawTaper(Elbow, Hand, 2.3f, 1.9f, shirt.Lerp(skin, 0.25f));
        DrawCircle(Hand, 2.0f, skin);
    }

    private void DrawBackpack(Vector2 hip, Vector2 shoulder, float face, Color pack)
    {
        float sizeScale = PackKg >= 20.0 ? 1.25f : PackKg >= 12.0 ? 1.05f : 0.78f;
        float w = 8.5f * sizeScale;
        float h = 17.5f * sizeScale;
        Vector2 mid = hip.Lerp(shoulder, 0.58f);
        float bx = face > 0f ? mid.X - HipHalfWidth - w + 1.5f : mid.X + HipHalfWidth - 1.5f;
        float by = mid.Y - h * 0.52f;
        DrawRect(new Rect2(bx, by, w, h), pack);
        DrawRect(new Rect2(bx, by, w, 3.2f), pack.Lerp(Colors.White, 0.18f));
        DrawRect(new Rect2(bx, by, w, h), pack.Lerp(Colors.Black, 0.35f), filled: false, width: 1.0f);
    }

    private float Slouch()
        => Mathf.Clamp((float)(1.0 - LegsStrengthFrac) * 1.5f
            + (OutOfFuel ? 0.45f : 0f), 0f, 1f);

    private void DrawTrunk(Vector2 hip, Vector2 shoulder, Color shirt,
        Color pants, float face, Color pack)
    {
        DrawTaper(hip, shoulder, HipHalfWidth, ShoulderHalfWidth, shirt);
        var Belt = new Vector2(hip.X, hip.Y - 2.0f);
        DrawTaper(hip + new Vector2(0f, 1.5f), Belt, HipHalfWidth * 1.02f,
            HipHalfWidth * 1.02f, pants);
        DrawLine(new Vector2(shoulder.X - ShoulderHalfWidth * 0.7f,
                shoulder.Y + 5.5f),
            new Vector2(shoulder.X + ShoulderHalfWidth * 0.7f,
                shoulder.Y + 4.0f), shirt.Lerp(Colors.Black, 0.16f), 1.0f, true);
        if (PackKg > 0.5)
        {
            DrawLine(shoulder + new Vector2(face * 1.5f, 1f),
                hip + new Vector2(-face * 1.5f, -3f),
                pack.Lerp(Colors.Black, 0.25f), 2.0f, true);
        }
    }

    private void DrawHead(Vector2 neck, Vector2 head, Color skin, Color hair,
        float face)
    {
        DrawTaper(neck, head + new Vector2(0f, 1.6f), 2.7f, 3.4f, skin);
        DrawCircle(head, HeadRadius, skin);
        DrawColoredPolygon(new[]
        {
            head + new Vector2(-HeadRadius, -0.6f),
            head + new Vector2(-HeadRadius * 0.55f, -HeadRadius * 1.15f),
            head + new Vector2(HeadRadius * 0.30f, -HeadRadius * 1.10f),
            head + new Vector2(HeadRadius * 0.75f, -HeadRadius * 0.35f),
            head + new Vector2(HeadRadius * 0.10f, -HeadRadius * 0.45f),
            head + new Vector2(-HeadRadius * 0.60f, -HeadRadius * 0.20f),
        }, hair);
        DrawCircle(head + new Vector2(face * HeadRadius * 0.72f,
            HeadRadius * 0.10f), 1.5f, skin.Lerp(Colors.White, 0.35f));
    }

    /// <summary>The lit edge: a thin bright line down the sun's side of the
    /// body, working for both morning and afternoon sun angles.</summary>
    private void DrawRim(Vector2 hip, Vector2 shoulder, Vector2 head, Color shirt,
        Color skin)
    {
        float side = SunSide >= 0f ? 1f : -1f;
        Color Rim = shirt.Lerp(Colors.White, 0.42f);
        DrawLine(new Vector2(shoulder.X + side * ShoulderHalfWidth * 0.88f,
                shoulder.Y + 1f),
            new Vector2(hip.X + side * HipHalfWidth * 0.88f, hip.Y - 3f),
            Rim, 1.2f, true);
        float startAngle = side > 0f ? -MathF.PI * 0.45f : MathF.PI * 0.55f;
        float endAngle = side > 0f ? MathF.PI * 0.45f : MathF.PI * 1.45f;
        DrawArc(head, HeadRadius - 0.4f, startAngle, endAngle, 8,
            skin.Lerp(Colors.White, 0.35f), 1.2f, true);
    }

    private void DrawLeg(Vector2 hip, float phase, float face,
        Color pants, Color boot)
    {
        float Swing = WalkSwingAmount;
        float Thigh = 0.50f * MathF.Sin(phase) * Swing * Stride;
        float Fold = MathF.Max(0f, MathF.Sin(phase + 2.1f)) * 0.92f * Swing;
        float Shin = Thigh - Fold;
        float Ankle = -0.22f * MathF.Sin(phase) * Swing;

        var Knee = hip + new Vector2(MathF.Sin(Thigh), MathF.Cos(Thigh))
            * ThighPx;
        var Foot = Knee + new Vector2(MathF.Sin(Shin), MathF.Cos(Shin))
            * ShinPx;
        DrawTaper(hip, Knee, 4.0f, 3.0f, pants);
        DrawTaper(Knee, Foot, 3.0f, 2.3f, pants);
        DrawCircle(Knee, 3.0f, pants.Lerp(Colors.White, 0.06f));

        float Toe = Ankle + ToeLead(phase, face);
        var HeelTop = Foot + new Vector2(-face * 2.6f, 0.2f);
        var ToeTop = Foot + new Vector2(face * (3.8f + Toe * 3.0f), 1.4f);
        DrawColoredPolygon(new[]
        {
            HeelTop, ToeTop, ToeTop + new Vector2(0f, 2.8f),
            HeelTop + new Vector2(0f, 2.8f),
        }, boot);
    }

    private static float ToeLead(float phase, float face)
        => MathF.Sin(phase) * 0.35f * face;

    private void DrawArm(Vector2 shoulder, float phase,
        Color sleeve, Color skin)
    {
        float Swing = 0.36f * MathF.Sin(phase) * WalkSwingAmount
            * (0.72f + 0.28f * Stride);
        float Elbow = 0.30f + 0.45f * MathF.Max(0f, -MathF.Sin(phase))
            * WalkSwingAmount;
        var ElbowPoint = shoulder + new Vector2(
            MathF.Sin(-Swing), MathF.Cos(-Swing)) * UpperArmPx;
        var Hand = ElbowPoint + new Vector2(MathF.Sin(-Swing + Elbow),
            MathF.Cos(-Swing + Elbow)) * ForearmPx;
        DrawTaper(shoulder, ElbowPoint, 3.1f, 2.3f, sleeve);
        DrawTaper(ElbowPoint, Hand, 2.3f, 1.9f, sleeve.Lerp(skin, 0.25f));
        DrawCircle(Hand, 2.0f, skin);
    }

    private void DrawCanArm(Vector2 shoulder, float face, Color sleeve,
        Color skin, Color can)
    {
        float Reach = Mathf.Clamp((float)GradePct * 0.01f, -0.06f, 0.10f);
        var ElbowPoint = shoulder + new Vector2(face * 1.2f, UpperArmPx);
        var Hand = ElbowPoint + new Vector2(face * Reach * 6f, ForearmPx);
        DrawTaper(shoulder, ElbowPoint, 3.2f, 2.4f, sleeve);
        DrawTaper(ElbowPoint, Hand, 2.4f, 2.0f, sleeve.Lerp(skin, 0.3f));
        DrawCircle(Hand, 2.1f, skin);

        float X = Hand.X + face * 0.6f;
        float Y = Hand.Y + 1.0f;
        DrawRect(new Rect2(face > 0f ? X - 4.5f : X - 3.5f, Y, 8f, 13f), can);
        DrawRect(new Rect2(face > 0f ? X - 5.2f : X - 4.2f, Y - 1.2f, 9.4f,
            1.6f), can.Lerp(Colors.White, 0.25f));
        DrawLine(new Vector2(X - 3.0f, Y - 1.2f), new Vector2(X + 3.0f, Y - 1.2f),
            can.Lerp(Colors.Black, 0.35f), 1.0f, true);
        DrawLine(new Vector2(X, Y), new Vector2(X, Y + 13f),
            can.Lerp(Colors.White, 0.40f), 1.2f, true);
    }

    private void DrawTaper(Vector2 from, Vector2 to, float fromWidth,
        float toWidth, Color color)
    {
        var Along = (to - from);
        if (Along.LengthSquared() < 0.0001f) return;
        var Normal = new Vector2(-Along.Y, Along.X).Normalized();
        DrawColoredPolygon(new[]
        {
            from + Normal * fromWidth * 0.5f,
            to + Normal * toWidth * 0.5f,
            to - Normal * toWidth * 0.5f,
            from - Normal * fromWidth * 0.5f,
        }, color);
        DrawCircle(from, fromWidth * 0.5f, color);
    }
}
