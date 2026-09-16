using System;
using Godot;
using MikeSurvival.Model;
using MikeSurvival.WalkSim;

namespace MikeSurvival.Godot;

/// <summary>The HUD panel: the world readout's meters as labelled bars and
/// values, the dev time scale, and the controls footer. Built from code,
/// updated once per rendered frame from a fresh read of the world and the
/// body — the panel never holds a projection of its own.
///
/// The bars ease toward the sim's values instead of snapping to them: one
/// billed world-clock minute can move a tank by most of its range at once,
/// and at a high dev time scale those minutes arrive in bunches — the
/// displayed bar glides through the change so the meter never teleports. The
/// sim itself is untouched; only the display eases. The grade row shows the
/// ground underfoot live next to the grade the body was billed, and the world
/// rows show where the survivor is, how high the ground has taken them, what
/// the surface is, what is left of the route, and any refusal in force.</summary>
public partial class WalkHud : CanvasLayer
{
    private const float PanelWidth = 380.0f;
    private const float PanelPad = 16.0f;
    private const float BarWidth = 348.0f;
    private const float BarHeight = 10.0f;

    /// <summary>Display-only easing tau, in real seconds: after one second the
    /// shown bar has covered 63% of the gap to the sim's value. The ease runs
    /// every frame, so a one-point tick and a 75-point billed minute both
    /// arrive as continuous motion.</summary>
    private const double DisplayTauSec = 1.0;

    private static readonly Color TrackColor = new Color(0.13f, 0.13f, 0.13f);
    private static readonly Color LegsColor = new Color(0.35f, 0.72f, 0.35f);
    private static readonly Color ArmsColor = new Color(0.85f, 0.55f, 0.2f);
    private static readonly Color BackColor = new Color(0.6f, 0.4f, 0.8f);
    private static readonly Color GlycogenColor = new Color(0.85f, 0.75f, 0.25f);
    private static readonly Color OutOfFuelColor = new Color(0.9f, 0.2f, 0.2f);
    private static readonly Color WorldColor = new Color(0.75f, 0.85f, 0.95f);

    private Label _clockLabel = new Label();
    private Label _gradeLabel = new Label();
    private Label _scaleLabel = new Label();
    private Label _glycogenLabel = new Label();
    private ColorRect _glycogenFill = new ColorRect();
    private Label _legsLabel = new Label();
    private ColorRect _legsFill = new ColorRect();
    private Label _armsLabel = new Label();
    private ColorRect _armsFill = new ColorRect();
    private Label _backLabel = new Label();
    private ColorRect _backFill = new ColorRect();
    private Label _strengthLabel = new Label();
    private Label _eimdLabel = new Label();
    private Label _cappedLabel = new Label();
    private Label _carryLabel = new Label();
    private Label _positionLabel = new Label();
    private Label _surfaceLabel = new Label();
    private Label _refusalLabel = new Label();
    private Label _outOfFuelLabel = new Label();

    /// <summary>The bars as last painted, eased toward the sim's values.</summary>
    private bool _displayStarted;
    private double _shownGlycogenPct;
    private double _shownLegsPct;
    private double _shownArmsPct;
    private double _shownBackPct;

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
        _backLabel = AddText(panel, "", 13, 230, 13);
        _backFill = AddBar(panel, 254, BackColor);

        _strengthLabel = AddText(panel, "", 13, 278, 13);
        _eimdLabel = AddText(panel, "", 13, 296, 13);
        _cappedLabel = AddText(panel, "", 13, 314, 13);
        _carryLabel = AddText(panel, "", 13, 332, 13);

        // The world's own rows: where, how high, on what, and what is left.
        _positionLabel = AddText(panel, "", 13, 358, 13, WorldColor);
        _surfaceLabel = AddText(panel, "", 13, 376, 13, WorldColor);
        _refusalLabel = AddText(panel, "", 13, 396, 13, OutOfFuelColor);
        _refusalLabel.Visible = false;

        _outOfFuelLabel = AddText(panel, "OUT OF FUEL — a slow walk", 13, 418, 14,
            OutOfFuelColor);
        _outOfFuelLabel.Visible = false;

