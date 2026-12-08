using System;
using System.Collections.Generic;
using Godot;
using MikeSurvival.Model;
using MikeSurvival.WalkSim;

namespace MikeSurvival.Godot;

/// <summary>The live readout along the right edge plus the route elevation
/// minimap (top-left), event feed (bottom-left), and subtle tunnel-vision edge
/// darkening. Repainted every frame from a fresh WorldReadout.</summary>
public partial class WalkHud : CanvasLayer
{
    private const float PanelWidth = 396.0f;
    private const float Pad = 16.0f;
    private const float BarHeight = 5.0f;
    private const double DisplayTauSec = 0.65;

    private static readonly Color PanelColor = new Color(0.04f, 0.05f, 0.07f, 0.76f);
    private static readonly Color EdgeColor = new Color(0.72f, 0.76f, 0.80f, 0.30f);
    private static readonly Color TrackColor = new Color(1.0f, 1.0f, 1.0f, 0.11f);
    private static readonly Color CeilingTickColor = new Color(0.96f, 0.96f, 0.96f, 0.85f);
    private static readonly Color TextBright = new Color(0.95f, 0.96f, 0.97f);
    private static readonly Color TextMuted = new Color(0.76f, 0.80f, 0.84f);
    private static readonly Color TextDim = new Color(0.60f, 0.64f, 0.70f);
    private static readonly Color GlycogenColor = new Color(0.92f, 0.78f, 0.28f);
    private static readonly Color WaterColor = new Color(0.32f, 0.70f, 0.94f);
    private static readonly Color LegsColor = new Color(0.38f, 0.78f, 0.44f);
    private static readonly Color ArmsColor = new Color(0.90f, 0.58f, 0.24f);
    private static readonly Color BackColor = new Color(0.66f, 0.48f, 0.86f);
    private static readonly Color ColdColor = new Color(0.45f, 0.78f, 0.98f);
    private static readonly Color WarnColor = new Color(0.96f, 0.72f, 0.24f);
    private static readonly Color AlarmColor = new Color(0.96f, 0.36f, 0.32f);

    private Label _clockLabel = null!;
    private Label _doingLabel = null!;
    private Label _askedLabel = null!;
    private Label _placeLabel = null!;
    private Label _gradeLabel = null!;
    private Label _llmLabel = null!;

    private Label _feltLabel = null!;

    private Label _cardioLabel = null!;
    private Label _thermalLabel = null!;
    private Label _gearLabel = null!;
    private Label _waterLabel = null!;
    private Label _waterValueLabel = null!;
    private ColorRect _waterFill = null!;

    private Label _glycogenLabel = null!;
    private Label _glycogenValueLabel = null!;
    private ColorRect _glycogenFill = null!;
    private ColorRect _ceilingTick = null!;
    private Label _foodLabel = null!;

    private Label _legsLabel = null!;
    private Label _legsValueLabel = null!;
    private ColorRect _legsFill = null!;
    private Label _armsLabel = null!;
    private Label _armsValueLabel = null!;
    private ColorRect _armsFill = null!;
    private Label _backLabel = null!;
    private Label _backValueLabel = null!;
    private ColorRect _backFill = null!;

    private Label _strainLabel = null!;
    private Label _loadLabel = null!;
    private Label _alarmLabel = null!;
    private Label _noticeLabel = null!;

    private Panel _eventPanel = null!;
    private Label _eventLabel = null!;
    private ColorRect _tunnelTop = null!;
    private ColorRect _tunnelBottom = null!;
    private ColorRect _tunnelLeft = null!;
    private ColorRect _tunnelRight = null!;
    private HoverTooltip _tooltip = null!;
    private StatsInspector _inspector = null!;
    private Button _statsButton = null!;
    private readonly Dictionary<string, Func<WorldReadout, string>> _hudTooltipValues = new();

    private CanvasLayer _noteLayer = null!;
    private ColorRect _noteOverlay = null!;
    private Label _noteContextLabel = null!;
    private TextEdit _noteInput = null!;
    private Action<string> _onNoteSave;
    private Action _onNoteCancel;

    public bool InspectorOpen => _inspector.Visible;
    public bool NoteDialogOpen => _noteOverlay != null && _noteOverlay.Visible;

    public void ToggleInspector()
    {
        _inspector.Visible = !_inspector.Visible;
        _statsButton.Text = _inspector.Visible ? "Hide Stats (Tab)" : "All Stats (Tab)";
        if (!_inspector.Visible) _tooltip.Visible = false;
    }

    public void SetInspectorOpen(bool open)
    {
        if (_inspector.Visible != open) ToggleInspector();
    }

