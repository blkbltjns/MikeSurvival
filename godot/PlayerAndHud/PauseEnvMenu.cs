using System;
using System.Collections.Generic;
using Godot;
using MikeSurvival.Model;

namespace MikeSurvival.Godot;

/// <summary>Named environment-apply payload emitted by <see cref="PauseEnvMenu"/> when Apply is clicked.</summary>
public readonly record struct EnvApplyRequest(
    int? MonthIndex,
    double? HourOfDay,
    RockiesWeatherOverride? WeatherOverride);

/// <summary>
/// Plain C# UI controller for the Esc pause / environment and view-distance overlay.
/// Intentionally not a <see cref="Node"/> subclass so Godot's C# source generator never binds a script path to it.
/// </summary>
public sealed class PauseEnvMenu
{
    public enum LodKind
    {
        RealTrees = 0,
        Boulders = 1,
        SmallRocks = 2,
        PlantsGrass = 3,
        WaterFx = 4,
    }

    private readonly record struct LodSliderSpec(
        LodKind Kind,
        string DisplayName,
        (float Meters, string Label)[] Steps,
        int DefaultIndex);

    private sealed class LodSliderState
    {
        public required LodSliderSpec Spec;
        public int Index;
        public Label? Label;
        public HSlider? Slider;
        public bool Dragging;
        public string LastLabelText = "";
    }

    private const double MaxTimeSliderHour = 23.99;

    private static readonly (float Meters, string Label)[] RealTreesSteps =
    {
        (162.0f, "531 ft"),
        (324.0f, "1,063 ft"),
        (486.0f, "0.30 mi"),
        (972.0f, "0.60 mi"),
        (1458.0f, "0.91 mi"),
        (float.PositiveInfinity, "Infinite"),
    };

    private static readonly (float Meters, string Label)[] BouldersSteps =
    {
        (162.0f, "531 ft"),
        (486.0f, "0.30 mi"),
        (1458.0f, "0.91 mi"),
        (4374.0f, "2.72 mi"),
        (float.PositiveInfinity, "Infinite"),
    };

    private static readonly (float Meters, string Label)[] DetailSteps =
    {
        (0.0f, "Off"),
        (6.0f, "20 ft"),
        (18.0f, "59 ft"),
        (54.0f, "177 ft"),
        (162.0f, "531 ft"),
        (486.0f, "0.30 mi"),
        (float.PositiveInfinity, "Infinite"),
    };

    private static readonly LodSliderSpec[] LodSpecs =
    {
        new(LodKind.RealTrees, "Real Trees", RealTreesSteps, DefaultIndex: 1),
        new(LodKind.Boulders, "Boulders & Outcrops", BouldersSteps, DefaultIndex: 3),
        new(LodKind.SmallRocks, "Small Rocks", DetailSteps, DefaultIndex: 4),
        new(LodKind.PlantsGrass, "Plants & Grass", DetailSteps, DefaultIndex: 3),
        new(LodKind.WaterFx, "Water Effects", DetailSteps, DefaultIndex: 4),
    };

    private readonly LodSliderState[] _lodSliders;

    private CanvasLayer? _canvas;
    private ColorRect? _pauseBackdrop;
    private PanelContainer? _envControlPanel;
    private Label? _envMonthLabel;
    private HSlider? _envMonthSlider;
    private Label? _envTimeLabel;
    private HSlider? _envTimeSlider;
    private Label? _envWeatherLabel;
    private HSlider? _envWeatherSlider;
    private Label? _envStatusLabel;
    private Button? _envApplyButton;
    private Button? _envResumeButton;
    private Button? _envExitButton;

    private bool _pauseMenuOpen;
    private bool _syncingEnvSliders;
    private int _stagedMonthIndex;
    private double _stagedHour;
    private RockiesWeatherOverride _stagedWeatherOverride;
    private bool _hasStagedMonthChange;
    private bool _hasStagedTimeChange;
    private bool _hasStagedWeatherChange;

    private bool _envMonthDragging;
    private bool _envTimeDragging;
    private bool _envWeatherDragging;

