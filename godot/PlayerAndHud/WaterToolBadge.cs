using Godot;

namespace MikeSurvival.Godot;

/// <summary>
/// Gameplay Layer-9 status badge for the interactive water-editing tool.
/// Retains its <see cref="CanvasLayer"/> reference for deterministic teardown and
/// caches text/color to avoid per-frame string and theme-override churn.
/// </summary>
public sealed class WaterToolBadge
{
    private CanvasLayer? _canvas;
    private PanelContainer? _panel;
    private Label? _label;
    private string _lastText = "";
    private Color _lastColor = new(0.92f, 0.95f, 0.98f);

    public void Build(Node host)
    {
        _canvas = new CanvasLayer { Layer = 9 };
        host.AddChild(_canvas);

        _panel = new PanelContainer
        {
            Position = new Vector2(16.0f, 16.0f),
            MouseFilter = Control.MouseFilterEnum.Ignore,
            Visible = false,
        };
        _panel.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = new Color(0.04f, 0.05f, 0.07f, 0.78f),
            BorderColor = new Color(0.72f, 0.76f, 0.80f, 0.35f),
            BorderWidthLeft = 1,
            BorderWidthTop = 1,
            BorderWidthRight = 1,
            BorderWidthBottom = 1,
            CornerRadiusTopLeft = 4,
            CornerRadiusTopRight = 4,
            CornerRadiusBottomLeft = 4,
            CornerRadiusBottomRight = 4,
            ContentMarginLeft = 10.0f,
            ContentMarginRight = 10.0f,
            ContentMarginTop = 6.0f,
            ContentMarginBottom = 6.0f,
        });
        _canvas.AddChild(_panel);

        _label = new Label { MouseFilter = Control.MouseFilterEnum.Ignore };
        _label.AddThemeFontSizeOverride("font_size", 12);
        _label.AddThemeColorOverride("font_color", _lastColor);
        _panel.AddChild(_label);
    }

    public void SetVisible(bool visible)
    {
        if (_panel != null)
            _panel.Visible = visible;
    }

    public void Update(bool show, string text, Color? textColor = null)
    {
        if (_panel == null || _label == null)
            return;
        if (_panel.Visible != show)
            _panel.Visible = show;
        if (!show)
            return;

        if (!string.Equals(_lastText, text, System.StringComparison.Ordinal))
        {
            _lastText = text;
            _label.Text = text;
        }
        if (textColor.HasValue && textColor.Value != _lastColor)
        {
            _lastColor = textColor.Value;
            _label.AddThemeColorOverride("font_color", _lastColor);
        }
    }

    public void Release()
    {
        if (_canvas != null && GodotObject.IsInstanceValid(_canvas))
            _canvas.QueueFree();
        _canvas = null;
        _panel = null;
        _label = null;
    }
}