    private bool _displayStarted;
    private double _shownGlycogenPct;
    private double _shownWaterPct;
    private double _shownLegsPct;
    private double _shownArmsPct;
    private double _shownBackPct;
    private float _y;

    public void Initialize(Vector2 viewSize, Route route = null)
    {
        BuildTunnelOverlay(viewSize);
        BuildEventFeed(viewSize);

        float panelX = viewSize.X - PanelWidth;
        var panel = new Panel
        {
            Position = new Vector2(panelX, 0f),
            Size = new Vector2(PanelWidth, viewSize.Y),
        };
        var style = new StyleBoxFlat
        {
            BgColor = PanelColor,
            BorderColor = EdgeColor,
            BorderWidthLeft = 1,
        };
        panel.AddThemeStyleboxOverride("panel", style);
        AddChild(panel);

        _y = 14f;
        _clockLabel = Text(panel, "", 23, TextBright, 1f);
        _doingLabel = Text(panel, "", 13, TextBright, 1f);
        _askedLabel = Text(panel, "", 11, TextDim, 2f);

        _statsButton = new Button
        {
            Text = "All Stats (Tab)",
            Position = new Vector2(PanelWidth - Pad - 110f, 16f),
            Size = new Vector2(110f, 22f),
            FocusMode = Control.FocusModeEnum.None,
        };
        _statsButton.AddThemeFontSizeOverride("font_size", 11);
        _statsButton.Pressed += ToggleInspector;
        panel.AddChild(_statsButton);

        Rule(panel);
        _placeLabel = Text(panel, "", 11, TextMuted, 1f);
        _gradeLabel = Text(panel, "", 11, TextMuted, 1f);
        _llmLabel = Text(panel, "", 10, TextDim, 2f);
        _llmLabel.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;

        Rule(panel);
        Section(panel, "HOW IT FEELS");
        _feltLabel = WrappedText(panel, "", 12, TextBright, 36f);

        Rule(panel);
        Section(panel, "CARDIO · HEAT · HYDRATION  (hover any row)");
        float yCardio = _y;
        _cardioLabel = Text(panel, "", 12, TextBright, 1f);
        AddHudHover(panel, yCardio, _y - yCardio, "hr",
            r => $"{r.HeartRateBpm:0} bpm · {r.BreathingRateBpm:0} /min");

        float yTherm = _y;
        _thermalLabel = Text(panel, "", 11, TextMuted, 1f);
        AddHudHover(panel, yTherm, _y - yTherm, "core",
            r => $"core {r.CoreTempC:0.0} °C · skin {r.SkinTempC:0.0} °C");

        float yGear = _y;
        _gearLabel = Text(panel, "", 11, TextDim, 3f);
        AddHudHover(panel, yGear, _y - yGear, "clo_eff",
            r => $"{r.ClothingEffectiveClo:0.00} eff / {r.ClothingDryClo:0.00} dry clo · wet {r.ClothingWetnessPct:0}%");

        float yWater = _y;
        (_waterLabel, _waterValueLabel) = Pair(panel, "hydration");
        _waterFill = Bar(panel, WaterColor);
        AddHudHover(panel, yWater, _y - yWater, "dehy",
            r => $"-{r.DehydrationPct:0.0}% wt · TBW {r.TotalBodyWaterL:0.0} L · Na {r.PlasmaSodiumMmolL:0.0} mmol/L");

        Rule(panel);
        Section(panel, "FUEL & BODY MASS");
        float yGlyc = _y;
        (_glycogenLabel, _glycogenValueLabel) = Pair(panel, "glycogen");
        (_glycogenFill, _ceilingTick) = BarWithTick(panel, GlycogenColor);
        AddHudHover(panel, yGlyc, _y - yGlyc, "glycogen",
            r => $"muscle {r.GlycogenPct:0.0}% · liver {r.LiverGlycogenPct:0}% · cap {r.CeilingPct:0.0}%");

        float yFood = _y;
        _foodLabel = Text(panel, "", 11, TextMuted, 2f);
        AddHudHover(panel, yFood, _y - yFood, "mass",
            r => $"{r.BodyMassKg:0.0} kg (fat {r.BodyFatKg:0.0}, lean {r.LeanMassKg:0.0}) · gut {r.FoodOnBoardKcal:0} kcal");

        Rule(panel);
        Section(panel, "MUSCLES (TANK · STRENGTH · LIVE WATTS)");
        float yLegs = _y;
        (_legsLabel, _legsValueLabel) = Pair(panel, "legs");
        _legsFill = Bar(panel, LegsColor);
        AddHudHover(panel, yLegs, _y - yLegs, "legs",
            r => $"tank {r.LegsPct:0.0}% · str {r.LegsStrengthPct:0}% · {r.LegsWatts:0}/{r.LegsLimitWatts:0} W");

        float yArms = _y;
        (_armsLabel, _armsValueLabel) = Pair(panel, "arms");
        _armsFill = Bar(panel, ArmsColor);
        AddHudHover(panel, yArms, _y - yArms, "arms",
            r => $"tank {r.ArmsPct:0.0}% · str {r.ArmsStrengthPct:0}% · {r.ArmsWatts:0}/{r.ArmsLimitWatts:0} W");

        float yBack = _y;
        (_backLabel, _backValueLabel) = Pair(panel, "back");
        _backFill = Bar(panel, BackColor);
        AddHudHover(panel, yBack, _y - yBack, "back",
            r => $"tank {r.BackPct:0.0}% · str {r.BackStrengthPct:0}% · {r.BackWatts:0}/{r.BackLimitWatts:0} W");

        Rule(panel);
        Section(panel, "STRAIN & LOAD");
        float yStrain = _y;
        _strainLabel = Text(panel, "", 11, TextMuted, 1f);
        AddHudHover(panel, yStrain, _y - yStrain, "eimd",
            r => $"damage {r.EimdPct:0.0}% · max 1-hand {r.HeaviestOneHandCarryKg:0.0} kg");

        float yLoad = _y;
        _loadLabel = Text(panel, "", 11, TextMuted, 2f);
        AddHudHover(panel, yLoad, _y - yLoad, "load",
            r => $"{r.PackKg:0} kg pack · {(r.Carrying ? "20 kg water can" : "free hands")}");

        _alarmLabel = WrappedText(panel, "", 12, AlarmColor, 20f);
        _alarmLabel.Visible = false;
        _noticeLabel = WrappedText(panel, "", 11, GlycogenColor, 38f);
        _noticeLabel.Visible = false;

        Footer(panel, viewSize);

        _tooltip = new HoverTooltip();
        _inspector = new StatsInspector(_tooltip, viewSize, PanelWidth);
        AddChild(_inspector);
        AddChild(_tooltip);
        BuildNoteOverlay(viewSize);
    }

