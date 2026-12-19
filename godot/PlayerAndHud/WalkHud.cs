using System;
using System.Collections.Generic;
using Godot;
using MikeSurvival.WalkSim;

namespace MikeSurvival.Godot;

/// <summary>Live readout along the right edge plus the event feed (bottom-left)
/// and tunnel-vision edge darkening. Repainted every frame from a fresh <see cref="WorldReadout"/>.</summary>
public partial class WalkHud : CanvasLayer
{
    public const float PanelWidth = 396.0f;
    private const float Pad = 16.0f;
    private const float MajorBarHeight = 7.0f;
    private const float StaminaBarHeight = 6.0f;
    private const double DisplayTauSeconds = 0.65;
    // Matches BodyState.EvaluateVitalStatus collapse dehydration threshold (10% body weight deficit).
    private const double CollapseDehydrationPct = 10.0;

    private static readonly Color PanelColor = new(0.04f, 0.05f, 0.07f, 0.78f);
    private static readonly Color EdgeColor = new(0.72f, 0.76f, 0.80f, 0.30f);
    private static readonly Color TrackColor = new(1.0f, 1.0f, 1.0f, 0.12f);
    private static readonly Color CeilingTickColor = new(0.96f, 0.96f, 0.96f, 0.85f);
    private static readonly Color TextBright = new(0.96f, 0.97f, 0.98f);
    private static readonly Color TextClear = new(0.84f, 0.88f, 0.92f);
    private static readonly Color TextMuted = new(0.76f, 0.80f, 0.85f);
    private static readonly Color TextDim = new(0.60f, 0.65f, 0.72f);
    private static readonly Color GlycogenColor = new(0.92f, 0.78f, 0.28f);
    private static readonly Color WaterColor = new(0.32f, 0.70f, 0.94f);
    private static readonly Color LegsColor = new(0.38f, 0.78f, 0.44f);
    private static readonly Color ArmsColor = new(0.90f, 0.58f, 0.24f);
    private static readonly Color BackColor = new(0.66f, 0.48f, 0.86f);
    private static readonly Color ColdColor = new(0.45f, 0.78f, 0.98f);
    private static readonly Color WarnColor = new(0.96f, 0.72f, 0.24f);
    private static readonly Color AlarmColor = new(0.96f, 0.36f, 0.32f);

    private StyleBoxFlat _hoverNormalStyle = null!;
    private StyleBoxFlat _hoverActiveStyle = null!;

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

    private Label _legsLabel = null!;
    private Label _legsValueLabel = null!;
    private ColorRect _legsFill = null!;
    private ColorRect _legsCeilingTick = null!;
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
    private bool _tunnelVisible;

    private HoverTooltip _tooltip = null!;
    private StatsInspector _inspector = null!;
    private Button _statsButton = null!;
    private readonly Dictionary<string, Func<WorldReadout, string>> _hudTooltipValues = new();
    private readonly Dictionary<Label, Color> _labelColors = new();
    private readonly List<string> _feltParts = new(7);
    private WorldReadout? _lastReadout;

    private bool _displayStarted;
    private double _shownGlycogenPct;
    private double _shownWaterPct;
    private double _shownLegsPct;
    private double _shownArmsPct;
    private double _shownBackPct;

    public bool InspectorOpen => _inspector != null && _inspector.Visible;
    public float ActivePanelWidthPx => Visible ? PanelWidth : 0.0f;
    public event Action<bool>? InspectorToggled;

    public void ToggleInspector() => SetInspectorOpen(!InspectorOpen);

    public void SetInspectorOpen(bool open)
    {
        if (_inspector == null || _inspector.Visible == open)
            return;
        if (open)
            _inspector.Open();
        else
            _inspector.Close();
        _statsButton.Text = open ? "Hide Stats (Tab)" : "All Stats (Tab)";
        InspectorToggled?.Invoke(open);
    }

