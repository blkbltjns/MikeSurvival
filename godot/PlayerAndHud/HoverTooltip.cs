using System;
using Godot;

namespace MikeSurvival.Godot;

/// <summary>Auto-sized floating hover tooltip card clamped inside the viewport.</summary>
public sealed partial class HoverTooltip : PanelContainer
{
    public enum TooltipSource
    {
        None,
        Hud,
        Inspector,
    }

    private const float CardWidth = 344.0f;
    private const float Pad = 12.0f;
    private const float ContentWidth = CardWidth - Pad * 2.0f;

    private readonly Label _title;
    private readonly Label _value;
    private readonly Label _body;

    public string ActiveKey { get; private set; } = "";
    public TooltipSource ActiveSource { get; private set; } = TooltipSource.None;

    public HoverTooltip()
    {
        Visible = false;
        MouseFilter = MouseFilterEnum.Ignore;
        ZIndex = 100;
        CustomMinimumSize = new Vector2(CardWidth, 0.0f);

        var style = new StyleBoxFlat
        {
            BgColor = new Color(0.05f, 0.06f, 0.09f, 0.96f),
            BorderColor = new Color(0.75f, 0.82f, 0.90f, 0.55f),
            BorderWidthLeft = 1,
            BorderWidthTop = 1,
            BorderWidthRight = 1,
            BorderWidthBottom = 1,
            CornerRadiusTopLeft = 4,
            CornerRadiusTopRight = 4,
            CornerRadiusBottomLeft = 4,
            CornerRadiusBottomRight = 4,
            ContentMarginLeft = Pad,
            ContentMarginRight = Pad,
            ContentMarginTop = 9.0f,
            ContentMarginBottom = 10.0f,
        };
        AddThemeStyleboxOverride("panel", style);

        var stack = new VBoxContainer
        {
            MouseFilter = MouseFilterEnum.Ignore,
            CustomMinimumSize = new Vector2(ContentWidth, 0.0f),
        };
        stack.AddThemeConstantOverride("separation", 3);
        AddChild(stack);

        _title = MakeWrappedLabel(13, new Color(0.96f, 0.84f, 0.42f));
        stack.AddChild(_title);

        _value = MakeWrappedLabel(12, new Color(0.95f, 0.97f, 0.99f));
        stack.AddChild(_value);

        _body = MakeWrappedLabel(11, new Color(0.82f, 0.86f, 0.90f));
        stack.AddChild(_body);
    }

    public void ShowFor(string key, string liveValue, TooltipSource source = TooltipSource.Inspector)
    {
        ActiveKey = key;
        ActiveSource = source;
        StatInfo info = StatCatalog.Get(key);
        _title.Text = info.Title;
        _value.Text = liveValue;
        _value.Visible = !string.IsNullOrEmpty(liveValue);
        _body.Text = info.Explanation;
        Visible = true;
        FitCardSize();
    }

    public void UpdateValue(string liveValue)
    {
        if (!Visible)
            return;
        _value.Text = liveValue;
        _value.Visible = !string.IsNullOrEmpty(liveValue);
        FitCardSize();
    }

    public void Clear(string key, TooltipSource source = TooltipSource.Inspector)
    {
        if (ActiveKey != key || (source != TooltipSource.None && ActiveSource != source))
            return;
        ActiveKey = "";
        ActiveSource = TooltipSource.None;
        Visible = false;
    }

    public void FollowMouse(Vector2 mousePos, Vector2 viewSize)
    {
        if (!Visible)
            return;
        Vector2 sz = Size;
        float x = mousePos.X + 16.0f;
        float y = mousePos.Y + 16.0f;
        if (x + sz.X > viewSize.X - 10.0f)
            x = mousePos.X - sz.X - 14.0f;
        if (y + sz.Y > viewSize.Y - 10.0f)
            y = viewSize.Y - sz.Y - 10.0f;
        if (x < 10.0f) x = 10.0f;
        if (y < 10.0f) y = 10.0f;
        Position = new Vector2(x, y);
    }

    private void FitCardSize()
    {
        ResetSize();
        Vector2 minSize = GetCombinedMinimumSize();
        Size = new Vector2(CardWidth, MathF.Max(minSize.Y, 64.0f));
    }

    private static Label MakeWrappedLabel(int fontSize, Color color)
    {
        var label = new Label
        {
            CustomMinimumSize = new Vector2(ContentWidth, 0.0f),
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        label.AddThemeFontSizeOverride("font_size", fontSize);
        label.AddThemeColorOverride("font_color", color);
        return label;
    }
}