    public void OpenNoteDialog(string contextSummary, Action<string> onSave, Action onCancel)
    {
        _onNoteSave = onSave;
        _onNoteCancel = onCancel;
        _noteContextLabel.Text = contextSummary;
        _noteInput.Text = "";
        _noteOverlay.Visible = true;
        _noteInput.GrabFocus();
    }

    public void CloseNoteDialog()
    {
        if (_noteOverlay != null) _noteOverlay.Visible = false;
        if (_noteInput != null) _noteInput.Text = "";
        _onNoteSave = null;
        _onNoteCancel = null;
    }

    private void AddHudHover(Panel panel, float y, float height, string key,
        Func<WorldReadout, string> liveValueFormatter)
    {
        _hudTooltipValues[key] = liveValueFormatter;
        var hit = new ColorRect
        {
            Position = new Vector2(Pad - 6f, y - 1f),
            Size = new Vector2(PanelWidth - Pad * 2f + 12f, height + 1f),
            Color = new Color(0f, 0f, 0f, 0f),
            MouseFilter = Control.MouseFilterEnum.Stop,
        };
        hit.MouseEntered += () =>
        {
            hit.Color = new Color(1f, 1f, 1f, 0.06f);
            string val = _inspector.FormatCurrentValue(key);
            _tooltip.ShowFor(key, val);
        };
        hit.MouseExited += () =>
        {
            hit.Color = new Color(0f, 0f, 0f, 0f);
            _tooltip.Clear(key);
        };
        panel.AddChild(hit);
    }

