using System;
using Godot;
using MikeSurvival.Model;
using MikeSurvival.WalkSim;

namespace MikeSurvival.Godot;

/// <summary>The HUD panel: the snapshot's meters as labelled bars and values,
/// the dev time scale, and the controls footer. Built from code, updated
/// once per rendered frame. The bars ease toward the sim's values instead of
/// snapping to them: one billed world-clock minute can move a tank by most
/// of its range at once, and at a high dev time scale those minutes arrive
/// in bunches — the displayed bar glides through the change so the meter
/// never teleports. The sim itself is untouched; only the display eases.
/// The grade readout shows the ground under the survivor live, next to the
/// grade the model was billed for the last minute.</summary>
public partial class WalkHud : CanvasLayer
{
    private const float PanelWidth = 360.0f;
    private const float PanelPad = 16.0f;
    private const float BarWidth = 328.0f;
    private const float BarHeight = 10.0f;

    /// <summary>Display-only easing tau, in real seconds: after one second the
    /// shown bar has covered 63% of the gap to the sim's value. The ease runs
    /// every frame, so a one-point tick and a 75-point billed minute both
    /// arrive as continuous motion.</summary>
    private const double DisplayTauSec = 1.0;

    private static readonly Color TrackColor = new Color(0.13f, 0.13f, 0.13f);
    private static readonly Color LegsColor = new Color(0.35f, 0.72f, 0.35f);
    private static readonly Color ArmsColor = new Color(0.85f, 0.55f, 0.2f);
    private static readonly Color TrunkColor = new Color(0.6f, 0.4f, 0.8f);
    private static readonly Color GlycogenColor = new Color(0.85f, 0.75f, 0.25f);
    private static readonly Color BonkColor = new Color(0.9f, 0.2f, 0.2f);

    private Label _clockLabel = new Label();
    private Label _gradeLabel = new Label();
    private Label _scaleLabel = new Label();
    private Label _glycogenLabel = new Label();
    private ColorRect _glycogenFill = new ColorRect();
    private Label _legsLabel = new Label();
    private ColorRect _legsFill = new ColorRect();
    private Label _armsLabel = new Label();
    private ColorRect _armsFill = new ColorRect();
    private Label _trunkLabel = new Label();
    private ColorRect _trunkFill = new ColorRect();
    private Label _strengthLabel = new Label();
    private Label _eimdLabel = new Label();
    private Label _cappedLabel = new Label();
    private Label _carryLabel = new Label();
    private Label _bonkLabel = new Label();

    /// <summary>The bars as last painted, eased toward the sim's values.</summary>
    private bool _displayStarted;
    private double _shownGlycogenPct;
    private double _shownLegsPct;
    private double _shownArmsPct;
    private double _shownTrunkPct;

    /// <summary>Lays the panel out once, at the right edge of the view.</summary>
    public void Initialize(Vector2 viewSize)
    {
        float panelX = viewSize.X - PanelWidth;
        float y = viewSize.Y;
        var panel = new Panel
        {
            Position = new Vector2(panelX, 0f),
            Size = new Vector2(PanelWidth, y),
        };
        AddChild(panel);

        AddText(panel, "MikeSurvival — dev walk", 20, 10, 15);
        _clockLabel = AddText(panel, "", 13, 34, 13);
        _gradeLabel = AddText(panel, "", 13, 52, 13);
        _scaleLabel = AddText(panel, "", 13, 70, 13);

        _glycogenLabel = AddText(panel, "", 13, 98, 13);
        _glycogenFill = AddBar(panel, 122, GlycogenColor);

        _legsLabel = AddText(panel, "", 13, 142, 13);
        _legsFill = AddBar(panel, 166, LegsColor);
        _armsLabel = AddText(panel, "", 13, 186, 13);
        _armsFill = AddBar(panel, 210, ArmsColor);
        _trunkLabel = AddText(panel, "", 13, 230, 13);
        _trunkFill = AddBar(panel, 254, TrunkColor);

        _strengthLabel = AddText(panel, "", 13, 278, 13);
        _eimdLabel = AddText(panel, "", 13, 296, 13);
        _cappedLabel = AddText(panel, "", 13, 314, 13);
        _carryLabel = AddText(panel, "", 13, 332, 13);
        _bonkLabel = AddText(panel, "BONK FLOOR — the pace shuffles", 13, 352, 14,
            BonkColor);
        _bonkLabel.Visible = false;

        AddText(panel,
            "A/D or ←/→ walk at the pace · 1-5 pace presets:",
            11, y - 78, 12);
        AddText(panel,
            "1 stand 0.0 · 2 shuffle 1.0 · 3 walk 1.4 · 4 brisk 1.8 · " +
            "5 fast-march 2.4 m/s",
            11, y - 62, 12);
        AddText(panel,
            "C toggle the 20 kg one-hand can",
            11, y - 56, 12);
        AddText(panel,
            "L write the current state to the session log",
            11, y - 42, 12);
        AddText(panel,
            "+/- or scroll DEV time scale (1×-120×, 1 = real time)",
            11, y - 28, 12);
        AddText(panel, "Esc quit", 11, y - 14, 12);
    }

