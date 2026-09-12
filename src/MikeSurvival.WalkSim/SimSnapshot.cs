namespace MikeSurvival.WalkSim;

/// <summary>The HUD read model for the dev walk playground: what the body is
/// doing, the pace it was credited for, and every meter the HUD shows. The
/// figures are read straight off the body state and the step's snapshot; the
/// watts are each group's share of the step's effort against that group's own
/// sustainable line, the timeline's load columns.</summary>
public sealed class SimSnapshot
{
    public SimSnapshot(string ClockTime, string Doing, double SpeedKph,
        double GlycogenPct, double CeilingPct, double EimdPct,
        double LegsPct, double LegsWatts, double LegsLineWatts,
        double ArmsPct, double ArmsWatts, double ArmsLineWatts,
        double TrunkPct, double TrunkWatts, double TrunkLineWatts,
        double StrengthPct, int CappedCount, double GradePct,
        double TargetSpeedMps)
    {
        this.ClockTime = ClockTime;
        this.Doing = Doing;
        this.SpeedKph = SpeedKph;
        this.GlycogenPct = GlycogenPct;
        this.CeilingPct = CeilingPct;
        this.EimdPct = EimdPct;
        this.LegsPct = LegsPct;
        this.LegsWatts = LegsWatts;
        this.LegsLineWatts = LegsLineWatts;
        this.ArmsPct = ArmsPct;
        this.ArmsWatts = ArmsWatts;
        this.ArmsLineWatts = ArmsLineWatts;
        this.TrunkPct = TrunkPct;
        this.TrunkWatts = TrunkWatts;
        this.TrunkLineWatts = TrunkLineWatts;
        this.StrengthPct = StrengthPct;
        this.CappedCount = CappedCount;
        this.GradePct = GradePct;
        this.TargetSpeedMps = TargetSpeedMps;
    }

    /// <summary>The in-world clock as the timeline prints it, "06:15".</summary>
    public string ClockTime { get; }

    /// <summary>The act the survivor's intent maps to: "standing", "walking",
    /// or "carrying".</summary>
    public string Doing { get; }

    /// <summary>The pace the caps left, in km/h — the timeline's km/h column.</summary>
    public double SpeedKph { get; }

    public double GlycogenPct { get; }

    /// <summary>The legs' tank ceiling: glycogen behind the damage multiplier,
    /// floored at the bonk floor — full fuel is a full tank.</summary>
    public double CeilingPct { get; }

    public double EimdPct { get; }

    public double LegsPct { get; }
    public double LegsWatts { get; }
    public double LegsLineWatts { get; }

    public double ArmsPct { get; }
    public double ArmsWatts { get; }
    public double ArmsLineWatts { get; }

    public double TrunkPct { get; }
    public double TrunkWatts { get; }
    public double TrunkLineWatts { get; }

    /// <summary>The legs' strength, the timeline's Strength% column.</summary>
    public double StrengthPct { get; }

    /// <summary>Groups whose pace or act is capped: exhausted, or holding the
    /// pace cap the exhaustion latch armed.</summary>
    public int CappedCount { get; }

    /// <summary>The grade the ground under the character feeds the model,
    /// positive uphill in the direction of travel.</summary>
    public double GradePct { get; }

    /// <summary>The pace the survivor asked for, before the caps.</summary>
    public double TargetSpeedMps { get; }
}