    public void Update(WorldReadout readout, double timeScale, bool paused,
        bool cruise, string presetName, string weatherName, string notice,
        double deltaSec, string llmStatus = "")
    {
        double waterPct = Math.Clamp(100.0 - readout.DehydrationPct * 10.0, 0.0, 100.0);
        if (!_displayStarted)
        {
            _displayStarted = true;
            _shownGlycogenPct = readout.GlycogenPct;
            _shownWaterPct = waterPct;
            _shownLegsPct = readout.LegsPct;
            _shownArmsPct = readout.ArmsPct;
            _shownBackPct = readout.BackPct;
        }

        UpdateTunnelOverlay(readout.TunnelVisionFrac);

        string speedTag = paused ? "PAUSED" : $"×{timeScale:0.##}";
        string cruiseTag = cruise ? " · CRUISE" : "";
        _clockLabel.Text = $"Day {readout.DayNumber} · {readout.ClockTime}  [{speedTag}{cruiseTag}]";

        double askedKmh = readout.AskedPaceMps * 3.6;
        bool paceCapped = askedKmh > 0.2 && readout.CreditedPaceKmh < askedKmh - 0.15;
        _doingLabel.Text = $"{readout.CurrentActivityText}  →  {readout.CreditedPaceKmh:0.0} km/h";
        _doingLabel.AddThemeColorOverride("font_color",
            paceCapped ? WarnColor : TextBright);
        _askedLabel.Text = $"asked {askedKmh:0.0} km/h · {presetName} · {weatherName} · air {readout.AmbientTempC:+0;-0;0} °C";

        _placeLabel.Text = readout.IsTerrainWorld
            ? $"({readout.PositionXMeters:0}, {readout.PositionZMeters:0}) m · {readout.ElevationMeters:0.#} m elev · walked {readout.OdometerMeters / 1000.0:0.00} km"
            : $"{readout.PositionMeters:0} m · {readout.ElevationMeters:0.#} m elev · walked {readout.OdometerMeters / 1000.0:0.00} km";
        _gradeLabel.Text = readout.IsTerrainWorld
            ? $"grade {readout.LiveGradePct:+0.#;-0.#;0}% · {readout.SurfaceName} · {readout.AspectText} · chunk {readout.ChunkLabel}"
            : $"grade {readout.LiveGradePct:+0.#;-0.#;0}% · {readout.SurfaceName} · {readout.DistanceToRouteEndMeters:0} m left";
        _llmLabel.Text = llmStatus;
        _llmLabel.Visible = llmStatus.Length > 0;

        // Felt-prose summary: legs + any active thermal, hydration, hunger, cardio, or upper-body strain.
        var feltParts = new List<string> { readout.LegsFelt };
        if (readout.ThermalFelt.Length > 0) feltParts.Add(readout.ThermalFelt);
        if (readout.HydrationFelt.Length > 0) feltParts.Add(readout.HydrationFelt);
        if (readout.HungerText.Length > 0) feltParts.Add(readout.HungerText);
        if (readout.CardioFelt.Length > 0) feltParts.Add(readout.CardioFelt);
        if (!readout.ArmsFelt.Contains("fresh", StringComparison.Ordinal))
            feltParts.Add(readout.ArmsFelt);
        if (!readout.BackFelt.Contains("fresh", StringComparison.Ordinal))
            feltParts.Add(readout.BackFelt);
        _feltLabel.Text = string.Join("; ", feltParts);

        // Cardio, thermoregulation, and hydration live meters.
        string visionTag = readout.TunnelVisionFrac > 0.08
            ? $" · tunnel {readout.TunnelVisionFrac * 100.0:0}%" : "";
        _cardioLabel.Text =
            $"pulse {readout.HeartRateBpm:0} bpm  ·  breath {readout.BreathingRateBpm:0} /min{visionTag}";
        _cardioLabel.AddThemeColorOverride("font_color",
            readout.HeartRateBpm >= 165.0 || readout.TunnelVisionFrac >= 0.35 ? AlarmColor
            : readout.HeartRateBpm >= 135.0 ? WarnColor : TextBright);

        string thermalRate = readout.ShiveringWatts > 10.0
            ? $"shiver {readout.ShiveringWatts:0} W"
            : readout.SweatRateLPerHour > 0.05
                ? $"sweat {readout.SweatRateLPerHour:0.00} L/h"
                : "steady";
        _thermalLabel.Text =
            $"core {readout.CoreTempC:0.0} °C · skin {readout.SkinTempC:0.0} °C · {thermalRate}";
        _thermalLabel.AddThemeColorOverride("font_color",
            readout.CoreTempC >= 38.5 ? AlarmColor
            : readout.CoreTempC <= 35.5 ? ColdColor
            : TextMuted);

        string wetText = readout.ClothingWetnessPct > 2.0
            ? $" · wet {readout.ClothingWetnessPct:0}%" : " · dry";
        _gearLabel.Text =
            $"gear {readout.ClothingDryClo:0.00} clo{wetText} · wind {readout.WindSpeedMps:0.#} m/s";

        double EaseOf(double shownPct, double simPct)
            => Ease(_displayStarted, shownPct, simPct, deltaSec);
        _shownWaterPct = EaseOf(_shownWaterPct, waterPct);
        _shownGlycogenPct = EaseOf(_shownGlycogenPct, readout.GlycogenPct);
        _shownLegsPct = EaseOf(_shownLegsPct, readout.LegsPct);
        _shownArmsPct = EaseOf(_shownArmsPct, readout.ArmsPct);
        _shownBackPct = EaseOf(_shownBackPct, readout.BackPct);

        string gutWater = readout.GutWaterL > 0.02 ? $" · gut {readout.GutWaterL:0.00} L" : "";
        _waterLabel.Text = $"water -{readout.DehydrationPct:0.0}% wt{gutWater}";
        _waterValueLabel.Text = $"Na {readout.PlasmaSodiumMmolL:0.#} mmol/L";
        _waterValueLabel.AddThemeColorOverride("font_color",
            readout.PlasmaSodiumMmolL <= 132.0 || readout.PlasmaSodiumMmolL >= 147.0
                ? AlarmColor : TextDim);
        _waterFill.Color = readout.DehydrationPct >= 5.0 ? AlarmColor
            : readout.DehydrationPct >= 2.5 ? WarnColor : WaterColor;
        SetBar(_waterFill, _shownWaterPct);

        _glycogenLabel.Text = $"glycogen {readout.GlycogenPct:0.0}% · liver {readout.LiverGlycogenPct:0}%";
        _glycogenValueLabel.Text = $"cap {readout.CeilingPct:0.0}%";
        SetBar(_glycogenFill, _shownGlycogenPct);
        float trackW = PanelWidth - Pad * 2f;
        _ceilingTick.Position = new Vector2(
            trackW * (float)Math.Clamp(readout.CeilingPct, 0.0, 100.0) / 100f - 1f,
            -2f);

        string modeTag = readout.AmbientFed ? "ambient" : "real";
        string stomach = readout.FoodOnBoardKcal > 1.0
            ? $"gut {readout.FoodOnBoardKcal:0} kcal" : "stomach empty";
        _foodLabel.Text =
            $"{modeTag} · {stomach} · {readout.BodyMassKg:0.0} kg (fat {readout.BodyFatKg:0.0})";

        SetTank(_legsLabel, "legs", _legsValueLabel, _legsFill, _shownLegsPct,
            readout.LegsStrengthPct, readout.LegsWatts, readout.LegsLimitWatts);
        SetTank(_armsLabel, "arms", _armsValueLabel, _armsFill, _shownArmsPct,
            readout.ArmsStrengthPct, readout.ArmsWatts, readout.ArmsLimitWatts);
        SetTank(_backLabel, "back", _backValueLabel, _backFill, _shownBackPct,
            readout.BackStrengthPct, readout.BackWatts, readout.BackLimitWatts);

        string held = readout.CappedCount > 0
            ? $"held: {readout.CappedCount}" : "no cap";
        _strainLabel.Text =
            $"damage {readout.EimdPct:0.0}% · {held} · max 1-hand {readout.HeaviestOneHandCarryKg:0} kg";
        string packText = readout.PackKg > 0.5 ? $"{readout.PackKg:0} kg pack" : "no pack";
        string canText = readout.Carrying ? "20 kg water can" : "free hands";
        _loadLabel.Text = $"load: {packText} · {canText}";

        string alarm = readout.VitalWarning.Length > 0
            ? readout.VitalWarning
            : readout.RefusalReason.Length > 0
                ? readout.RefusalReason
                : readout.OutOfFuel ? "out of fuel — pace severely slowed" : "";
        _alarmLabel.Text = alarm;
        _alarmLabel.Visible = alarm.Length > 0;

        _noticeLabel.Text = notice;
        _noticeLabel.Visible = notice.Length > 0;

        if (readout.RecentEvents.Count > 0)
        {
            _eventPanel.Visible = true;
            _eventLabel.Text = string.Join("\n", readout.RecentEvents);
        }
        else
        {
            _eventPanel.Visible = false;
        }

        _inspector.UpdateStats(readout);
        if (_tooltip.Visible && _hudTooltipValues.TryGetValue(_tooltip.ActiveKey, out var fmt))
            _tooltip.UpdateValue(fmt(readout));
        _tooltip.FollowMouse(GetViewport().GetMousePosition(), GetViewport().GetVisibleRect().Size);
    }