    public void Initialize(Vector2 viewSize)
    {
        _hoverNormalStyle = new StyleBoxFlat { BgColor = new Color(0.0f, 0.0f, 0.0f, 0.0f) };
        _hoverActiveStyle = new StyleBoxFlat
        {
            BgColor = new Color(1.0f, 1.0f, 1.0f, 0.06f),
            ExpandMarginLeft = 6.0f,
            ExpandMarginRight = 6.0f,
            ExpandMarginTop = 2.0f,
            ExpandMarginBottom = 2.0f,
            CornerRadiusTopLeft = 3,
            CornerRadiusTopRight = 3,
            CornerRadiusBottomLeft = 3,
            CornerRadiusBottomRight = 3,
        };

        BuildTunnelOverlay(viewSize);
        BuildEventFeed(viewSize);

        float panelX = viewSize.X - PanelWidth;
        var panel = new Panel
        {
            Position = new Vector2(panelX, 0.0f),
            Size = new Vector2(PanelWidth, viewSize.Y),
        };
        panel.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = PanelColor,
            BorderColor = EdgeColor,
            BorderWidthLeft = 1,
        });
        AddChild(panel);

        // 1. Header: Date & Clock + All Stats button
        _clockLabel = new Label
        {
            Text = "",
            Position = new Vector2(Pad, 12.0f),
            Size = new Vector2(PanelWidth - Pad * 2.0f - 114.0f, 28.0f),
        };
        _clockLabel.AddThemeFontSizeOverride("font_size", 21);
        _clockLabel.AddThemeColorOverride("font_color", TextBright);
        panel.AddChild(_clockLabel);

        _statsButton = new Button
        {
            Text = "All Stats (Tab)",
            Position = new Vector2(PanelWidth - Pad - 108.0f, 14.0f),
            Size = new Vector2(108.0f, 24.0f),
            FocusMode = Control.FocusModeEnum.None,
        };
        _statsButton.AddThemeFontSizeOverride("font_size", 11);
        _statsButton.Pressed += ToggleInspector;
        panel.AddChild(_statsButton);

        float footerHeight = FooterLines.Length * 15.0f + 18.0f;
        var stack = new VBoxContainer
        {
            Position = new Vector2(Pad, 46.0f),
            Size = new Vector2(PanelWidth - Pad * 2.0f, viewSize.Y - 46.0f - footerHeight - 8.0f),
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        stack.AddThemeConstantOverride("separation", 5);
        panel.AddChild(stack);

        // 2. ENVIRONMENT
        Rule(stack);
        Section(stack, "ENVIRONMENT");
        _tempWeatherLabel = AddHoverWrappedText(stack, "", 17, TextBright, "air",
            r => DisplayUnits.Inv($"{DisplayUnits.CelsiusToFahrenheit(r.AmbientTempC):0.0} °F · humidity {r.RelativeHumidityPct:0}% · sun {r.SolarRadiationWPerM2:0} W/m²"));

        _windLabel = AddHoverWrappedText(stack, "", 14, TextBright, "wind",
            r => r.LocalWindCompassFrom.Length > 0
                ? DisplayUnits.Inv($"{DisplayUnits.MpsToMph(r.WindSpeedMps):0.0} mph {r.LocalWindCompassFrom} · {r.LocalWindCharacterText} · {r.MicroShelterTag}")
                : DisplayUnits.Inv($"{DisplayUnits.MpsToMph(r.WindSpeedMps):0.0} mph"));

        _placeLabel = WrappedText(stack, "", 12, TextClear);

        // 3. SURVIVOR & FEEL
        Rule(stack);
        Section(stack, "SURVIVOR & FEEL");
        _activityLabel = WrappedText(stack, "", 13, TextBright);
        _feltLabel = WrappedText(stack, "", 13, TextBright);

        // 4. VITALS
        Rule(stack);
        Section(stack, "VITALS");
        _thermalGearLabel = AddHoverWrappedText(stack, "", 12, TextBright, "core",
            r => DisplayUnits.Inv($"core {DisplayUnits.CelsiusToFahrenheit(r.CoreTempC):0.0} °F · skin {DisplayUnits.CelsiusToFahrenheit(r.SkinTempC):0.0} °F · {r.ClothingEffectiveClo:0.00}/{r.ClothingDryClo:0.00} clo"));

        _cardioLabel = AddHoverWrappedText(stack, "", 12, TextBright, "hr",
            r => DisplayUnits.Inv($"{r.HeartRateBpm:0} bpm · {r.BreathingRateBreathsPerMin:0} /min · max {r.MaxAerobicPowerWatts:0} W"));

        (_waterLabel, _waterValueLabel, _waterFill, _) = AddBarRow(stack, "Hydration", WaterColor, MajorBarHeight, withTick: false, "dehy",
            r => DisplayUnits.Inv($"-{r.DehydrationPct:0.0}% body wt · water {DisplayUnits.LitersToQuarts(r.TotalBodyWaterLiters):0.0} qt · sodium {r.BloodSodiumMmolPerLiter:0.0} mmol/L"));

        (_glycogenLabel, _glycogenValueLabel, _glycogenFill, _) = AddBarRow(stack, "Energy", GlycogenColor, MajorBarHeight, withTick: false, "glycogen",
            r => DisplayUnits.Inv($"muscle {r.MuscleGlycogenPct:0.0}% · liver {r.LiverGlycogenPct:0}%"));

        // Attach legs reserve refill cap marker to the Legs bar (where the cap applies).
        (_legsLabel, _legsValueLabel, _legsFill, ColorRect? legsTick) = AddBarRow(stack, "Legs", LegsColor, StaminaBarHeight, withTick: true, "legs",
            r => DisplayUnits.Inv($"reserve {r.LegsReservePct:0.0}% (cap {r.LegsReserveCapPct:0.0}%) · strength {r.LegsStrengthPct:0}% · {r.LegsEffortWatts:0}/{r.LegsLimitWatts:0} W"));
        _legsCeilingTick = legsTick!;

        (_armsLabel, _armsValueLabel, _armsFill, _) = AddBarRow(stack, "Arms", ArmsColor, StaminaBarHeight, withTick: false, "arms",
            r => DisplayUnits.Inv($"reserve {r.ArmsReservePct:0.0}% · strength {r.ArmsStrengthPct:0}% · {r.ArmsEffortWatts:0}/{r.ArmsLimitWatts:0} W"));

        (_backLabel, _backValueLabel, _backFill, _) = AddBarRow(stack, "Back", BackColor, StaminaBarHeight, withTick: false, "back",
            r => DisplayUnits.Inv($"reserve {r.BackReservePct:0.0}% · strength {r.BackStrengthPct:0}% · {r.BackEffortWatts:0}/{r.BackLimitWatts:0} W"));

        _loadLabel = AddHoverWrappedText(stack, "", 12, TextMuted, "load",
            r => DisplayUnits.Inv($"{DisplayUnits.KgToPounds(r.PackKg):0} lb pack · {(r.IsCarryingInHands ? "44 lb water can" : "free hands")} · damage {r.MuscleDamagePct:0.0}% · max 1-hand {DisplayUnits.KgToPounds(r.HeaviestOneHandCarryKg):0} lb"));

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
    }

    public void Update(WorldReadout readout, double timeScale, bool paused,
        bool cruise, string weatherName, string notice,
        double deltaSeconds, string dateLabel = "", string surfaceOverride = "")
    {
        _lastReadout = readout;
        double waterPct = Math.Clamp(100.0 - (readout.DehydrationPct / CollapseDehydrationPct) * 100.0, 0.0, 100.0);
        if (!_displayStarted)
        {
            _displayStarted = true;
            _shownGlycogenPct = readout.MuscleGlycogenPct;
            _shownWaterPct = waterPct;
            _shownLegsPct = readout.LegsReservePct;
            _shownArmsPct = readout.ArmsReservePct;
            _shownBackPct = readout.BackReservePct;
        }

        UpdateTunnelOverlay(readout.TunnelVisionPct / 100.0);

        // 1. Header
        string dateClock = dateLabel.Length > 0 ? dateLabel : DisplayUnits.Inv($"Day {readout.DayNumber} · {readout.ClockTime}");
        string speedTag = paused ? "PAUSED" : DisplayUnits.Inv($"×{timeScale:0.##}");
        _clockLabel.Text = $"{dateClock}  [{speedTag}]";

        // 2. ENVIRONMENT
        int airFRounded = (int)Math.Round(DisplayUnits.CelsiusToFahrenheit(readout.AmbientTempC));
        string cleanWeather = weatherName.Replace(" · ", "  ·  ");
        _tempWeatherLabel.Text = DisplayUnits.Inv($"{airFRounded} °F  ·  {cleanWeather}");
        SetLabelColor(_tempWeatherLabel,
            airFRounded <= 32 ? ColdColor
            : airFRounded >= 85 ? WarnColor
            : TextBright);

        double windMph = DisplayUnits.MpsToMph(readout.WindSpeedMps);
        string shelterTag = readout.MicroShelterTag;
        if (shelterTag == "open" && readout.LocalWindCharacterText.Length > 0)
            shelterTag = readout.LocalWindCharacterText;
        else if (shelterTag.Length == 0)
            shelterTag = readout.LocalWindCharacterText;

        string windDetail = readout.LocalWindCompassFrom.Length > 0
            ? (shelterTag.Length > 0
                ? DisplayUnits.Inv($"{windMph:0.0} mph {readout.LocalWindCompassFrom}  ·  {shelterTag}")
                : DisplayUnits.Inv($"{windMph:0.0} mph {readout.LocalWindCompassFrom}"))
            : DisplayUnits.Inv($"{windMph:0.0} mph");
        _windLabel.Text = $"Wind  {windDetail}";

        double elevFt = DisplayUnits.MetersToFeet(readout.ElevationAslMeters);
        string odomText = DisplayUnits.FormatOdometer(readout.OdometerMeters);
        string displaySurface = surfaceOverride.Length > 0 ? surfaceOverride : readout.SurfaceName;
        string aspectPart = readout.AspectText.Length > 0 ? $"{readout.AspectText} " : "";
        _placeLabel.Text = DisplayUnits.Inv($"{elevFt:N0} ft elev  ·  {readout.LiveGradePct:+0;-0;0}% {aspectPart}{displaySurface}  ·  walked {odomText}");

        // 3. SURVIVOR & FEEL
        double askedMph = DisplayUnits.MpsToMph(readout.RequestedSpeedMps);
        double creditedMph = DisplayUnits.MpsToMph(readout.CreditedSpeedMps);
        bool paceCapped = askedMph > 0.15 && creditedMph < askedMph - 0.10;
        string activityText = FormatActivityImperial(readout, creditedMph);
        if (cruise && !readout.IsSleeping && !readout.IsResting)
            activityText += "  ·  cruise";
        _activityLabel.Text = activityText;
        SetLabelColor(_activityLabel, paceCapped ? WarnColor : TextBright);

        // WorldReadout provides deterministic, breath-free limb prose directly.
        _feltParts.Clear();
        if (readout.LegsFelt.Length > 0) _feltParts.Add(CapitalizeFirst(readout.LegsFelt));
        if (readout.ThermalFelt.Length > 0) _feltParts.Add(readout.ThermalFelt);
        if (readout.HydrationFelt.Length > 0) _feltParts.Add(readout.HydrationFelt);
        if (readout.HungerText.Length > 0) _feltParts.Add(readout.HungerText);
        if (readout.CardioFelt.Length > 0) _feltParts.Add(readout.CardioFelt);
        if (readout.ArmsFelt.Length > 0 && !readout.ArmsFelt.Contains("fresh", StringComparison.Ordinal))
            _feltParts.Add(readout.ArmsFelt);
        if (readout.BackFelt.Length > 0 && !readout.BackFelt.Contains("fresh", StringComparison.Ordinal))
            _feltParts.Add(readout.BackFelt);
        _feltLabel.Text = string.Join("; ", _feltParts);

        // 4. VITALS
        double coreF = DisplayUnits.CelsiusToFahrenheit(readout.CoreTempC);
        string gearWet = readout.ClothingWetnessPct > 2.0
            ? DisplayUnits.Inv($"wet {readout.ClothingWetnessPct:0}%") : "dry";
        string thermActive = readout.ShiveringWatts > 10.0
            ? "  ·  shivering"
            : readout.SweatRateLPerHour > 0.05
                ? "  ·  sweating"
                : "";
        _thermalGearLabel.Text = DisplayUnits.Inv($"Core {coreF:0.0} °F  ·  Gear {readout.ClothingDryClo:0.00} clo ({gearWet}){thermActive}");
        SetLabelColor(_thermalGearLabel,
            coreF <= 96.0 ? ColdColor
            : coreF >= 101.0 ? AlarmColor
            : TextBright);

        string visionTag = readout.TunnelVisionPct > 8.0
            ? DisplayUnits.Inv($"  ·  tunnel {readout.TunnelVisionPct:0}%") : "";
        _cardioLabel.Text = DisplayUnits.Inv($"Pulse {readout.HeartRateBpm:0} bpm  ·  Breath {readout.BreathingRateBreathsPerMin:0} /min{visionTag}");
        SetLabelColor(_cardioLabel,
            readout.HeartRateBpm >= 165.0 || readout.TunnelVisionPct >= 35.0 ? AlarmColor
            : readout.HeartRateBpm >= 135.0 ? WarnColor : TextBright);

        _shownWaterPct = Ease(_shownWaterPct, waterPct, deltaSeconds);
        _shownGlycogenPct = Ease(_shownGlycogenPct, readout.MuscleGlycogenPct, deltaSeconds);
        _shownLegsPct = Ease(_shownLegsPct, readout.LegsReservePct, deltaSeconds);
        _shownArmsPct = Ease(_shownArmsPct, readout.ArmsReservePct, deltaSeconds);
        _shownBackPct = Ease(_shownBackPct, readout.BackReservePct, deltaSeconds);

        double gutFlOz = DisplayUnits.LitersToFluidOunces(readout.StomachWaterLiters);
        bool abnormalNa = readout.BloodSodiumMmolPerLiter <= 132.0 || readout.BloodSodiumMmolPerLiter >= 147.0;
        _waterLabel.Text = DisplayUnits.Inv($"Hydration  {waterPct:0}%");
        if (abnormalNa)
        {
            _waterValueLabel.Text = DisplayUnits.Inv($"sodium {readout.BloodSodiumMmolPerLiter:0.#} mmol/L");
            SetLabelColor(_waterValueLabel, AlarmColor);
        }
        else if (gutFlOz > 0.7)
        {
            _waterValueLabel.Text = DisplayUnits.Inv($"stomach {gutFlOz:0} fl oz");
            SetLabelColor(_waterValueLabel, TextMuted);
        }
        else
        {
            _waterValueLabel.Text = "";
        }
        _waterFill.Color = readout.DehydrationPct >= 5.0 ? AlarmColor
            : readout.DehydrationPct >= 2.5 ? WarnColor : WaterColor;
        SetBar(_waterFill, _shownWaterPct, MajorBarHeight);

        _glycogenLabel.Text = DisplayUnits.Inv($"Energy  {readout.MuscleGlycogenPct:0.0}%");
        _glycogenValueLabel.Text = readout.StomachFoodKcal > 1.0
            ? DisplayUnits.Inv($"stomach {readout.StomachFoodKcal:0} kcal") : "stomach empty";
        SetLabelColor(_glycogenValueLabel,
            readout.StomachFoodKcal > 1.0 ? TextMuted : TextDim);
        SetBar(_glycogenFill, _shownGlycogenPct, MajorBarHeight);

        SetTank(_legsLabel, "Legs", _legsValueLabel, _legsFill, _shownLegsPct,
            readout.LegsStrengthPct, readout.LegsEffortWatts, readout.LegsLimitWatts);
        float tickTrackW = _legsCeilingTick.GetParent<Control>() is { Size.X: > 1.0f } tickParent
            ? tickParent.Size.X
            : PanelWidth - Pad * 2.0f;
        _legsCeilingTick.Position = new Vector2(
            tickTrackW * (float)Math.Clamp(readout.LegsReserveCapPct, 0.0, 100.0) / 100.0f - 1.0f,
            -2.0f);

        SetTank(_armsLabel, "Arms", _armsValueLabel, _armsFill, _shownArmsPct,
            readout.ArmsStrengthPct, readout.ArmsEffortWatts, readout.ArmsLimitWatts);
        SetTank(_backLabel, "Back", _backValueLabel, _backFill, _shownBackPct,
            readout.BackStrengthPct, readout.BackEffortWatts, readout.BackLimitWatts);

        string packText = readout.PackKg > 0.5 ? DisplayUnits.Inv($"{DisplayUnits.KgToPounds(readout.PackKg):0} lb pack") : "no pack";
        string canText = readout.IsCarryingInHands ? "44 lb water can" : "free hands";
        string strainText = readout.MuscleDamagePct >= 1.0
            ? DisplayUnits.Inv($" · damage {readout.MuscleDamagePct:0.0}%")
            : readout.ExhaustedMuscleGroupCount > 0
                ? DisplayUnits.Inv($" · {readout.ExhaustedMuscleGroupCount} exhausted")
                : "";
        _loadLabel.Text = $"Load: {packText} · {canText}{strainText}";
        SetLabelColor(_loadLabel,
            readout.MuscleDamagePct >= 10.0 || readout.ExhaustedMuscleGroupCount > 0 ? WarnColor : TextMuted);

        // 5. Warnings / Notices
        string alarm = readout.VitalWarning.Length > 0
            ? readout.VitalWarning
            : readout.RefusalReason.Length > 0
                ? readout.RefusalReason
                : readout.IsOutOfFuel ? "Out of fuel — pace severely slowed" : "";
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

    private Label AddHoverWrappedText(VBoxContainer parent, string text, int size, Color color,
        string hoverKey, Func<WorldReadout, string> liveValueFormatter)
    {
        _hudTooltipValues[hoverKey] = liveValueFormatter;
        var label = CreateWrappedLabel(text, size, color);
        parent.AddChild(WrapHoverContainer(label, hoverKey));
        return label;
    }

    private PanelContainer WrapHoverContainer(Control content, string key)
    {
        var box = new PanelContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            MouseFilter = Control.MouseFilterEnum.Stop,
        };
        box.AddThemeStyleboxOverride("panel", _hoverNormalStyle);
        box.AddChild(content);

        box.MouseEntered += () =>
        {
            box.AddThemeStyleboxOverride("panel", _hoverActiveStyle);
            string val = (_lastReadout is not null && _hudTooltipValues.TryGetValue(key, out var fmt))
                ? fmt(_lastReadout)
                : "";
            _tooltip.ShowFor(key, val, HoverTooltip.TooltipSource.Hud);
        };
        box.MouseExited += () =>
        {
            box.AddThemeStyleboxOverride("panel", _hoverNormalStyle);
            _tooltip.Clear(key, HoverTooltip.TooltipSource.Hud);
        };
        return box;
    }

    private void BuildTunnelOverlay(Vector2 viewSize)
    {
        float sceneW = viewSize.X - PanelWidth;
        _tunnelTop = MakeTunnelEdge(new Vector2(0.0f, 0.0f), new Vector2(sceneW, 0.0f));
        _tunnelBottom = MakeTunnelEdge(new Vector2(0.0f, viewSize.Y), new Vector2(sceneW, 0.0f));
        _tunnelLeft = MakeTunnelEdge(new Vector2(0.0f, 0.0f), new Vector2(0.0f, viewSize.Y));
        _tunnelRight = MakeTunnelEdge(new Vector2(sceneW, 0.0f), new Vector2(0.0f, viewSize.Y));
        _tunnelVisible = false;
    }

    private ColorRect MakeTunnelEdge(Vector2 pos, Vector2 size)
    {
        var rect = new ColorRect
        {
            Position = pos,
            Size = size,
            Color = new Color(0.02f, 0.02f, 0.03f, 0.0f),
            MouseFilter = Control.MouseFilterEnum.Ignore,
            Visible = false,
        };
        AddChild(rect);
        return rect;
    }

    private void UpdateTunnelOverlay(double tunnelFrac)
    {
        float f = (float)Math.Clamp(tunnelFrac, 0.0, 1.0);
        if (f <= 0.001f)
        {
            if (!_tunnelVisible)
                return;
            _tunnelTop.Visible = false;
            _tunnelBottom.Visible = false;
            _tunnelLeft.Visible = false;
            _tunnelRight.Visible = false;
            _tunnelVisible = false;
            return;
        }

        if (!_tunnelVisible)
        {
            _tunnelTop.Visible = true;
            _tunnelBottom.Visible = true;
            _tunnelLeft.Visible = true;
            _tunnelRight.Visible = true;
            _tunnelVisible = true;
        }

        Vector2 viewSize = GetViewport().GetVisibleRect().Size;
        float sceneW = viewSize.X - PanelWidth;
        float edgeH = f * viewSize.Y * 0.24f;
        float edgeW = f * sceneW * 0.20f;
        var tint = new Color(0.02f, 0.02f, 0.03f, f * 0.72f);

        _tunnelTop.Size = new Vector2(sceneW, edgeH);
        _tunnelTop.Color = tint;
        _tunnelBottom.Position = new Vector2(0.0f, viewSize.Y - edgeH);
        _tunnelBottom.Size = new Vector2(sceneW, edgeH);
        _tunnelBottom.Color = tint;
        _tunnelLeft.Size = new Vector2(edgeW, viewSize.Y);
        _tunnelLeft.Color = tint;
        _tunnelRight.Position = new Vector2(sceneW - edgeW, 0.0f);
        _tunnelRight.Size = new Vector2(edgeW, viewSize.Y);
        _tunnelRight.Color = tint;
    }

    private void BuildEventFeed(Vector2 viewSize)
    {
        const float w = 440.0f;
        const float h = 104.0f;
        _eventPanel = new Panel
        {
            Position = new Vector2(20.0f, viewSize.Y - h - 20.0f),
            Size = new Vector2(w, h),
            Visible = false,
        };
        _eventPanel.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = new Color(0.04f, 0.05f, 0.07f, 0.56f),
            BorderColor = EdgeColor,
            BorderWidthLeft = 1,
            BorderWidthTop = 1,
            BorderWidthRight = 1,
            BorderWidthBottom = 1,
        });
        AddChild(_eventPanel);

        _eventLabel = new Label
        {
            Position = new Vector2(10.0f, 8.0f),
            Size = new Vector2(w - 20.0f, h - 16.0f),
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
        ColorRect fill, double pct, double strengthPct, double watts, double limitWatts)
    {
        name.Text = DisplayUnits.Inv($"{group}  {pct:0}%");
        if (watts > limitWatts)
        {
            value.Text = "OVERLOAD";
            SetLabelColor(value, AlarmColor);
        }
        else if (strengthPct < 95.0)
        {
            value.Text = DisplayUnits.Inv($"strength {strengthPct:0}%");
            SetLabelColor(value, strengthPct < 75.0 ? WarnColor : TextMuted);
        }
        else
        {
            value.Text = "";
        }
        SetBar(fill, pct, StaminaBarHeight);
    }

    private static double Ease(double shownPct, double simPct, double deltaSeconds)
    {
        if (deltaSeconds <= 0.0) return simPct;
        double movedPct = shownPct + (simPct - shownPct)
            * (1.0 - Math.Exp(-deltaSeconds / DisplayTauSeconds));
        return Math.Abs(simPct - movedPct) < 0.1 ? simPct : movedPct;
    }

    private static void SetBar(ColorRect fill, double pct, float height)
    {
        float trackW = fill.GetParent<Control>() is { Size.X: > 1.0f } parent
            ? parent.Size.X
            : PanelWidth - Pad * 2.0f;
        fill.Size = new Vector2(
            trackW * (float)Math.Clamp(pct, 0.0, 100.0) / 100.0f,
            height);
    }

    private static Label CreateWrappedLabel(string text, int size, Color color)
    {
        var label = new Label
        {
            Text = text,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
        };
        label.AddThemeFontSizeOverride("font_size", size);
        label.AddThemeColorOverride("font_color", color);
        return label;
    }

    private static Label WrappedText(VBoxContainer parent, string text, int size, Color color)
    {
        Label label = CreateWrappedLabel(text, size, color);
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

    private (Label Name, Label Value, ColorRect Fill, ColorRect? Tick) AddBarRow(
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
            CustomMinimumSize = new Vector2(0.0f, barHeight),
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            Color = TrackColor,
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        var fill = new ColorRect
        {
            Position = Vector2.Zero,
            Size = new Vector2(0.0f, barHeight),
            Color = color,
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        track.AddChild(fill);

        ColorRect? tick = null;
        if (withTick)
        {
            tick = new ColorRect
            {
                Position = new Vector2(PanelWidth - Pad * 2.0f, -2.0f),
                Size = new Vector2(2.0f, barHeight + 4.0f),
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
            CustomMinimumSize = new Vector2(0.0f, 1.0f),
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        var line = new ColorRect
        {
            AnchorRight = 1.0f,
            AnchorBottom = 1.0f,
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
        if (readout.RequestedSpeedMps > 0.05)
        {
            string pack = readout.PackKg > 0.5 ? DisplayUnits.Inv($"  ·  {DisplayUnits.KgToPounds(readout.PackKg):0} lb pack") : "";
            string carry = readout.IsCarryingInHands ? "  ·  44 lb can" : "";
            return DisplayUnits.Inv($"Walking {creditedMph:0.0} mph{pack}{carry}");
        }
        return readout.IsCarryingInHands ? "Standing  ·  44 lb can" : "Standing";
    }

    private static string CapitalizeFirst(string s) =>
        s.Length > 0 ? char.ToUpperInvariant(s[0]) + s[1..] : s;

    private static readonly string[] FooterLines =
    {
        "WASD move · Click/Arrows look · 1–5 pace · Space jump",
        "P pack · C 44 lb can · E eat · Q drink · Z sleep · R rest",
        "G gear · K weather · F4 season · [ / ] ±9 °F · M map",
        "Tab/I all stats · T cruise · +/−/wheel speed · 0 pause",
        "F5 water · V mute · F real/unlimited",
        "Ctrl+S / F9 screenshot + note · Esc menu",
    };

    private static void Footer(Panel panel, Vector2 viewSize)
    {
        float y = viewSize.Y - 12.0f - FooterLines.Length * 15.0f;
        panel.AddChild(new ColorRect
        {
            Position = new Vector2(Pad, y - 7.0f),
            Size = new Vector2(PanelWidth - Pad * 2.0f, 1.0f),
            Color = TrackColor,
        });

        foreach (string text in FooterLines)
        {
            var label = new Label
            {
                Text = text,
                Position = new Vector2(Pad, y),
                Size = new Vector2(PanelWidth - Pad * 2.0f, 14.0f),
            };
            label.AddThemeFontSizeOverride("font_size", 10);
            label.AddThemeColorOverride("font_color", TextDim);
            panel.AddChild(label);
            y += 15.0f;
        }
    }
}