        AddText(panel,
            "A/D or ←/→ walk at the pace · 1-5 pace presets:",
            11, y - 94, 12);
        AddText(panel,
            "1 stand 0.0 · 2 slow 1.0 · 3 walk 1.4 · 4 brisk 1.8 · " +
            "5 fast-march 2.4 m/s",
            11, y - 78, 12);
        AddText(panel, "C toggle the 20 kg one-hand can", 11, y - 62, 12);
        AddText(panel, "Z sleep 8 h · R rest until the legs are at 60%",
            11, y - 48, 12);
        AddText(panel, "L write the current state to the session log",
            11, y - 34, 12);
        AddText(panel,
            "+/- or scroll time speed (dev, 1×-120×, 1 = real time)",
            11, y - 20, 12);
    }

    /// <summary>Repaints every meter from a fresh readout, the bars eased
    /// toward the sim's values over this frame's real seconds.</summary>
    public void Update(WorldReadout readout, double timeScale, string presetName,
        double deltaSec)
    {
        if (!_displayStarted)
        {
            _displayStarted = true;
            _shownGlycogenPct = readout.GlycogenPct;
            _shownLegsPct = readout.LegsPct;
            _shownArmsPct = readout.ArmsPct;
            _shownBackPct = readout.BackPct;
        }
        _clockLabel.Text = $"{readout.ClockTime} · {readout.Doing} · " +
            $"{readout.CreditedPaceKmh:0.0} km/h (you asked for " +
            $"{readout.AskedPaceMps * 3.6:0.0} km/h)";
        _gradeLabel.Text = $"grade live {readout.LiveGradePct:+0.#;-0.#;0}% · " +
            $"actual grade {readout.BilledGradePct:+0.#;-0.#;0}% · pace preset " +
            $"{presetName} ({readout.AskedPaceMps:0.0} m/s)";
        _scaleLabel.Text = $"time speed ×{timeScale:0.##} (dev, 1 = real time)";

        double EaseOf(double shownPct, double simPct)
            => Ease(_displayStarted, shownPct, simPct, deltaSec);
        _shownGlycogenPct = EaseOf(_shownGlycogenPct, readout.GlycogenPct);
        _shownLegsPct = EaseOf(_shownLegsPct, readout.LegsPct);
        _shownArmsPct = EaseOf(_shownArmsPct, readout.ArmsPct);
        _shownBackPct = EaseOf(_shownBackPct, readout.BackPct);

        _glycogenLabel.Text = $"glycogen {readout.GlycogenPct:0.0}% " +
            $"(can refill to {readout.CeilingPct:0.0}% at most)";
        SetBar(_glycogenFill, _shownGlycogenPct);
        _legsLabel.Text = TankText("Legs", _shownLegsPct, readout.LegsWatts,
            readout.LegsLimitWatts);
        SetBar(_legsFill, _shownLegsPct);
        _armsLabel.Text = TankText("Arms", _shownArmsPct, readout.ArmsWatts,
            readout.ArmsLimitWatts);
        SetBar(_armsFill, _shownArmsPct);
        _backLabel.Text = TankText("Back", _shownBackPct, readout.BackWatts,
            readout.BackLimitWatts);
        SetBar(_backFill, _shownBackPct);
        _strengthLabel.Text = $"strength (legs) {readout.LegsStrengthPct:0.0}%";
        _eimdLabel.Text = $"muscle damage (legs) {readout.EimdPct:0.0}%";
        _cappedLabel.Text = readout.CappedCount > 0
            ? $"groups held back: {readout.CappedCount}"
            : "groups held back: none";
        _carryLabel.Text = readout.Carrying
            ? "carrying: the 20 kg one-hand can"
            : "carrying: nothing";

        _positionLabel.Text = $"at {readout.PositionMeters:0} m · " +
            $"{readout.ElevationMeters:0.#} m up · " +
            $"{readout.DistanceToRouteEndMeters:0} m to the end";
        _surfaceLabel.Text = $"terrain {readout.SurfaceName} · walked " +
            $"{readout.OdometerMeters:0} m";
        _refusalLabel.Text = readout.RefusalReason;
        _refusalLabel.Visible = readout.RefusalReason.Length > 0;

        _outOfFuelLabel.Visible = readout.OutOfFuel;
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
    /// own sustainable limit, with the timeline's "!" when the line is
    /// exceeded.</summary>
    private static string TankText(string name, double pct, double watts,
        double lineWatts)
        => $"{name} {pct:0.0}% · {watts:0.#} W of a {lineWatts:0.#} W limit" +
           (watts > lineWatts ? " — over" : "");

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