    private string _lastMonthText = "";
    private string _lastTimeText = "";
    private string _lastWeatherText = "";
    private string _lastStatusText = "";
    private Color _lastStatusColor = new(0.96f, 0.82f, 0.44f);

    private IReadOnlyList<(RockiesWeatherOverride Override, string Label)> _weatherPresets = Array.Empty<(RockiesWeatherOverride, string)>();
    private IReadOnlyList<string> _monthNames = Array.Empty<string>();
    private Func<(float DayOfYear, double HourOfDay, RockiesWeatherOverride Override)?>? _getWorldWeatherState;
    private Action<EnvApplyRequest>? _onApply;
    private Action<LodKind, float>? _onLodChanged;
    private Action? _onResume;
    private Action? _onQuit;

    public PauseEnvMenu()
    {
        _lodSliders = new LodSliderState[LodSpecs.Length];
        for (int i = 0; i < LodSpecs.Length; i++)
        {
            _lodSliders[i] = new LodSliderState
            {
                Spec = LodSpecs[i],
                Index = LodSpecs[i].DefaultIndex,
            };
        }
    }

    public bool IsOpen => _pauseMenuOpen;
    public bool IsPanelVisible => _pauseBackdrop != null && _pauseBackdrop.Visible;

    public float RealTreesLodMeters => GetLodMeters(LodKind.RealTrees);
    public float BouldersLodMeters => GetLodMeters(LodKind.Boulders);
    public float SmallRocksLodMeters => GetLodMeters(LodKind.SmallRocks);
    public float PlantsGrassLodMeters => GetLodMeters(LodKind.PlantsGrass);
    public float WaterFxLodMeters => GetLodMeters(LodKind.WaterFx);

    private float GetLodMeters(LodKind kind)
    {
        LodSliderState s = _lodSliders[(int)kind];
        return s.Spec.Steps[s.Index].Meters;
    }