    /// <summary>Repaints every meter from the latest snapshot, the bars eased
    /// toward the sim's values over this frame's real seconds. The live grade
    /// is the ground under the survivor now; the billed grade is what the
    /// model took for the last billed minute.</summary>
    public void Update(SimSnapshot snap, double timeScale, string presetName,
        bool carrying, double liveGradePct, double faceDir, double deltaSec)
    {
        if (!_displayStarted)
        {
            _displayStarted = true;
            _shownGlycogenPct = snap.GlycogenPct;
            _shownLegsPct = snap.LegsPct;
            _shownArmsPct = snap.ArmsPct;
            _shownTrunkPct = snap.TrunkPct;
        }
        _clockLabel.Text = $"{snap.ClockTime} · {snap.Doing} · " +
            $"{snap.SpeedKph:0.0} km/h (target {snap.TargetSpeedMps * 3.6:0.0})";
        string liveGrade = faceDir == 0.0
            ? "underfoot —"
            : $"{liveGradePct * faceDir:+0.#;-0.#;0}%";
        _gradeLabel.Text = $"grade {liveGrade} · billed " +
            $"{snap.GradePct:+0.#;-0.#;0}% · pace preset {presetName} " +
            $"({snap.TargetSpeedMps:0.0} m/s)";
        _scaleLabel.Text = $"DEV time scale ×{timeScale:0.##} (1 = real time)";

        double EaseOf(double shownPct, double simPct)
            => Ease(_displayStarted, shownPct, simPct, deltaSec);
        _shownGlycogenPct = EaseOf(_shownGlycogenPct, snap.GlycogenPct);
        _shownLegsPct = EaseOf(_shownLegsPct, snap.LegsPct);
        _shownArmsPct = EaseOf(_shownArmsPct, snap.ArmsPct);
        _shownTrunkPct = EaseOf(_shownTrunkPct, snap.TrunkPct);

        _glycogenLabel.Text = $"glycogen {snap.GlycogenPct:0.0}% " +
            $"(tank ceiling {snap.CeilingPct:0.0}%)";
        SetBar(_glycogenFill, _shownGlycogenPct);
        _legsLabel.Text = TankText("Legs", _shownLegsPct, snap.LegsWatts,
            snap.LegsLineWatts);
        SetBar(_legsFill, _shownLegsPct);
        _armsLabel.Text = TankText("Arms", _shownArmsPct, snap.ArmsWatts,
            snap.ArmsLineWatts);
        SetBar(_armsFill, _shownArmsPct);
        _trunkLabel.Text = TankText("Trunk", _shownTrunkPct, snap.TrunkWatts,
            snap.TrunkLineWatts);
        SetBar(_trunkFill, _shownTrunkPct);
        _strengthLabel.Text = $"strength (legs) {snap.StrengthPct:0.0}%";
        _eimdLabel.Text = $"EIMD (legs) {snap.EimdPct:0.0}%";
        _cappedLabel.Text = snap.CappedCount > 0
            ? $"capped/latched groups: {snap.CappedCount}"
            : "capped/latched groups: none";
        _carryLabel.Text = carrying
            ? "carrying: the 20 kg one-hand can"
            : "carrying: nothing";
        _bonkLabel.Visible = snap.GlycogenPct <= Energy.BonkFloorPct.Value;
    }

    /// <summary>Display-only easing: an exponential approach with
    /// <see cref="DisplayTauSec"/>, snapping once the gap is under a tenth of
    /// a point. The first paint starts at the sim's values, not at zeros. The
    /// sim's value is never written over; the meter only reads.</summary>
    private double Ease(bool started, double shownPct, double simPct,
        double deltaSec)
    {
        if (!started || deltaSec <= 0.0) return simPct;
        double movedPct = shownPct + (simPct - shownPct)
            * (1.0 - Math.Exp(-deltaSec / DisplayTauSec));
        return Math.Abs(simPct - movedPct) < 0.1 ? simPct : movedPct;
    }

    /// <summary>A tank row: percent full and the group's watts against its
    /// own sustainable line, with the timeline's "!" when the line is
    /// exceeded.</summary>
    private static string TankText(string name, double pct, double watts,
        double lineWatts)
        => $"{name} {pct:0.0}% · {watts:0.#}/{lineWatts:0.#} W" +
           (watts > lineWatts ? " !" : "");

    private static void SetBar(ColorRect fill, double pct)
    {
        float width = BarWidth * (float)Mathf.Clamp(pct, 0.0, 100.0) / 100.0f;
        fill.Size = new Vector2(width, BarHeight);
    }

    private static Label AddText(Panel panel, string text, float x, float y,
        int fontSize, Color? color = null)
    {
        var label = new Label
        {
            Text = text,
            Position = new Vector2(x, y),
        };
        label.AddThemeFontSizeOverride("font_size", fontSize);
        if (color is { } fontColor)
            label.AddThemeColorOverride("font_color", fontColor);
        panel.AddChild(label);
        return label;
    }

    private static ColorRect AddBar(Panel panel, float y, Color color)
    {
        var track = new ColorRect
        {
            Position = new Vector2(PanelPad, y),
            Size = new Vector2(BarWidth, BarHeight),
            Color = TrackColor,
        };
        var fill = new ColorRect
        {
            Position = Vector2.Zero,
            Size = new Vector2(0f, BarHeight),
            Color = color,
        };
        track.AddChild(fill);
        panel.AddChild(track);
        return fill;
    }
}
