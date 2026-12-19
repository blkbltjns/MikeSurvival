using System;
using Godot;

namespace MikeSurvival.Godot;

/// <summary>
/// Developer screenshot-feedback note modal dialog (Ctrl+S / F9). Mounted on Layer 25
/// above the watershed map overlay and handles Escape regardless of TextEdit focus.
/// </summary>
public sealed partial class ScreenshotNoteDialog : CanvasLayer
{
    private static readonly Color PanelColor = new(0.04f, 0.05f, 0.07f, 0.96f);
    private static readonly Color EdgeColor = new(0.72f, 0.76f, 0.80f, 0.30f);
    private static readonly Color TextBright = new(0.96f, 0.97f, 0.98f);
    private static readonly Color TextMuted = new(0.76f, 0.80f, 0.85f);
    private static readonly Color TextDim = new(0.60f, 0.65f, 0.72f);

    private ColorRect _overlay = null!;
    private Label _contextLabel = null!;
    private TextEdit _input = null!;
    private Action<string>? _onSave;
    private Action? _onCancel;

    public bool IsOpen => _overlay != null && _overlay.Visible;

    public void Initialize(Vector2 viewSize)
    {
        Layer = 25;

        _overlay = new ColorRect
        {
            Position = Vector2.Zero,
            Size = viewSize,
            Color = new Color(0.01f, 0.02f, 0.03f, 0.62f),
            MouseFilter = Control.MouseFilterEnum.Stop,
            Visible = false,
        };
        _overlay.GuiInput += OnOverlayGuiInput;
        AddChild(_overlay);

        const float modalW = 620.0f;
        const float modalH = 300.0f;
        var modal = new Panel
        {
            Position = new Vector2((viewSize.X - modalW) * 0.5f, (viewSize.Y - modalH) * 0.5f),
            Size = new Vector2(modalW, modalH),
        };
        modal.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = PanelColor,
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
        _overlay.AddChild(modal);

        var header = new Label
        {
            Text = "Screenshot Note  (Ctrl+S / F9)",
            Position = new Vector2(18.0f, 14.0f),
            Size = new Vector2(modalW - 36.0f, 24.0f),
        };
        header.AddThemeFontSizeOverride("font_size", 16);
        header.AddThemeColorOverride("font_color", TextBright);
        modal.AddChild(header);

        _contextLabel = new Label
        {
            Text = "",
            Position = new Vector2(18.0f, 40.0f),
            Size = new Vector2(modalW - 36.0f, 20.0f),
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
        };
        _contextLabel.AddThemeFontSizeOverride("font_size", 11);
        _contextLabel.AddThemeColorOverride("font_color", TextMuted);
        modal.AddChild(_contextLabel);

        _input = new TextEdit
        {
            Position = new Vector2(18.0f, 68.0f),
            Size = new Vector2(modalW - 36.0f, modalH - 122.0f),
            PlaceholderText = "Type your note... (Enter to save, Shift+Enter for newline, Esc to cancel)",
            WrapMode = TextEdit.LineWrappingMode.Boundary,
        };
        _input.AddThemeFontSizeOverride("font_size", 13);
        _input.AddThemeColorOverride("font_color", TextBright);
        _input.AddThemeColorOverride("font_placeholder_color", TextDim);
        _input.AddThemeStyleboxOverride("normal", MakeInputStyle(new Color(0.02f, 0.03f, 0.04f, 0.95f), EdgeColor));
        _input.AddThemeStyleboxOverride("focus", MakeInputStyle(new Color(0.02f, 0.03f, 0.04f, 0.98f), TextMuted));
        _input.GuiInput += OnInputGuiInput;
        modal.AddChild(_input);

        var cancelBtn = new Button
        {
            Text = "Cancel (Esc)",
            Position = new Vector2(modalW - 18.0f - 120.0f - 10.0f - 116.0f, modalH - 42.0f),
            Size = new Vector2(116.0f, 30.0f),
            FocusMode = Control.FocusModeEnum.None,
        };
        cancelBtn.AddThemeFontSizeOverride("font_size", 12);
        cancelBtn.Pressed += HandleCancel;
        modal.AddChild(cancelBtn);

        var saveBtn = new Button
        {
            Text = "Save (Enter)",
            Position = new Vector2(modalW - 18.0f - 120.0f, modalH - 42.0f),
            Size = new Vector2(120.0f, 30.0f),
            FocusMode = Control.FocusModeEnum.None,
        };
        saveBtn.AddThemeFontSizeOverride("font_size", 12);
        saveBtn.Pressed += HandleSave;
        modal.AddChild(saveBtn);
    }

    public void Open(string contextSummary, Action<string>? onSave, Action? onCancel)
    {
        _onSave = onSave;
        _onCancel = onCancel;
        _contextLabel.Text = contextSummary;
        _input.Text = "";
        _overlay.Visible = true;
        _input.GrabFocus();
    }

    public void Close()
    {
        if (_overlay != null) _overlay.Visible = false;
        if (_input != null) _input.Text = "";
        _onSave = null;
        _onCancel = null;
    }

    public override void _UnhandledKeyInput(InputEvent @event)
    {
        if (!IsOpen)
            return;
        if (@event is InputEventKey keyEvent && keyEvent.Pressed && !keyEvent.Echo && keyEvent.Keycode == Key.Escape)
        {
            GetViewport().SetInputAsHandled();
            HandleCancel();
        }
    }

    private void OnOverlayGuiInput(InputEvent @event)
    {
        if (@event is InputEventKey keyEvent && keyEvent.Pressed && !keyEvent.Echo && keyEvent.Keycode == Key.Escape)
        {
            _overlay.AcceptEvent();
            HandleCancel();
        }
    }

    private void OnInputGuiInput(InputEvent @event)
    {
        if (@event is not InputEventKey keyEvent || !keyEvent.Pressed || keyEvent.Echo)
            return;

        if (keyEvent.Keycode == Key.Escape)
        {
            _input.AcceptEvent();
            HandleCancel();
            return;
        }
        if (keyEvent.Keycode is Key.Enter or Key.KpEnter)
        {
            if (!keyEvent.ShiftPressed || keyEvent.CtrlPressed)
            {
                _input.AcceptEvent();
                HandleSave();
            }
        }
    }

    private void HandleSave()
    {
        if (!IsOpen) return;
        string text = _input.Text.Trim();
        Action<string>? onSave = _onSave;
        Close();
        onSave?.Invoke(text);
    }

    private void HandleCancel()
    {
        if (!IsOpen) return;
        Action? onCancel = _onCancel;
        Close();
        onCancel?.Invoke();
    }

    private static StyleBoxFlat MakeInputStyle(Color bg, Color border) => new()
    {
        BgColor = bg,
        BorderColor = border,
        BorderWidthLeft = 1,
        BorderWidthTop = 1,
        BorderWidthRight = 1,
        BorderWidthBottom = 1,
        ContentMarginLeft = 10.0f,
        ContentMarginTop = 8.0f,
        ContentMarginRight = 10.0f,
        ContentMarginBottom = 8.0f,
    };
}