    public void BuildEnvControlPanel(
        Node host,
        IReadOnlyList<(RockiesWeatherOverride Override, string Label)> weatherPresets,
        IReadOnlyList<string> monthNames,
        Func<(float DayOfYear, double HourOfDay, RockiesWeatherOverride Override)?> getWorldWeatherState,
        Action<EnvApplyRequest> onApply,
        Action<LodKind, float> onLodChanged,
        Action onResume,
        Action onQuit)
    {
        _weatherPresets = weatherPresets;
        _monthNames = monthNames;
        _getWorldWeatherState = getWorldWeatherState;
        _onApply = onApply;
        _onLodChanged = onLodChanged;
        _onResume = onResume;
        _onQuit = onQuit;

        _canvas = new CanvasLayer { Layer = 15 };
        host.AddChild(_canvas);

        _pauseBackdrop = new ColorRect
        {
            Color = new Color(0.02f, 0.03f, 0.05f, 0.54f),
            MouseFilter = Control.MouseFilterEnum.Stop,
            Visible = false,
        };
        _pauseBackdrop.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        _canvas.AddChild(_pauseBackdrop);

        var center = new CenterContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        center.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        _pauseBackdrop.AddChild(center);

        _envControlPanel = new PanelContainer
        {
            CustomMinimumSize = new Vector2(360.0f, 0.0f),
            MouseFilter = Control.MouseFilterEnum.Stop,
            Visible = true,
        };
        _envControlPanel.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = new Color(0.05f, 0.06f, 0.09f, 0.94f),
            BorderColor = new Color(0.70f, 0.76f, 0.84f, 0.38f),
            BorderWidthLeft = 1,
            BorderWidthTop = 1,
            BorderWidthRight = 1,
            BorderWidthBottom = 1,
            CornerRadiusTopLeft = 8,
            CornerRadiusTopRight = 8,
            CornerRadiusBottomLeft = 8,
            CornerRadiusBottomRight = 8,
            ContentMarginLeft = 20.0f,
            ContentMarginRight = 20.0f,
            ContentMarginTop = 16.0f,
            ContentMarginBottom = 16.0f,
        });
        center.AddChild(_envControlPanel);

        var root = new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Stop };
        root.AddThemeConstantOverride("separation", 8);
        _envControlPanel.AddChild(root);

        var header = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        var title = new Label
        {
            Text = "Paused",
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        title.AddThemeFontSizeOverride("font_size", 18);
        title.AddThemeColorOverride("font_color", new Color(0.95f, 0.97f, 1.0f));
        header.AddChild(title);

        var hint = new Label
        {
            Text = "Esc to resume",
            VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        hint.AddThemeFontSizeOverride("font_size", 11);
        hint.AddThemeColorOverride("font_color", new Color(0.62f, 0.68f, 0.76f));
        header.AddChild(hint);
        root.AddChild(header);

        root.AddChild(new HSeparator { MouseFilter = Control.MouseFilterEnum.Ignore });
        AddSectionHeading(root, "Environment");

        (_envMonthLabel, _envMonthSlider) = CreateEnvSliderRow(root, 1.0, 12.0, 1.0, rounded: true);
        _envMonthSlider.DragStarted += () => _envMonthDragging = true;
        _envMonthSlider.ValueChanged += OnEnvMonthSliderChanged;
        _envMonthSlider.DragEnded += _ => { _envMonthDragging = false; _envMonthSlider?.ReleaseFocus(); };

        (_envTimeLabel, _envTimeSlider) = CreateEnvSliderRow(root, 0.0, MaxTimeSliderHour, 0.05, rounded: false);
        _envTimeSlider.DragStarted += () => _envTimeDragging = true;
        _envTimeSlider.ValueChanged += OnEnvTimeSliderChanged;
        _envTimeSlider.DragEnded += _ => { _envTimeDragging = false; _envTimeSlider?.ReleaseFocus(); };

        (_envWeatherLabel, _envWeatherSlider) = CreateEnvSliderRow(root, 0.0, Math.Max(0, _weatherPresets.Count - 1), 1.0, rounded: true);
        _envWeatherSlider.DragStarted += () => _envWeatherDragging = true;
        _envWeatherSlider.ValueChanged += OnEnvWeatherSliderChanged;
        _envWeatherSlider.DragEnded += _ => { _envWeatherDragging = false; _envWeatherSlider?.ReleaseFocus(); };

        _envStatusLabel = new Label
        {
            Text = "",
            Visible = false,
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        _envStatusLabel.AddThemeFontSizeOverride("font_size", 11);
        _envStatusLabel.AddThemeColorOverride("font_color", _lastStatusColor);
        root.AddChild(_envStatusLabel);

        root.AddChild(new HSeparator { MouseFilter = Control.MouseFilterEnum.Ignore });
        AddSectionHeading(root, "View Distances");

        for (int i = 0; i < _lodSliders.Length; i++)
        {
            LodSliderState entry = _lodSliders[i];
            (Label label, HSlider slider) = CreateEnvSliderRow(root, 0.0, entry.Spec.Steps.Length - 1, 1.0, rounded: true);
            entry.Label = label;
            entry.Slider = slider;
            slider.DragStarted += () => entry.Dragging = true;
            slider.ValueChanged += val => OnLodSliderChanged(entry, val);
            slider.DragEnded += _ => { entry.Dragging = false; slider.ReleaseFocus(); };
        }

        root.AddChild(new HSeparator { MouseFilter = Control.MouseFilterEnum.Ignore });

        var buttons = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        buttons.AddThemeConstantOverride("separation", 10);

        _envApplyButton = CreateMenuButton("Apply", new Color(0.18f, 0.34f, 0.52f, 0.95f), new Color(0.24f, 0.44f, 0.66f, 0.98f));
        _envApplyButton.Pressed += OnApplyClicked;
        buttons.AddChild(_envApplyButton);

        _envResumeButton = CreateMenuButton("Resume", new Color(0.16f, 0.20f, 0.26f, 0.95f), new Color(0.23f, 0.28f, 0.36f, 0.98f));
        _envResumeButton.Pressed += () => _onResume?.Invoke();
        buttons.AddChild(_envResumeButton);

        _envExitButton = CreateMenuButton("Exit Sim", new Color(0.36f, 0.14f, 0.15f, 0.95f), new Color(0.48f, 0.19f, 0.20f, 0.98f));
        _envExitButton.Pressed += () => _onQuit?.Invoke();
        buttons.AddChild(_envExitButton);

        root.AddChild(buttons);
    }

    public void Release()
    {
        if (_canvas != null && GodotObject.IsInstanceValid(_canvas))
            _canvas.QueueFree();
        _canvas = null;
        _pauseBackdrop = null;
        _envControlPanel = null;
    }

    public void SetPauseBackdropVisible(bool visible)
    {
        if (_pauseBackdrop == null)
            return;
        bool becameVisible = visible && !_pauseBackdrop.Visible;
        _pauseBackdrop.Visible = visible;
        if (becameVisible)
            SyncEnvSlidersFromState(force: true);
    }

    public void UpdateVisibility(bool isIntroActive, bool isGameplayMapOpen, bool noteDialogOpen)
    {
        if (_pauseBackdrop == null) return;
        bool visible = _pauseMenuOpen
            && !isIntroActive
            && !isGameplayMapOpen
            && !noteDialogOpen;
        bool becameVisible = visible && !_pauseBackdrop.Visible;
        _pauseBackdrop.Visible = visible;
        if (becameVisible)
            SyncEnvSlidersFromState(force: true);
    }

    public void UpdateStatusText(bool seasonJumpBusy, double seasonJumpElapsedSeconds, string seasonJumpTargetLabel)
    {
        if (_envStatusLabel == null) return;
        if (seasonJumpBusy)
        {
            int dots = (((int)(seasonJumpElapsedSeconds * 2.5)) % 3) + 1;
            string monthTag = string.IsNullOrEmpty(seasonJumpTargetLabel) ? "" : $" ({seasonJumpTargetLabel})";
            SetStatusLabel($"Updating season{monthTag}{new string('.', dots)}", new Color(0.96f, 0.82f, 0.44f));
            return;
        }
        if (_pauseMenuOpen && (_hasStagedMonthChange || _hasStagedTimeChange || _hasStagedWeatherChange))
        {
            SetStatusLabel("Pending changes — click Apply", new Color(0.70f, 0.84f, 0.98f));
            return;
        }
        if (_envStatusLabel.Visible)
            _envStatusLabel.Visible = false;
    }

    public bool IsAnyEnvSliderDragging()
    {
        if (_envMonthDragging || _envTimeDragging || _envWeatherDragging)
            return true;
        for (int i = 0; i < _lodSliders.Length; i++)
        {
            if (_lodSliders[i].Dragging)
                return true;
        }
        return false;
    }

    public void ClearDraggingAndReleaseFocus()
    {
        _envMonthDragging = false;
        _envTimeDragging = false;
        _envWeatherDragging = false;
        for (int i = 0; i < _lodSliders.Length; i++)
            _lodSliders[i].Dragging = false;
        ReleaseEnvSliderFocus();
    }

    public void SetInteractable(bool enabled)
    {
        if (!enabled)
            ClearDraggingAndReleaseFocus();
        if (_envMonthSlider != null) _envMonthSlider.Editable = enabled;
        if (_envTimeSlider != null) _envTimeSlider.Editable = enabled;
        if (_envWeatherSlider != null) _envWeatherSlider.Editable = enabled;
        for (int i = 0; i < _lodSliders.Length; i++)
        {
            HSlider? s = _lodSliders[i].Slider;
            if (s != null) s.Editable = enabled;
        }
        if (_envApplyButton != null) _envApplyButton.Disabled = !enabled;
        if (_envResumeButton != null) _envResumeButton.Disabled = !enabled;
    }

    public void ClearStagedChanges()
    {
        _hasStagedMonthChange = false;
        _hasStagedTimeChange = false;
        _hasStagedWeatherChange = false;
    }

    public bool TryOpen(bool seasonJumpBusy)
    {
        if (_pauseMenuOpen) return false;
        _pauseMenuOpen = true;
        ClearStagedChanges();
        var state = _getWorldWeatherState?.Invoke();
        if (state.HasValue)
        {
            _stagedMonthIndex = GodotMath.GetMonthIndexFromDayOfYear(state.Value.DayOfYear);
            _stagedHour = Math.Clamp(state.Value.HourOfDay, 0.0, MaxTimeSliderHour);
            _stagedWeatherOverride = state.Value.Override;
        }
        SetInteractable(!seasonJumpBusy);
        SyncEnvSlidersFromState(force: true);
        return true;
    }

    public bool TryClose(bool seasonJumpBusy)
    {
        if (!_pauseMenuOpen || seasonJumpBusy) return false;
        _pauseMenuOpen = false;
        ClearDraggingAndReleaseFocus();
        ClearStagedChanges();
        return true;
    }

    public void SyncEnvSlidersFromState(bool force = false)
    {
        if (_envControlPanel == null) return;
        if (!force && !IsPanelVisible) return;
        var state = _getWorldWeatherState?.Invoke();
        if (!state.HasValue) return;

        _syncingEnvSliders = true;
        try
        {
            if (!_envMonthDragging && !_hasStagedMonthChange && _envMonthSlider != null && _envMonthLabel != null)
            {
                int monthIdx = GodotMath.GetMonthIndexFromDayOfYear(state.Value.DayOfYear);
                double expectedMonth = monthIdx + 1;
                if (Math.Abs(_envMonthSlider.Value - expectedMonth) >= 0.001)
                    _envMonthSlider.Value = expectedMonth;
                SetCachedLabel(_envMonthLabel, ref _lastMonthText, $"Month: {_monthNames[monthIdx]}");
            }

            if (!_envTimeDragging && !_hasStagedTimeChange && _envTimeSlider != null && _envTimeLabel != null)
            {
                double curHour = Math.Clamp(state.Value.HourOfDay, 0.0, MaxTimeSliderHour);
                if (Math.Abs(_envTimeSlider.Value - curHour) >= 0.001)
                    _envTimeSlider.Value = curHour;
                SetCachedLabel(_envTimeLabel, ref _lastTimeText, $"Time: {GodotMath.Format12HourLabel(curHour)}");
            }

            if (!_envWeatherDragging && !_hasStagedWeatherChange && _envWeatherSlider != null && _envWeatherLabel != null)
            {
                int weatherIdx = FindWeatherPresetIndex(state.Value.Override);
                if (Math.Abs(_envWeatherSlider.Value - weatherIdx) >= 0.001)
                    _envWeatherSlider.Value = weatherIdx;
                SetCachedLabel(_envWeatherLabel, ref _lastWeatherText, $"Weather: {_weatherPresets[weatherIdx].Label}");
            }

            for (int i = 0; i < _lodSliders.Length; i++)
            {
                LodSliderState entry = _lodSliders[i];
                if (entry.Dragging || entry.Slider == null || entry.Label == null)
                    continue;
                if (Math.Abs(entry.Slider.Value - entry.Index) >= 0.001)
                    entry.Slider.Value = entry.Index;
                string labelText = $"{entry.Spec.DisplayName}: {entry.Spec.Steps[entry.Index].Label}";
                SetCachedLabel(entry.Label, ref entry.LastLabelText, labelText);
            }
        }
        finally
        {
            _syncingEnvSliders = false;
        }
    }

    public (object Month, object Time, object Weather, object RealTrees) GetBridgeSliderRects()
    {
        static object SliderRect(HSlider? slider, Label? label)
        {
            if (slider == null)
                return new { x = 0.0f, y = 0.0f, w = 0.0f, h = 0.0f, value = 0.0, label = "" };
            Rect2 r = slider.GetGlobalRect();
            return new
            {
                x = r.Position.X,
                y = r.Position.Y,
                w = r.Size.X,
                h = r.Size.Y,
                value = slider.Value,
                label = label != null ? label.Text : "",
            };
        }

        LodSliderState realTrees = _lodSliders[(int)LodKind.RealTrees];
        return (
            SliderRect(_envMonthSlider, _envMonthLabel),
            SliderRect(_envTimeSlider, _envTimeLabel),
            SliderRect(_envWeatherSlider, _envWeatherLabel),
            SliderRect(realTrees.Slider, realTrees.Label));
    }

    private void ReleaseEnvSliderFocus()
    {
        _envMonthSlider?.ReleaseFocus();
        _envTimeSlider?.ReleaseFocus();
        _envWeatherSlider?.ReleaseFocus();
        for (int i = 0; i < _lodSliders.Length; i++)
            _lodSliders[i].Slider?.ReleaseFocus();
    }

    private void SetStatusLabel(string text, Color color)
    {
        if (_envStatusLabel == null) return;
        if (!string.Equals(_lastStatusText, text, StringComparison.Ordinal))
        {
            _lastStatusText = text;
            _envStatusLabel.Text = text;
        }
        if (color != _lastStatusColor)
        {
            _lastStatusColor = color;
            _envStatusLabel.AddThemeColorOverride("font_color", color);
        }
        if (!_envStatusLabel.Visible)
            _envStatusLabel.Visible = true;
    }

    private static void SetCachedLabel(Label label, ref string cache, string text)
    {
        if (string.Equals(cache, text, StringComparison.Ordinal))
            return;
        cache = text;
        label.Text = text;
    }

    private void OnEnvMonthSliderChanged(double val)
    {
        if (_syncingEnvSliders || _envMonthLabel == null) return;
        int monthIdx = Math.Clamp((int)Math.Round(val) - 1, 0, 11);
        _stagedMonthIndex = monthIdx;
        var state = _getWorldWeatherState?.Invoke();
        _hasStagedMonthChange = !state.HasValue || monthIdx != GodotMath.GetMonthIndexFromDayOfYear(state.Value.DayOfYear);
        SetCachedLabel(_envMonthLabel, ref _lastMonthText, $"Month: {_monthNames[monthIdx]}");
        UpdateStatusText(seasonJumpBusy: false, 0.0, "");
    }

    private void OnEnvTimeSliderChanged(double val)
    {
        if (_syncingEnvSliders || _envTimeLabel == null) return;
        double clamped = Math.Clamp(val, 0.0, MaxTimeSliderHour);
        _stagedHour = clamped;
        var state = _getWorldWeatherState?.Invoke();
        double stateClamped = state.HasValue ? Math.Clamp(state.Value.HourOfDay, 0.0, MaxTimeSliderHour) : 0.0;
        _hasStagedTimeChange = !state.HasValue || Math.Abs(clamped - stateClamped) >= 0.05;
        SetCachedLabel(_envTimeLabel, ref _lastTimeText, $"Time: {GodotMath.Format12HourLabel(clamped)}");
        UpdateStatusText(seasonJumpBusy: false, 0.0, "");
    }

    private void OnEnvWeatherSliderChanged(double val)
    {
        if (_syncingEnvSliders || _envWeatherLabel == null) return;
        int idx = Math.Clamp((int)Math.Round(val), 0, Math.Max(0, _weatherPresets.Count - 1));
        _stagedWeatherOverride = _weatherPresets[idx].Override;
        var state = _getWorldWeatherState?.Invoke();
        _hasStagedWeatherChange = !state.HasValue || _stagedWeatherOverride != state.Value.Override;
        SetCachedLabel(_envWeatherLabel, ref _lastWeatherText, $"Weather: {_weatherPresets[idx].Label}");
        UpdateStatusText(seasonJumpBusy: false, 0.0, "");
    }

    private void OnLodSliderChanged(LodSliderState entry, double val)
    {
        if (_syncingEnvSliders || entry.Label == null) return;
        entry.Index = Math.Clamp((int)Math.Round(val), 0, entry.Spec.Steps.Length - 1);
        var step = entry.Spec.Steps[entry.Index];
        SetCachedLabel(entry.Label, ref entry.LastLabelText, $"{entry.Spec.DisplayName}: {step.Label}");
        _onLodChanged?.Invoke(entry.Spec.Kind, step.Meters);
    }

    private void OnApplyClicked()
    {
        var state = _getWorldWeatherState?.Invoke();
        if (!state.HasValue) return;
        bool monthChanged = _hasStagedMonthChange && _stagedMonthIndex != GodotMath.GetMonthIndexFromDayOfYear(state.Value.DayOfYear);
        bool timeChanged = _hasStagedTimeChange;
        bool weatherChanged = _hasStagedWeatherChange && _stagedWeatherOverride != state.Value.Override;
        _onApply?.Invoke(new EnvApplyRequest(
            MonthIndex: monthChanged ? _stagedMonthIndex : null,
            HourOfDay: timeChanged ? _stagedHour : null,
            WeatherOverride: weatherChanged ? _stagedWeatherOverride : null));
    }

    private int FindWeatherPresetIndex(RockiesWeatherOverride ov)
    {
        for (int i = 0; i < _weatherPresets.Count; i++)
        {
            if (_weatherPresets[i].Override == ov)
                return i;
        }
        return 0;
    }

    private static void AddSectionHeading(VBoxContainer root, string text)
    {
        var heading = new Label { Text = text, MouseFilter = Control.MouseFilterEnum.Ignore };
        heading.AddThemeFontSizeOverride("font_size", 12);
        heading.AddThemeColorOverride("font_color", new Color(0.72f, 0.79f, 0.88f));
        root.AddChild(heading);
    }

    private static Button CreateMenuButton(string text, Color normalBg, Color hoverBg)
    {
        var btn = new Button
        {
            Text = text,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0.0f, 34.0f),
            FocusMode = Control.FocusModeEnum.Click,
        };
        btn.AddThemeFontSizeOverride("font_size", 12);
        btn.AddThemeColorOverride("font_color", new Color(0.94f, 0.96f, 0.99f));
        btn.AddThemeColorOverride("font_disabled_color", new Color(0.55f, 0.58f, 0.63f));

        static StyleBoxFlat MakeBtnStyle(Color bg, Color border) => new()
        {
            BgColor = bg,
            BorderColor = border,
            BorderWidthLeft = 1,
            BorderWidthTop = 1,
            BorderWidthRight = 1,
            BorderWidthBottom = 1,
            CornerRadiusTopLeft = 5,
            CornerRadiusTopRight = 5,
            CornerRadiusBottomLeft = 5,
            CornerRadiusBottomRight = 5,
            ContentMarginLeft = 10.0f,
            ContentMarginRight = 10.0f,
            ContentMarginTop = 6.0f,
            ContentMarginBottom = 6.0f,
        };

        btn.AddThemeStyleboxOverride("normal", MakeBtnStyle(normalBg, new Color(0.75f, 0.82f, 0.90f, 0.30f)));
        btn.AddThemeStyleboxOverride("hover", MakeBtnStyle(hoverBg, new Color(0.88f, 0.92f, 0.98f, 0.55f)));
        btn.AddThemeStyleboxOverride("pressed", MakeBtnStyle(normalBg.Darkened(0.18f), new Color(0.88f, 0.92f, 0.98f, 0.45f)));
        btn.AddThemeStyleboxOverride("disabled", MakeBtnStyle(new Color(0.11f, 0.13f, 0.16f, 0.72f), new Color(0.45f, 0.48f, 0.54f, 0.22f)));
        return btn;
    }

    private static (Label Label, HSlider Slider) CreateEnvSliderRow(
        VBoxContainer parent,
        double minVal,
        double maxVal,
        double step,
        bool rounded)
    {
        var label = new Label { MouseFilter = Control.MouseFilterEnum.Ignore };
        label.AddThemeFontSizeOverride("font_size", 12);
        label.AddThemeColorOverride("font_color", new Color(0.86f, 0.90f, 0.95f));
        parent.AddChild(label);

        var slider = new HSlider
        {
            MinValue = minVal,
            MaxValue = maxVal,
            Step = step,
            Rounded = rounded,
            FocusMode = Control.FocusModeEnum.Click,
            MouseFilter = Control.MouseFilterEnum.Stop,
            CustomMinimumSize = new Vector2(316.0f, 18.0f),
        };
        parent.AddChild(slider);
        return (label, slider);
    }
}
