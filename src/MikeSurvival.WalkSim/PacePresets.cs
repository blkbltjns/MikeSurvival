using System;
using System.Collections.Generic;
using MikeSurvival.Model;

namespace MikeSurvival.WalkSim;

/// <summary>One named pace preset for the 3D shell's pace selector.</summary>
public readonly record struct PacePreset
{
    public string Name { get; }
    public SpeedMps SpeedMps { get; }

    public PacePreset(string name, SpeedMps speedMps)
    {
        Name = name;
        SpeedMps = speedMps;
    }
}

/// <summary>Pace presets behind keys 1-5, ordered from standing still to fast
/// march. Owned by the 3D shell's read-model bridge: the world takes any pace
/// and does not know about key bindings.</summary>
public static class PacePresets
{
    public const int StandIndex = 0;
    public const int WalkIndex = 2;

    private static readonly SpeedMps StandSpeed = SpeedMps.Zero;
    private static readonly SpeedMps SlowSpeed = SpeedMps.Mps(1.0);
    private static readonly SpeedMps WalkSpeed = SpeedMps.Mps(1.4);
    private static readonly SpeedMps BriskSpeed = SpeedMps.Mps(1.8);
    private static readonly SpeedMps FastMarchSpeed = SpeedMps.Mps(2.4);

    /// <summary>Ordered pace presets (keys 1-5), from standing to fast march.</summary>
    public static IReadOnlyList<PacePreset> Ordered { get; } = Array.AsReadOnly(
        new[]
        {
            new PacePreset("stand", StandSpeed),
            new PacePreset("slow", SlowSpeed),
            new PacePreset("walk", WalkSpeed),
            new PacePreset("brisk", BriskSpeed),
            new PacePreset("fast-march", FastMarchSpeed),
        });
}
