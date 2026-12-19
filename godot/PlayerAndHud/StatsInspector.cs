using System;
using System.Collections.Generic;
using Godot;
using MikeSurvival.WalkSim;

namespace MikeSurvival.Godot;

/// <summary>
/// Toggleable All-Stats Inspector panel (Tab / I or HUD Stats button). Lists every modeled
/// body, thermal, clothing, hydration, nutrition, and muscle variable live with plain-English tooltips.
/// </summary>
public sealed partial class StatsInspector : Panel
{
    private readonly HoverTooltip _tooltip;
    private readonly Dictionary<string, (Label ValueLabel, Func<WorldReadout, string> Formatter)> _rows = new();
    private WorldReadout? _lastReadout;

    private static readonly Color Bg = new(0.04f, 0.05f, 0.08f, 0.90f);
    private static readonly Color Border = new(0.72f, 0.78f, 0.86f, 0.40f);
    private static readonly Color HeaderColor = new(0.95f, 0.96f, 0.98f);
    private static readonly Color SectionColor = new(0.94f, 0.80f, 0.36f);
    private static readonly Color NameColor = new(0.78f, 0.82f, 0.86f);
    private static readonly Color ValColor = new(0.95f, 0.97f, 0.99f);
    private static readonly Color HoverTint = new(1.0f, 1.0f, 1.0f, 0.09f);