    private void BuildTunnelOverlay(Vector2 viewSize)
    {
        float sceneW = viewSize.X - PanelWidth;
        _tunnelTop = MakeTunnelEdge(new Vector2(0f, 0f), new Vector2(sceneW, 0f));
        _tunnelBottom = MakeTunnelEdge(new Vector2(0f, viewSize.Y), new Vector2(sceneW, 0f));
        _tunnelLeft = MakeTunnelEdge(new Vector2(0f, 0f), new Vector2(0f, viewSize.Y));
        _tunnelRight = MakeTunnelEdge(new Vector2(sceneW, 0f), new Vector2(0f, viewSize.Y));
    }

    private ColorRect MakeTunnelEdge(Vector2 pos, Vector2 size)
    {
        var rect = new ColorRect
        {
            Position = pos,
            Size = size,
            Color = new Color(0.02f, 0.02f, 0.03f, 0f),
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        AddChild(rect);
        return rect;
    }

    private void UpdateTunnelOverlay(double tunnelFrac)
    {
        float f = (float)Math.Clamp(tunnelFrac, 0.0, 1.0);
        Vector2 viewSize = GetViewport().GetVisibleRect().Size;
        float sceneW = viewSize.X - PanelWidth;
        float edgeH = f * viewSize.Y * 0.24f;
        float edgeW = f * sceneW * 0.20f;
        var tint = new Color(0.02f, 0.02f, 0.03f, f * 0.72f);

        _tunnelTop.Size = new Vector2(sceneW, edgeH);
        _tunnelTop.Color = tint;
        _tunnelBottom.Position = new Vector2(0f, viewSize.Y - edgeH);
        _tunnelBottom.Size = new Vector2(sceneW, edgeH);
        _tunnelBottom.Color = tint;
        _tunnelLeft.Size = new Vector2(edgeW, viewSize.Y);
        _tunnelLeft.Color = tint;
        _tunnelRight.Position = new Vector2(sceneW - edgeW, 0f);
        _tunnelRight.Size = new Vector2(edgeW, viewSize.Y);
        _tunnelRight.Color = tint;
    }

    private void BuildEventFeed(Vector2 viewSize)
    {
        float w = 440f;
        float h = 104f;
        _eventPanel = new Panel
        {
            Position = new Vector2(20f, viewSize.Y - h - 20f),
            Size = new Vector2(w, h),
            Visible = false,
        };
        var style = new StyleBoxFlat
        {
            BgColor = new Color(0.04f, 0.05f, 0.07f, 0.56f),
            BorderColor = EdgeColor,
            BorderWidthLeft = 1,
            BorderWidthTop = 1,
            BorderWidthRight = 1,
            BorderWidthBottom = 1,
        };
        _eventPanel.AddThemeStyleboxOverride("panel", style);
        AddChild(_eventPanel);

        _eventLabel = new Label
        {
            Position = new Vector2(10f, 8f),
            Size = new Vector2(w - 20f, h - 16f),
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
        };
        _eventLabel.AddThemeFontSizeOverride("font_size", 11);
        _eventLabel.AddThemeColorOverride("font_color", TextMuted);
        _eventPanel.AddChild(_eventLabel);
    }

    private static void SetTank(Label name, string group, Label value,
        ColorRect fill, double pct, double strengthPct, double watts,
        double limitWatts)
    {
        name.Text = $"{group} {pct:0.0}%  ·  str {strengthPct:0}%";
        value.Text = $"{watts:0.#} / {limitWatts:0.#} W";
        value.AddThemeColorOverride("font_color",
            watts > limitWatts ? AlarmColor : TextDim);
        SetBar(fill, pct);
    }

    private static double Ease(bool started, double shownPct, double simPct,
        double deltaSec)
    {
        if (!started || deltaSec <= 0.0) return simPct;
        double movedPct = shownPct + (simPct - shownPct)
            * (1.0 - Math.Exp(-deltaSec / DisplayTauSec));
        return Math.Abs(simPct - movedPct) < 0.1 ? simPct : movedPct;
    }

    private static void SetBar(ColorRect fill, double pct)
    {
        fill.Size = new Vector2(
            (PanelWidth - Pad * 2f) * (float)Math.Clamp(pct, 0.0, 100.0) / 100f,
            BarHeight);
    }

    private Label Text(Panel panel, string text, int size, Color color,
        float gap = 0f)
    {
        var label = new Label
        {
            Text = text,
            Position = new Vector2(Pad, _y),
            Size = new Vector2(PanelWidth - Pad * 2f, size + 5f),
        };
        label.AddThemeFontSizeOverride("font_size", size);
        label.AddThemeColorOverride("font_color", color);
        panel.AddChild(label);
        _y += size + 5f + gap;
        return label;
    }

    private Label WrappedText(Panel panel, string text, int size, Color color,
        float height)
    {
        var label = new Label
        {
            Text = text,
            Position = new Vector2(Pad, _y),
            Size = new Vector2(PanelWidth - Pad * 2f, height),
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
        };
        label.AddThemeFontSizeOverride("font_size", size);
        label.AddThemeColorOverride("font_color", color);
        panel.AddChild(label);
        _y += height + 3f;
        return label;
    }

    private void Section(Panel panel, string title)
    {
        Text(panel, title, 10, TextDim, 2f);
    }

    private (Label Name, Label Value) Pair(Panel panel, string name)
    {
        float rowY = _y;
        var label = new Label
        {
            Text = name,
            Position = new Vector2(Pad, rowY),
        };
        label.AddThemeFontSizeOverride("font_size", 12);
        label.AddThemeColorOverride("font_color", TextMuted);
        panel.AddChild(label);

        var value = new Label
        {
            Text = "",
            Position = new Vector2(Pad, rowY),
            Size = new Vector2(PanelWidth - Pad * 2f, 16f),
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        value.AddThemeFontSizeOverride("font_size", 11);
        value.AddThemeColorOverride("font_color", TextDim);
        panel.AddChild(value);

        _y += 18f;
        return (label, value);
    }

    private ColorRect Bar(Panel panel, Color color)
    {
        var track = new ColorRect
        {
            Position = new Vector2(Pad, _y),
            Size = new Vector2(PanelWidth - Pad * 2f, BarHeight),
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
        _y += BarHeight + 7f;
        return fill;
    }

    private (ColorRect Fill, ColorRect Tick) BarWithTick(Panel panel, Color color)
    {
        var track = new ColorRect
        {
            Position = new Vector2(Pad, _y),
            Size = new Vector2(PanelWidth - Pad * 2f, BarHeight),
            Color = TrackColor,
        };
        var fill = new ColorRect
        {
            Position = Vector2.Zero,
            Size = new Vector2(0f, BarHeight),
            Color = color,
        };
        var tick = new ColorRect
        {
            Position = new Vector2(PanelWidth - Pad * 2f, -2f),
            Size = new Vector2(2f, BarHeight + 4f),
            Color = CeilingTickColor,
        };
        track.AddChild(fill);
        track.AddChild(tick);
        panel.AddChild(track);
        _y += BarHeight + 7f;
        return (fill, tick);
    }

    private void Rule(Panel panel)
    {
        var line = new ColorRect
        {
            Position = new Vector2(Pad, _y),
            Size = new Vector2(PanelWidth - Pad * 2f, 1f),
            Color = TrackColor,
        };
        panel.AddChild(line);
        _y += 6f;
    }

    private static readonly string[] FooterLines =
    {
        "WASD  move   Click/Drag/Arrows  look   1–5  pace",
        "X  inspect nearby   O  LLM author   T  cruise   Space  jump",
        "P  pack (0/5/16/25)  C  20 kg can  E  eat   Q  drink (+Shift Na)",
        "G  gear (clo)        K  weather      [ / ]  air ±5 °C",
        "Z  sleep 8 h         R  rest 60%     F  real/ambient",
        "Tab/I  stats   V  mute   +/−/wheel  speed   0  pause",
        "F9  screenshot + note",
        "Esc  unlock cursor / quit",
    };

    private static void Footer(Panel panel, Vector2 viewSize)
    {
        float y = viewSize.Y - 10f - FooterLines.Length * 14f;
        foreach (string line in FooterLines)
        {
            var label = new Label
            {
                Text = line,
                Position = new Vector2(Pad, y),
            };
            label.AddThemeFontSizeOverride("font_size", 10);
            label.AddThemeColorOverride("font_color", TextDim);
            panel.AddChild(label);
            y += 14f;
        }
    }

    private void BuildNoteOverlay(Vector2 viewSize)
    {
        _noteLayer = new CanvasLayer { Layer = 20 };
        AddChild(_noteLayer);

        _noteOverlay = new ColorRect
        {
            Position = Vector2.Zero,
            Size = viewSize,
            Color = new Color(0.01f, 0.02f, 0.03f, 0.62f),
            MouseFilter = Control.MouseFilterEnum.Stop,
            Visible = false,
        };
        _noteOverlay.GuiInput += OnNoteOverlayGuiInput;
        _noteLayer.AddChild(_noteOverlay);

        float modalW = 620f;
        float modalH = 300f;
        var modal = new Panel
        {
            Position = new Vector2((viewSize.X - modalW) * 0.5f, (viewSize.Y - modalH) * 0.5f),
            Size = new Vector2(modalW, modalH),
        };
        modal.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = new Color(PanelColor.R, PanelColor.G, PanelColor.B, 0.96f),
            BorderColor = EdgeColor,
            BorderWidthLeft = 1,
            BorderWidthTop = 1,
            BorderWidthRight = 1,
            BorderWidthBottom = 1,
            CornerRadiusTopLeft = 4,
            CornerRadiusTopRight = 4,
            CornerRadiusBottomLeft = 4,
            CornerRadiusBottomRight = 4,
        });
        _noteOverlay.AddChild(modal);

        var header = new Label
        {
            Text = "Screenshot Note  (F9)",
            Position = new Vector2(18f, 14f),
            Size = new Vector2(modalW - 36f, 24f),
        };
        header.AddThemeFontSizeOverride("font_size", 16);
        header.AddThemeColorOverride("font_color", TextBright);
        modal.AddChild(header);

        _noteContextLabel = new Label
        {
            Text = "",
            Position = new Vector2(18f, 40f),
            Size = new Vector2(modalW - 36f, 20f),
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
        };
        _noteContextLabel.AddThemeFontSizeOverride("font_size", 11);
        _noteContextLabel.AddThemeColorOverride("font_color", TextMuted);
        modal.AddChild(_noteContextLabel);

        _noteInput = new TextEdit
        {
            Position = new Vector2(18f, 68f),
            Size = new Vector2(modalW - 36f, modalH - 122f),
            PlaceholderText = "Type your note for the agent... (Enter to save, Shift+Enter for newline, Esc to cancel)",
            WrapMode = TextEdit.LineWrappingMode.Boundary,
        };
        _noteInput.AddThemeFontSizeOverride("font_size", 13);
        _noteInput.AddThemeColorOverride("font_color", TextBright);
        _noteInput.AddThemeColorOverride("font_placeholder_color", TextDim);
        var inputNormal = new StyleBoxFlat
        {
            BgColor = new Color(0.02f, 0.03f, 0.04f, 0.95f),
            BorderColor = EdgeColor,
            BorderWidthLeft = 1,
            BorderWidthTop = 1,
            BorderWidthRight = 1,
            BorderWidthBottom = 1,
            ContentMarginLeft = 10f,
            ContentMarginTop = 8f,
            ContentMarginRight = 10f,
            ContentMarginBottom = 8f,
        };
        var inputFocus = new StyleBoxFlat
        {
            BgColor = new Color(0.02f, 0.03f, 0.04f, 0.98f),
            BorderColor = TextMuted,
            BorderWidthLeft = 1,
            BorderWidthTop = 1,
            BorderWidthRight = 1,
            BorderWidthBottom = 1,
            ContentMarginLeft = 10f,
            ContentMarginTop = 8f,
            ContentMarginRight = 10f,
            ContentMarginBottom = 8f,
        };
        _noteInput.AddThemeStyleboxOverride("normal", inputNormal);
        _noteInput.AddThemeStyleboxOverride("focus", inputFocus);
        _noteInput.GuiInput += OnNoteInputGuiInput;
        modal.AddChild(_noteInput);

        var cancelBtn = new Button
        {
            Text = "Cancel (Esc)",
            Position = new Vector2(modalW - 18f - 120f - 10f - 116f, modalH - 42f),
            Size = new Vector2(116f, 30f),
            FocusMode = Control.FocusModeEnum.None,
        };
        cancelBtn.AddThemeFontSizeOverride("font_size", 12);
        cancelBtn.Pressed += HandleNoteCancel;
        modal.AddChild(cancelBtn);

        var saveBtn = new Button
        {
            Text = "Save (Enter)",
            Position = new Vector2(modalW - 18f - 120f, modalH - 42f),
            Size = new Vector2(120f, 30f),
            FocusMode = Control.FocusModeEnum.None,
        };
        saveBtn.AddThemeFontSizeOverride("font_size", 12);
        saveBtn.Pressed += HandleNoteSave;
        modal.AddChild(saveBtn);
    }

    private void OnNoteOverlayGuiInput(InputEvent @event)
    {
        if (@event is InputEventKey keyEvent && keyEvent.Pressed && !keyEvent.Echo
            && keyEvent.Keycode == Key.Escape)
        {
            _noteOverlay.AcceptEvent();
            HandleNoteCancel();
        }
    }

    private void OnNoteInputGuiInput(InputEvent @event)
    {
        if (@event is not InputEventKey keyEvent || !keyEvent.Pressed || keyEvent.Echo)
            return;

        if (keyEvent.Keycode == Key.Escape)
        {
            _noteInput.AcceptEvent();
            HandleNoteCancel();
            return;
        }
        if (keyEvent.Keycode == Key.Enter || keyEvent.Keycode == Key.KpEnter)
        {
            if (!keyEvent.ShiftPressed || keyEvent.CtrlPressed)
            {
                _noteInput.AcceptEvent();
                HandleNoteSave();
            }
        }
    }

    private void HandleNoteSave()
    {
        if (!NoteDialogOpen) return;
        string text = _noteInput.Text.Trim();
        Action<string> onSave = _onNoteSave;
        CloseNoteDialog();
        if (onSave != null) onSave(text);
    }

    private void HandleNoteCancel()
    {
        if (!NoteDialogOpen) return;
        Action onCancel = _onNoteCancel;
        CloseNoteDialog();
        if (onCancel != null) onCancel();
    }
}
