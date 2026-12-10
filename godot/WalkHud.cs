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
    private const float MajorBarHeight = 7.0f;
    private const float StaminaBarHeight = 6.0f;
    private const double DisplayTauSec = 0.65;

    private static readonly Color PanelColor = new Color(0.04f, 0.05f, 0.07f, 0.78f);
    private static readonly Color EdgeColor = new Color(0.72f, 0.76f, 0.80f, 0.30f);
    private static readonly Color TrackColor = new Color(1.0f, 1.0f, 1.0f, 0.12f);
    private static readonly Color CeilingTickColor = new Color(0.96f, 0.96f, 0.96f, 0.85f);
    private static readonly Color TextBright = new Color(0.96f, 0.97f, 0.98f);
    private static readonly Color TextClear = new Color(0.84f, 0.88f, 0.92f);
    private static readonly Color TextMuted = new Color(0.76f, 0.80f, 0.85f);
    private static readonly Color TextDim = new Color(0.60f, 0.65f, 0.72f);
    private static readonly Color GlycogenColor = new Color(0.92f, 0.78f, 0.28f);
    private static readonly Color WaterColor = new Color(0.32f, 0.70f, 0.94f);
    private static readonly Color LegsColor = new Color(0.38f, 0.78f, 0.44f);
    private static readonly Color ArmsColor = new Color(0.90f, 0.58f, 0.24f);
    private static readonly Color BackColor = new Color(0.66f, 0.48f, 0.86f);
    private static readonly Color ColdColor = new Color(0.45f, 0.78f, 0.98f);
    private static readonly Color WarnColor = new Color(0.96f, 0.72f, 0.24f);
    private static readonly Color AlarmColor = new Color(0.96f, 0.36f, 0.32f);

    private Label _clockLabel = null!;
    private Label _tempWeatherLabel = null!;
    private Label _windLabel = null!;
    private Label _placeLabel = null!;

    private Label _activityLabel = null!;
    private Label _feltLabel = null!;

    private Label _thermalGearLabel = null!;
    private Label _cardioLabel = null!;
    private Label _waterLabel = null!;
    private Label _waterValueLabel = null!;
    private ColorRect _waterFill = null!;

    private Label _glycogenLabel = null!;
    private Label _glycogenValueLabel = null!;
    private ColorRect _glycogenFill = null!;
    private ColorRect _ceilingTick = null!;

    private Label _legsLabel = null!;
    private Label _legsValueLabel = null!;
    private ColorRect _legsFill = null!;
    private Label _armsLabel = null!;
    private Label _armsValueLabel = null!;
    private ColorRect _armsFill = null!;
    private Label _backLabel = null!;
    private Label _backValueLabel = null!;
    private ColorRect _backFill = null!;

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
    private readonly Dictionary<Label, Color> _labelColors = new();
    private readonly List<string> _feltParts = new(7);
    private string _lastRawLegsFelt;
    private string _lastCanonicalLegsFelt = "";
    private WorldReadout _lastReadout;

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
        if (!_inspector.Visible && _tooltip.ActiveSource == HoverTooltip.TooltipSource.Inspector)
            _tooltip.Clear(_tooltip.ActiveKey, HoverTooltip.TooltipSource.Inspector);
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

        // 1. Header: Date & Clock + All Stats button
        _clockLabel = new Label
        {
            Text = "",
            Position = new Vector2(Pad, 12f),
            Size = new Vector2(PanelWidth - Pad * 2f - 114f, 28f),
        };
        _clockLabel.AddThemeFontSizeOverride("font_size", 21);
        _clockLabel.AddThemeColorOverride("font_color", TextBright);
        panel.AddChild(_clockLabel);

        _statsButton = new Button
        {
            Text = "All Stats (Tab)",
            Position = new Vector2(PanelWidth - Pad - 108f, 14f),
            Size = new Vector2(108f, 24f),
            FocusMode = Control.FocusModeEnum.None,
        };
        _statsButton.AddThemeFontSizeOverride("font_size", 11);
        _statsButton.Pressed += ToggleInspector;
        panel.AddChild(_statsButton);

        float footerHeight = FooterLines.Length * 15f + 18f;
        var stack = new VBoxContainer
        {
            Position = new Vector2(Pad, 46f),
            Size = new Vector2(PanelWidth - Pad * 2f, viewSize.Y - 46f - footerHeight - 8f),
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        stack.AddThemeConstantOverride("separation", 5);
        panel.AddChild(stack);

        // 2. ENVIRONMENT
        Rule(stack);
        Section(stack, "ENVIRONMENT");
        _tempWeatherLabel = WrappedText(stack, "", 17, TextBright);
        AddHudHover(stack, _tempWeatherLabel, "air",
            r => $"{r.AmbientTempC * 9.0 / 5.0 + 32.0:0.0} °F · RH {r.RelativeHumidityPct:0}% · sun {r.SolarRadiationWPerM2:0} W/m²");

        _windLabel = WrappedText(stack, "", 14, TextBright);
        AddHudHover(stack, _windLabel, "wind",
            r => r.IsTerrainWorld && r.LocalWindCompassFrom.Length > 0
                ? $"{r.WindSpeedMps * 2.23693629:0.0} mph {r.LocalWindCompassFrom} · {r.LocalWindCharacterText} · {r.MicroShelterTag}"
                : $"{r.WindSpeedMps * 2.23693629:0.0} mph");

        _placeLabel = WrappedText(stack, "", 12, TextClear);

        // 3. SURVIVOR & FEEL
        Rule(stack);
        Section(stack, "SURVIVOR & FEEL");
        _activityLabel = WrappedText(stack, "", 13, TextBright);
        _feltLabel = WrappedText(stack, "", 13, TextBright);

        // 4. VITALS
        Rule(stack);
        Section(stack, "VITALS");
        _thermalGearLabel = WrappedText(stack, "", 12, TextBright);
        AddHudHover(stack, _thermalGearLabel, "core",
            r => $"core {r.CoreTempC * 9.0 / 5.0 + 32.0:0.0} °F · skin {r.SkinTempC * 9.0 / 5.0 + 32.0:0.0} °F · {r.ClothingEffectiveClo:0.00}/{r.ClothingDryClo:0.00} clo");

        _cardioLabel = WrappedText(stack, "", 12, TextBright);
        AddHudHover(stack, _cardioLabel, "hr",
            r => $"{r.HeartRateBpm:0} bpm · {r.BreathingRateBpm:0} /min · ceiling {r.EffectiveVo2maxWatts:0} W");

        (_waterLabel, _waterValueLabel, _waterFill, _) = AddBarRow(stack, "Hydration", WaterColor, MajorBarHeight, withTick: false, "dehy",
            r => $"-{r.DehydrationPct:0.0}% wt · TBW {r.TotalBodyWaterL * 1.05668821:0.0} qt · Na {r.PlasmaSodiumMmolL:0.0} mmol/L");

        (_glycogenLabel, _glycogenValueLabel, _glycogenFill, _ceilingTick) = AddBarRow(stack, "Energy", GlycogenColor, MajorBarHeight, withTick: true, "glycogen",
            r => $"muscle {r.GlycogenPct:0.0}% · liver {r.LiverGlycogenPct:0}% · cap {r.CeilingPct:0.0}%");

        (_legsLabel, _legsValueLabel, _legsFill, _) = AddBarRow(stack, "Legs", LegsColor, StaminaBarHeight, withTick: false, "legs",
            r => $"tank {r.LegsPct:0.0}% · str {r.LegsStrengthPct:0}% · {r.LegsWatts:0}/{r.LegsLimitWatts:0} W");

        (_armsLabel, _armsValueLabel, _armsFill, _) = AddBarRow(stack, "Arms", ArmsColor, StaminaBarHeight, withTick: false, "arms",
            r => $"tank {r.ArmsPct:0.0}% · str {r.ArmsStrengthPct:0}% · {r.ArmsWatts:0}/{r.ArmsLimitWatts:0} W");

        (_backLabel, _backValueLabel, _backFill, _) = AddBarRow(stack, "Back", BackColor, StaminaBarHeight, withTick: false, "back",
            r => $"tank {r.BackPct:0.0}% · str {r.BackStrengthPct:0}% · {r.BackWatts:0}/{r.BackLimitWatts:0} W");

        _loadLabel = WrappedText(stack, "", 12, TextMuted);
        AddHudHover(stack, _loadLabel, "load",
            r => $"{r.PackKg * 2.20462262:0} lb pack · {(r.Carrying ? "44 lb water can" : "free hands")} · damage {r.EimdPct:0.0}% · max 1-hand {r.HeaviestOneHandCarryKg * 2.20462262:0} lb");

        // 5. Warnings / Notices
        _alarmLabel = WrappedText(stack, "", 13, AlarmColor);
        _alarmLabel.Visible = false;
        _noticeLabel = WrappedText(stack, "", 12, GlycogenColor);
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

    private void AddHudHover(VBoxContainer parent, Control content, string key,
        Func<WorldReadout, string> liveValueFormatter)
    {
        _hudTooltipValues[key] = liveValueFormatter;
        int idx = content.GetIndex();
        parent.RemoveChild(content);

        var wrapper = WrapHoverContainer(content, key);
        parent.AddChild(wrapper);
        parent.MoveChild(wrapper, idx);
    }

    private PanelContainer WrapHoverContainer(Control content, string key)
    {
        var normalStyle = new StyleBoxFlat
        {
            BgColor = new Color(0f, 0f, 0f, 0f),
        };
        var hoverStyle = new StyleBoxFlat
        {
            BgColor = new Color(1f, 1f, 1f, 0.06f),
            ExpandMarginLeft = 6f,
            ExpandMarginRight = 6f,
            ExpandMarginTop = 2f,
            ExpandMarginBottom = 2f,
            CornerRadiusTopLeft = 3,
            CornerRadiusTopRight = 3,
            CornerRadiusBottomLeft = 3,
            CornerRadiusBottomRight = 3,
        };

        var box = new PanelContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            MouseFilter = Control.MouseFilterEnum.Stop,
        };
        box.AddThemeStyleboxOverride("panel", normalStyle);
        box.AddChild(content);

        box.MouseEntered += () =>
        {
            box.AddThemeStyleboxOverride("panel", hoverStyle);
            string val = (_lastReadout is not null && _hudTooltipValues.TryGetValue(key, out var fmt))
                ? fmt(_lastReadout)
                : _inspector.FormatCurrentValue(key);
            _tooltip.ShowFor(key, val, HoverTooltip.TooltipSource.Hud);
        };
        box.MouseExited += () =>
        {
            box.AddThemeStyleboxOverride("panel", normalStyle);
            _tooltip.Clear(key, HoverTooltip.TooltipSource.Hud);
        };
        return box;
    }

    public void Update(WorldReadout readout, double timeScale, bool paused,
        bool cruise, string weatherName, string notice,
        double deltaSec, string dateLabel = "", string surfaceOverride = "")
    {
        _lastReadout = readout;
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

        // 1. Header
        string dateClock = dateLabel.Length > 0 ? dateLabel : $"Day {readout.DayNumber} · {readout.ClockTime}";
        string speedTag = paused ? "PAUSED" : $"×{timeScale:0.##}";
        _clockLabel.Text = $"{dateClock}  [{speedTag}]";

        // 2. ENVIRONMENT
        double airF = readout.AmbientTempC * 9.0 / 5.0 + 32.0;
        int airFRounded = (int)Math.Round(airF);
        string cleanWeather = weatherName.Replace(" · ", "  ·  ");
        _tempWeatherLabel.Text = $"{airFRounded} °F  ·  {cleanWeather}";
        SetLabelColor(_tempWeatherLabel,
            airFRounded <= 32 ? ColdColor
            : airFRounded >= 85 ? WarnColor
            : TextBright);

        double windMph = readout.WindSpeedMps * 2.23693629;
        string shelterTag = readout.MicroShelterTag;
        if (shelterTag == "open" && readout.LocalWindCharacterText.Length > 0)
            shelterTag = readout.LocalWindCharacterText;
        else if (shelterTag.Length == 0)
            shelterTag = readout.LocalWindCharacterText;

        string windDetail = readout.IsTerrainWorld && readout.LocalWindCompassFrom.Length > 0
            ? (shelterTag.Length > 0
                ? $"{windMph:0.0} mph {readout.LocalWindCompassFrom}  ·  {shelterTag}"
                : $"{windMph:0.0} mph {readout.LocalWindCompassFrom}")
            : $"{windMph:0.0} mph";
        _windLabel.Text = $"Wind  {windDetail}";

        double elevAslM = readout.ElevationAslMeters > 100.0 ? readout.ElevationAslMeters : readout.ElevationMeters;
        double elevFt = elevAslM * 3.2808399;
        double odomMi = readout.OdometerMeters * 0.00062137119;
        string odomText = odomMi < 0.10 ? $"{readout.OdometerMeters * 3.2808399:0} ft" : $"{odomMi:0.00} mi";
        string displaySurface = surfaceOverride.Length > 0 ? surfaceOverride : readout.SurfaceName;
        _placeLabel.Text = readout.IsTerrainWorld
            ? $"{elevFt:N0} ft elev  ·  {readout.LiveGradePct:+0;-0;0}% {readout.AspectText} {displaySurface}  ·  walked {odomText}"
            : $"{elevFt:N0} ft elev  ·  {readout.LiveGradePct:+0;-0;0}% {displaySurface}  ·  walked {odomText}";

        // 3. SURVIVOR & FEEL
        double askedMph = readout.AskedPaceMps * 2.23693629;
        double creditedMph = readout.CreditedPaceKmh * 0.62137119;
        bool paceCapped = askedMph > 0.15 && creditedMph < askedMph - 0.10;
        string activityText = FormatActivityImperial(readout, creditedMph);
        if (cruise && !readout.IsSleeping && !readout.IsResting)
            activityText += "  ·  cruise";
        _activityLabel.Text = activityText;
        SetLabelColor(_activityLabel, paceCapped ? WarnColor : TextBright);

        _feltParts.Clear();
        string legsFelt = CanonicalStableLegsFelt(readout.LegsFelt);
        if (legsFelt.Length > 0) _feltParts.Add(CapitalizeFirst(legsFelt));
        if (readout.ThermalFelt.Length > 0) _feltParts.Add(readout.ThermalFelt);
        if (readout.HydrationFelt.Length > 0) _feltParts.Add(readout.HydrationFelt);
        if (readout.HungerText.Length > 0) _feltParts.Add(readout.HungerText);
        if (readout.CardioFelt.Length > 0) _feltParts.Add(readout.CardioFelt);
        if (!readout.ArmsFelt.Contains("fresh", StringComparison.Ordinal))
            _feltParts.Add(readout.ArmsFelt);
        if (!readout.BackFelt.Contains("fresh", StringComparison.Ordinal))
            _feltParts.Add(readout.BackFelt);
        _feltLabel.Text = string.Join("; ", _feltParts);

        // 4. VITALS
        double coreF = readout.CoreTempC * 9.0 / 5.0 + 32.0;
        string gearWet = readout.ClothingWetnessPct > 2.0
            ? $"wet {readout.ClothingWetnessPct:0}%" : "dry";
        string thermActive = readout.ShiveringWatts > 10.0
            ? "  ·  shivering"
            : readout.SweatRateLPerHour > 0.05
                ? "  ·  sweating"
                : "";
        _thermalGearLabel.Text = $"Core {coreF:0.0} °F  ·  Gear {readout.ClothingDryClo:0.00} clo ({gearWet}){thermActive}";
        SetLabelColor(_thermalGearLabel,
            coreF <= 96.0 ? ColdColor
            : coreF >= 101.0 ? AlarmColor
            : TextBright);

        string visionTag = readout.TunnelVisionFrac > 0.08
            ? $"  ·  tunnel {readout.TunnelVisionFrac * 100.0:0}%" : "";
        _cardioLabel.Text = $"Pulse {readout.HeartRateBpm:0} bpm  ·  Breath {readout.BreathingRateBpm:0} /min{visionTag}";
        SetLabelColor(_cardioLabel,
            readout.HeartRateBpm >= 165.0 || readout.TunnelVisionFrac >= 0.35 ? AlarmColor
            : readout.HeartRateBpm >= 135.0 ? WarnColor : TextBright);

        double EaseOf(double shownPct, double simPct)
            => Ease(_displayStarted, shownPct, simPct, deltaSec);
        _shownWaterPct = EaseOf(_shownWaterPct, waterPct);
        _shownGlycogenPct = EaseOf(_shownGlycogenPct, readout.GlycogenPct);
        _shownLegsPct = EaseOf(_shownLegsPct, readout.LegsPct);
        _shownArmsPct = EaseOf(_shownArmsPct, readout.ArmsPct);
        _shownBackPct = EaseOf(_shownBackPct, readout.BackPct);

        double gutFlOz = readout.GutWaterL * 33.8140227;
        bool abnormalNa = readout.PlasmaSodiumMmolL <= 132.0 || readout.PlasmaSodiumMmolL >= 147.0;
        _waterLabel.Text = $"Hydration  {waterPct:0}%";
        if (abnormalNa)
        {
            _waterValueLabel.Text = $"Na {readout.PlasmaSodiumMmolL:0.#} mmol/L";
            SetLabelColor(_waterValueLabel, AlarmColor);
        }
        else if (gutFlOz > 0.7)
        {
            _waterValueLabel.Text = $"gut {gutFlOz:0} fl oz";
            SetLabelColor(_waterValueLabel, TextMuted);
        }
        else
        {
            _waterValueLabel.Text = "";
        }
        _waterFill.Color = readout.DehydrationPct >= 5.0 ? AlarmColor
            : readout.DehydrationPct >= 2.5 ? WarnColor : WaterColor;
        SetBar(_waterFill, _shownWaterPct, MajorBarHeight);

        _glycogenLabel.Text = $"Energy  {readout.GlycogenPct:0.0}%";
        _glycogenValueLabel.Text = readout.FoodOnBoardKcal > 1.0
            ? $"gut {readout.FoodOnBoardKcal:0} kcal" : "stomach empty";
        SetLabelColor(_glycogenValueLabel,
            readout.FoodOnBoardKcal > 1.0 ? TextMuted : TextDim);
        SetBar(_glycogenFill, _shownGlycogenPct, MajorBarHeight);
        float tickTrackW = _ceilingTick.GetParent<Control>()?.Size.X > 1f
            ? _ceilingTick.GetParent<Control>().Size.X
            : PanelWidth - Pad * 2f;
        _ceilingTick.Position = new Vector2(
            tickTrackW * (float)Math.Clamp(readout.CeilingPct, 0.0, 100.0) / 100f - 1f,
            -2f);

        SetTank(_legsLabel, "Legs", _legsValueLabel, _legsFill, _shownLegsPct,
            readout.LegsStrengthPct, readout.LegsWatts, readout.LegsLimitWatts);
        SetTank(_armsLabel, "Arms", _armsValueLabel, _armsFill, _shownArmsPct,
            readout.ArmsStrengthPct, readout.ArmsWatts, readout.ArmsLimitWatts);
        SetTank(_backLabel, "Back", _backValueLabel, _backFill, _shownBackPct,
            readout.BackStrengthPct, readout.BackWatts, readout.BackLimitWatts);

        string packText = readout.PackKg > 0.5 ? $"{readout.PackKg * 2.20462262:0} lb pack" : "no pack";
        string canText = readout.Carrying ? "44 lb water can" : "free hands";
        string strainText = readout.EimdPct >= 1.0
            ? $" · strain {readout.EimdPct:0.0}%"
            : readout.CappedCount > 0
                ? $" · {readout.CappedCount} capped"
                : "";
        _loadLabel.Text = $"Load: {packText} · {canText}{strainText}";
        SetLabelColor(_loadLabel,
            readout.EimdPct >= 10.0 || readout.CappedCount > 0 ? WarnColor : TextMuted);

        // 5. Warnings / Notices
        string alarm = readout.VitalWarning.Length > 0
            ? readout.VitalWarning
            : readout.RefusalReason.Length > 0
                ? readout.RefusalReason
                : readout.OutOfFuel ? "Out of fuel — pace severely slowed" : "";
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
        if (_tooltip.Visible
            && _tooltip.ActiveSource == HoverTooltip.TooltipSource.Hud
            && _hudTooltipValues.TryGetValue(_tooltip.ActiveKey, out var fmt))
        {
            _tooltip.UpdateValue(fmt(readout));
        }
        _tooltip.FollowMouse(GetViewport().GetMousePosition(), GetViewport().GetVisibleRect().Size);
    }

    private string CanonicalStableLegsFelt(string legsFelt)
    {
        if (string.Equals(legsFelt, _lastRawLegsFelt, StringComparison.Ordinal))
            return _lastCanonicalLegsFelt;

        string result = ComputeCanonicalStableLegsFelt(legsFelt);
        _lastRawLegsFelt = legsFelt;
        _lastCanonicalLegsFelt = result;
        return result;
    }

    private static string ComputeCanonicalStableLegsFelt(string legsFelt)
    {
        if (string.IsNullOrWhiteSpace(legsFelt)) return "";

        string trimmed = legsFelt.Trim();
        if (trimmed.Contains("slow walk", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("finished", StringComparison.OrdinalIgnoreCase))
        {
            return trimmed.Contains("finished", StringComparison.OrdinalIgnoreCase)
                || trimmed.Contains("out of fuel", StringComparison.OrdinalIgnoreCase)
                ? "out of fuel and spent — slow walk"
                : "out of fuel — slow walk";
        }
        if (trimmed.StartsWith("wrecked", StringComparison.OrdinalIgnoreCase))
        {
            int lastComma = trimmed.LastIndexOf(", ", StringComparison.Ordinal);
            if (lastComma > 0 && IsBreathClause(trimmed[(lastComma + 2)..]))
                trimmed = trimmed[..lastComma];
            return CanonicalizeWrecked(trimmed);
        }

        string[] parts = trimmed.Split("; ", StringSplitOptions.RemoveEmptyEntries);
        var kept = new List<string>(parts.Length);
        for (int i = 0; i < parts.Length; i++)
        {
            string p = parts[i].Trim();
            if (!IsBreathClause(p))
                kept.Add(CanonicalizeLegClause(p));
        }
        return kept.Count > 0 ? string.Join("; ", kept) : "legs feel fresh and strong";
    }

    private static string CanonicalizeWrecked(string wrecked)
    {
        if (wrecked.Contains("strong", StringComparison.OrdinalIgnoreCase))
            return "legs wrecked — everything aches, still strong under it";
        if (wrecked.Contains("heavy", StringComparison.OrdinalIgnoreCase))
            return "legs wrecked — everything aches, legs heavy";
        if (wrecked.Contains("lead", StringComparison.OrdinalIgnoreCase))
            return "legs wrecked — everything aches, legs like lead";
        return "legs wrecked — everything aches, spent";
    }

    private static string CanonicalizeLegClause(string clause)
    {
        if (clause.Contains("fresh", StringComparison.OrdinalIgnoreCase))
            return "legs feel fresh and strong";
        if (clause.Contains("heavy", StringComparison.OrdinalIgnoreCase)
            || clause.Equals("legs tiring", StringComparison.OrdinalIgnoreCase))
            return "legs feel heavy";
        if (clause.Contains("lead", StringComparison.OrdinalIgnoreCase))
            return "legs like lead";
        if (clause.Contains("nothing left", StringComparison.OrdinalIgnoreCase)
            || clause.Contains("spent", StringComparison.OrdinalIgnoreCase))
            return "legs spent — nothing left in them";
        if (clause.Contains("dull ache", StringComparison.OrdinalIgnoreCase))
            return "dull ache in legs";
        if (clause.Contains("every step", StringComparison.OrdinalIgnoreCase))
            return "legs sore — aching with every step";
        return clause;
    }

    private static bool IsBreathClause(string clause)
    {
        return clause.StartsWith("breathing hard", StringComparison.OrdinalIgnoreCase)
            || clause.StartsWith("the breath running hard", StringComparison.OrdinalIgnoreCase)
            || clause.StartsWith("gasping", StringComparison.OrdinalIgnoreCase)
            || clause.StartsWith("breathless", StringComparison.OrdinalIgnoreCase)
            || clause.StartsWith("starved of air", StringComparison.OrdinalIgnoreCase)
            || clause.StartsWith("every breath scraping", StringComparison.OrdinalIgnoreCase);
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

    private void SetLabelColor(Label label, Color color)
    {
        if (_labelColors.TryGetValue(label, out Color prev) && prev == color)
            return;
        _labelColors[label] = color;
        label.AddThemeColorOverride("font_color", color);
    }

    private void SetTank(Label name, string group, Label value,
        ColorRect fill, double pct, double strengthPct, double watts,
        double limitWatts)
    {
        name.Text = $"{group}  {pct:0}%";
        bool overloaded = watts > limitWatts;
        if (overloaded)
        {
            value.Text = "OVERLOAD";
            SetLabelColor(value, AlarmColor);
        }
        else if (strengthPct < 95.0)
        {
            value.Text = $"str {strengthPct:0}%";
            SetLabelColor(value, strengthPct < 75.0 ? WarnColor : TextMuted);
        }
        else
        {
            value.Text = "";
        }
        SetBar(fill, pct, StaminaBarHeight);
    }

    private static double Ease(bool started, double shownPct, double simPct,
        double deltaSec)
    {
        if (!started || deltaSec <= 0.0) return simPct;
        double movedPct = shownPct + (simPct - shownPct)
            * (1.0 - Math.Exp(-deltaSec / DisplayTauSec));
        return Math.Abs(simPct - movedPct) < 0.1 ? simPct : movedPct;
    }

    private static void SetBar(ColorRect fill, double pct, float height)
    {
        float trackW = fill.GetParent<Control>()?.Size.X > 1f
            ? fill.GetParent<Control>().Size.X
            : PanelWidth - Pad * 2f;
        fill.Size = new Vector2(
            trackW * (float)Math.Clamp(pct, 0.0, 100.0) / 100f,
            height);
    }

    private static Label WrappedText(VBoxContainer parent, string text, int size, Color color)
    {
        var label = new Label
        {
            Text = text,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
        };
        label.AddThemeFontSizeOverride("font_size", size);
        label.AddThemeColorOverride("font_color", color);
        parent.AddChild(label);
        return label;
    }

    private static void Section(VBoxContainer parent, string title)
    {
        var label = new Label
        {
            Text = title,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
        };
        label.AddThemeFontSizeOverride("font_size", 10);
        label.AddThemeColorOverride("font_color", TextDim);
        parent.AddChild(label);
    }

    private (Label Name, Label Value, ColorRect Fill, ColorRect Tick) AddBarRow(
        VBoxContainer parent, string name, Color color, float barHeight, bool withTick,
        string hoverKey, Func<WorldReadout, string> liveValueFormatter)
    {
        _hudTooltipValues[hoverKey] = liveValueFormatter;

        var row = new VBoxContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        row.AddThemeConstantOverride("separation", 3);

        var pair = new HBoxContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        var label = new Label
        {
            Text = name,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
        };
        label.AddThemeFontSizeOverride("font_size", 12);
        label.AddThemeColorOverride("font_color", TextClear);
        pair.AddChild(label);

        var value = new Label
        {
            Text = "",
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        value.AddThemeFontSizeOverride("font_size", 11);
        value.AddThemeColorOverride("font_color", TextDim);
        pair.AddChild(value);
        row.AddChild(pair);

        var track = new ColorRect
        {
            CustomMinimumSize = new Vector2(0f, barHeight),
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            Color = TrackColor,
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        var fill = new ColorRect
        {
            Position = Vector2.Zero,
            Size = new Vector2(0f, barHeight),
            Color = color,
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        track.AddChild(fill);

        ColorRect tick = null!;
        if (withTick)
        {
            tick = new ColorRect
            {
                Position = new Vector2(PanelWidth - Pad * 2f, -2f),
                Size = new Vector2(2f, barHeight + 4f),
                Color = CeilingTickColor,
                MouseFilter = Control.MouseFilterEnum.Ignore,
            };
            track.AddChild(tick);
        }

        row.AddChild(track);
        parent.AddChild(WrapHoverContainer(row, hoverKey));
        return (label, value, fill, tick);
    }

    private static void Rule(VBoxContainer parent)
    {
        var spacer = new Control
        {
            CustomMinimumSize = new Vector2(0f, 1f),
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        var line = new ColorRect
        {
            AnchorRight = 1f,
            AnchorBottom = 1f,
            Color = TrackColor,
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        spacer.AddChild(line);
        parent.AddChild(spacer);
    }

    private static string FormatActivityImperial(WorldReadout readout, double creditedMph)
    {
        if (readout.IsSleeping || readout.IsResting)
            return CapitalizeFirst(readout.CurrentActivityText);
        if (readout.AskedPaceMps > 0.05)
        {
            string pack = readout.PackKg > 0.5 ? $"  ·  {readout.PackKg * 2.20462262:0} lb pack" : "";
            string carry = readout.Carrying ? "  ·  44 lb can" : "";
            return $"Walking {creditedMph:0.0} mph{pack}{carry}";
        }
        return readout.Carrying ? "Standing  ·  44 lb can" : "Standing";
    }

    private static string CapitalizeFirst(string s) =>
        s.Length > 0 ? char.ToUpperInvariant(s[0]) + s[1..] : s;

    private static readonly string[] FooterLines =
    {
        "WASD move · Click/Arrows look · 1–5 pace · Space jump",
        "P pack · C 44 lb can · E eat · Q drink · Z sleep · R rest",
        "G gear · K weather · F4 season · [ / ] ±9 °F · M map",
        "Tab/I all stats · T cruise · +/−/wheel speed · 0 pause",
        "F5 water · O LLM · V mute · F real/ambient",
        "Ctrl+S / F9 screenshot + note · Esc unlock / quit",
    };

    private static void Footer(Panel panel, Vector2 viewSize)
    {
        float y = viewSize.Y - 12f - FooterLines.Length * 15f;
        var line = new ColorRect
        {
            Position = new Vector2(Pad, y - 7f),
            Size = new Vector2(PanelWidth - Pad * 2f, 1f),
            Color = TrackColor,
        };
        panel.AddChild(line);

        foreach (string text in FooterLines)
        {
            var label = new Label
            {
                Text = text,
                Position = new Vector2(Pad, y),
                Size = new Vector2(PanelWidth - Pad * 2f, 14f),
            };
            label.AddThemeFontSizeOverride("font_size", 10);
            label.AddThemeColorOverride("font_color", TextDim);
            panel.AddChild(label);
            y += 15f;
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
            Text = "Screenshot Note  (Ctrl+S / F9)",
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