    public StatsInspector(HoverTooltip tooltip, Vector2 viewSize, float hudPanelWidth)
    {
        _tooltip = tooltip;
        Visible = false;

        const float margin = 22.0f;
        float w = Math.Min(1140.0f, viewSize.X - hudPanelWidth - margin * 2.0f);
        Position = new Vector2(margin, 126.0f);

        var style = new StyleBoxFlat
        {
            BgColor = Bg,
            BorderColor = Border,
            BorderWidthLeft = 1,
            BorderWidthTop = 1,
            BorderWidthRight = 1,
            BorderWidthBottom = 1,
            CornerRadiusTopLeft = 4,
            CornerRadiusTopRight = 4,
            CornerRadiusBottomLeft = 4,
            CornerRadiusBottomRight = 4,
        };
        AddThemeStyleboxOverride("panel", style);

        var title = new Label
        {
            Text = "ALL BODY & ENVIRONMENT STATS",
            Position = new Vector2(18.0f, 12.0f),
        };
        title.AddThemeFontSizeOverride("font_size", 15);
        title.AddThemeColorOverride("font_color", HeaderColor);
        AddChild(title);

        var hint = new Label
        {
            Text = "Hover any row for a plain-English explanation · Tab or I to close",
            Position = new Vector2(18.0f, 14.0f),
            Size = new Vector2(w - 36.0f, 18.0f),
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        hint.AddThemeFontSizeOverride("font_size", 11);
        hint.AddThemeColorOverride("font_color", new Color(0.62f, 0.68f, 0.74f));
        AddChild(hint);

        const float colGap = 24.0f;
        float colW = (w - 36.0f - colGap * 2.0f) / 3.0f;
        float x0 = 18.0f;
        float x1 = x0 + colW + colGap;
        float x2 = x1 + colW + colGap;

        // Column 1: Cardio/Vitals + Hydration/Sodium + Clothing
        float y = 44.0f;
        y = AddSection(x0, y, colW, "CARDIO & VITALS");
        y = AddRow(x0, y, colW, "hr", "Heart rate", r => DisplayUnits.Inv($"{r.HeartRateBpm:0} bpm"));
        y = AddRow(x0, y, colW, "breath", "Breathing rate", r => DisplayUnits.Inv($"{r.BreathingRateBreathsPerMin:0} /min"));
        y = AddRow(x0, y, colW, "tunnel", "Tunnel vision", r => DisplayUnits.Inv($"{r.TunnelVisionPct:0}%"));
        y = AddRow(x0, y, colW, "vo2", "Max aerobic power", r => DisplayUnits.Inv($"{r.MaxAerobicPowerWatts:0} W"));
        y = AddRow(x0, y, colW, "plasma", "Blood volume", r => DisplayUnits.Inv($"{r.BloodVolumePct:0.0}%"));
        y = AddRow(x0, y, colW, "vital", "Vital status", r => r.VitalWarning.Length > 0 ? $"{r.VitalStatusName} ({r.VitalWarning})" : r.VitalStatusName);

        y += 14.0f;
        y = AddSection(x0, y, colW, "HYDRATION & SODIUM");
        y = AddRow(x0, y, colW, "tbw", "Total body water", r => DisplayUnits.Inv($"{DisplayUnits.LitersToQuarts(r.TotalBodyWaterLiters):0.00} qt"));
        y = AddRow(x0, y, colW, "dehy", "Water deficit", r => DisplayUnits.Inv($"{r.DehydrationPct:0.0}% body wt"));
        y = AddRow(x0, y, colW, "sodium", "Blood sodium", r => DisplayUnits.Inv($"{r.BloodSodiumMmolPerLiter:0.0} mmol/L"));
        y = AddRow(x0, y, colW, "gut_water", "Stomach water", r => DisplayUnits.Inv($"{DisplayUnits.LitersToFluidOunces(r.StomachWaterLiters):0.0} fl oz"));
        y = AddRow(x0, y, colW, "sweat", "Sweat rate", r => DisplayUnits.Inv($"{DisplayUnits.LitersToFluidOunces(r.SweatRateLPerHour):0.0} fl oz/h"));

        y += 14.0f;
        y = AddSection(x0, y, colW, "CLOTHING & GEAR");
        y = AddRow(x0, y, colW, "clo_dry", "Dry warmth", r => DisplayUnits.Inv($"{r.ClothingDryClo:0.00} clo"));
        y = AddRow(x0, y, colW, "clo_eff", "Effective warmth", r => DisplayUnits.Inv($"{r.ClothingEffectiveClo:0.00} clo"));
        y = AddRow(x0, y, colW, "wetness", "Clothing wetness", r => DisplayUnits.Inv($"{r.ClothingWetnessPct:0}%"));
        y = AddRow(x0, y, colW, "windproof", "Wind blocking", r => DisplayUnits.Inv($"{r.ClothingWindproofPct:0}%"));
        float col1End = AddRow(x0, y, colW, "waterproof", "Rain blocking", r => DisplayUnits.Inv($"{r.ClothingWaterproofPct:0}%"));

        // Column 2: Thermoregulation & Environment
        y = 44.0f;
        y = AddSection(x1, y, colW, "THERMOREGULATION");
        y = AddRow(x1, y, colW, "core", "Core temperature", r => DisplayUnits.Inv($"{DisplayUnits.CelsiusToFahrenheit(r.CoreTempC):0.0} °F"));
        y = AddRow(x1, y, colW, "skin", "Skin temperature", r => DisplayUnits.Inv($"{DisplayUnits.CelsiusToFahrenheit(r.SkinTempC):0.0} °F"));
        y = AddRow(x1, y, colW, "qmet", "Body heat produced", r => DisplayUnits.Inv($"{r.MetabolicHeatWatts:0} W"));
        y = AddRow(x1, y, colW, "qdry", "Dry heat loss", r => DisplayUnits.Inv($"{r.DryHeatLossWatts:0} W"));
        y = AddRow(x1, y, colW, "qevap", "Sweat cooling", r => DisplayUnits.Inv($"{r.EvapHeatLossWatts:0} W"));
        y = AddRow(x1, y, colW, "qresp", "Breathing heat loss", r => DisplayUnits.Inv($"{r.RespHeatLossWatts:0} W"));
        y = AddRow(x1, y, colW, "shiver", "Shivering heat", r => DisplayUnits.Inv($"{r.ShiveringWatts:0} W"));

        y += 14.0f;
        y = AddSection(x1, y, colW, "ENVIRONMENT");
        y = AddRow(x1, y, colW, "air", "Air temperature", r => DisplayUnits.Inv($"{DisplayUnits.CelsiusToFahrenheit(r.AmbientTempC):+0.0;-0.0;0.0} °F"));
        y = AddRow(x1, y, colW, "wind", "Wind speed",
            r => r.LocalWindCompassFrom.Length > 0
                ? DisplayUnits.Inv($"{DisplayUnits.MpsToMph(r.WindSpeedMps):0.0} mph {r.LocalWindCompassFrom} · Gustiness {r.WindTurbulencePct:0}%")
                : DisplayUnits.Inv($"{DisplayUnits.MpsToMph(r.WindSpeedMps):0.0} mph"));
        y = AddRow(x1, y, colW, "rh", "Relative humidity", r => DisplayUnits.Inv($"{r.RelativeHumidityPct:0}%"));
        y = AddRow(x1, y, colW, "solar", "Sunlight", r => DisplayUnits.Inv($"{r.SolarRadiationWPerM2:0} W/m²"));
        y = AddRow(x1, y, colW, "elev_asl", "Elevation (sea level)", r => DisplayUnits.Inv($"{DisplayUnits.MetersToFeet(r.ElevationAslMeters):0} ft ({r.ElevationAslMeters:0} m)"));
        float col2End = AddRow(x1, y, colW, "pressure", "Air pressure", r => DisplayUnits.Inv($"{r.StationPressureKpa:0.0} kPa ({DisplayUnits.KpaToInHg(r.StationPressureKpa):0.00} inHg)"));

        // Column 3: Nutrition/Mass + Musculature/Strain
        y = 44.0f;
        y = AddSection(x2, y, colW, "NUTRITION & BODY WEIGHT");
        y = AddRow(x2, y, colW, "mass", "Body weight", r => DisplayUnits.Inv($"{DisplayUnits.KgToPounds(r.BodyMassKg):0.0} lb"));
        y = AddRow(x2, y, colW, "fat", "Body fat", r => DisplayUnits.Inv($"{DisplayUnits.KgToPounds(r.BodyFatKg):0.0} lb"));
        y = AddRow(x2, y, colW, "lean", "Lean mass", r => DisplayUnits.Inv($"{DisplayUnits.KgToPounds(r.LeanMassKg):0.0} lb"));
        y = AddRow(x2, y, colW, "glycogen", "Muscle glycogen", r => DisplayUnits.Inv($"{r.MuscleGlycogenPct:0.0}%"));
        y = AddRow(x2, y, colW, "liver", "Liver glycogen", r => DisplayUnits.Inv($"{r.LiverGlycogenPct:0}%"));
        y = AddRow(x2, y, colW, "stomach", "Stomach (Carb/Fat/Prot)",
            r => DisplayUnits.Inv($"{r.StomachFoodKcal:0} kcal ({r.StomachCarbKcal:0}/{r.StomachFatKcal:0}/{r.StomachProteinKcal:0})"));
        y = AddRow(x2, y, colW, "kcal_bal", "Absorbed / burned",
            r => DisplayUnits.Inv($"{r.CumulativeIntakeKcal:0} / {r.CumulativeBurnKcal:0} kcal"));

        y += 14.0f;
        y = AddSection(x2, y, colW, "MUSCULATURE & STRAIN");
        y = AddRow(x2, y, colW, "legs", "Legs reserve / strength",
            r => DisplayUnits.Inv($"{r.LegsReservePct:0}% · {r.LegsStrengthPct:0}% · {r.LegsEffortWatts:0}/{r.LegsLimitWatts:0} W"));
        y = AddRow(x2, y, colW, "arms", "Arms reserve / strength",
            r => DisplayUnits.Inv($"{r.ArmsReservePct:0}% · {r.ArmsStrengthPct:0}% · {r.ArmsEffortWatts:0}/{r.ArmsLimitWatts:0} W"));
        y = AddRow(x2, y, colW, "back", "Back reserve / strength",
            r => DisplayUnits.Inv($"{r.BackReservePct:0}% · {r.BackStrengthPct:0}% · {r.BackEffortWatts:0}/{r.BackLimitWatts:0} W"));
        y = AddRow(x2, y, colW, "ceiling", "Legs reserve cap", r => DisplayUnits.Inv($"{r.LegsReserveCapPct:0.0}%"));
        y = AddRow(x2, y, colW, "eimd", "Downhill damage", r => DisplayUnits.Inv($"{r.MuscleDamagePct:0.0}%"));
        y = AddRow(x2, y, colW, "carry_max", "Max 1-hand carry", r => DisplayUnits.Inv($"{DisplayUnits.KgToPounds(r.HeaviestOneHandCarryKg):0.0} lb"));
        y = AddRow(x2, y, colW, "walked_h", "Walked since sleep", r => DisplayUnits.Inv($"{r.WalkedSinceSleepHours:0.0} h"));
        float col3End = AddRow(x2, y, colW, "load", "Pack / hand load",
            r => DisplayUnits.Inv($"{DisplayUnits.KgToPounds(r.PackKg):0} lb pack · {(r.IsCarryingInHands ? "44 lb can" : "free")}"));

        float contentBottom = MathF.Max(col1End, MathF.Max(col2End, col3End));
        Size = new Vector2(w, contentBottom + 16.0f);
    }

    public void Open()
    {
        Visible = true;
        if (_lastReadout is not null)
            RefreshRows(_lastReadout);
    }

    public void Close()
    {
        Visible = false;
        if (_tooltip.ActiveSource == HoverTooltip.TooltipSource.Inspector)
            _tooltip.Clear(_tooltip.ActiveKey, HoverTooltip.TooltipSource.Inspector);
    }

    public void UpdateStats(WorldReadout readout)
    {
        _lastReadout = readout;
        if (!Visible)
            return;
        RefreshRows(readout);
    }

    private void RefreshRows(WorldReadout readout)
    {
        foreach (var (key, entry) in _rows)
        {
            string formatted = entry.Formatter(readout);
            entry.ValueLabel.Text = formatted;
            if (_tooltip.Visible
                && _tooltip.ActiveSource == HoverTooltip.TooltipSource.Inspector
                && _tooltip.ActiveKey == key)
            {
                _tooltip.UpdateValue(formatted);
            }
        }
    }

    private float AddSection(float x, float y, float w, string title)
    {
        var label = new Label
        {
            Text = title,
            Position = new Vector2(x, y),
            Size = new Vector2(w, 16.0f),
        };
        label.AddThemeFontSizeOverride("font_size", 11);
        label.AddThemeColorOverride("font_color", SectionColor);
        AddChild(label);

        var line = new ColorRect
        {
            Position = new Vector2(x, y + 17.0f),
            Size = new Vector2(w, 1.0f),
            Color = new Color(1.0f, 1.0f, 1.0f, 0.12f),
        };
        AddChild(line);
        return y + 22.0f;
    }

    private float AddRow(float x, float y, float w, string key, string labelText,
        Func<WorldReadout, string> formatter)
    {
        const float rowH = 22.0f;
        var hit = new ColorRect
        {
            Position = new Vector2(x - 4.0f, y),
            Size = new Vector2(w + 8.0f, rowH),
            Color = new Color(0.0f, 0.0f, 0.0f, 0.0f),
            MouseFilter = MouseFilterEnum.Stop,
        };
        AddChild(hit);

        var name = new Label
        {
            Text = labelText,
            Position = new Vector2(4.0f, 2.0f),
            Size = new Vector2(w * 0.44f, rowH),
            MouseFilter = MouseFilterEnum.Ignore,
        };
        name.AddThemeFontSizeOverride("font_size", 12);
        name.AddThemeColorOverride("font_color", NameColor);
        hit.AddChild(name);

        var val = new Label
        {
            Text = "—",
            Position = new Vector2(w * 0.44f + 4.0f, 2.0f),
            Size = new Vector2(w * 0.56f - 4.0f, rowH),
            HorizontalAlignment = HorizontalAlignment.Right,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        val.AddThemeFontSizeOverride("font_size", 12);
        val.AddThemeColorOverride("font_color", ValColor);
        hit.AddChild(val);

        hit.MouseEntered += () =>
        {
            hit.Color = HoverTint;
            _tooltip.ShowFor(key, val.Text, HoverTooltip.TooltipSource.Inspector);
        };
        hit.MouseExited += () =>
        {
            hit.Color = new Color(0.0f, 0.0f, 0.0f, 0.0f);
            _tooltip.Clear(key, HoverTooltip.TooltipSource.Inspector);
        };

        _rows[key] = (val, formatter);
        return y + rowH + 1.0f;
    }
}
