using System;
using System.Runtime.CompilerServices;

namespace MikeSurvival.Model;

/// <summary>
/// Deterministic convective cloud-to-ground lightning strike event emitted for live 3D bolt
/// rendering, acoustic speed-of-sound thunder delay, and cell-owned ecohydrology mutation
/// (López &amp; Holle 1986; Eriksson 1987; IEC 62305).
/// </summary>
public readonly struct EcoLightningStrikeEvent : IEquatable<EcoLightningStrikeEvent>
{
    private static readonly CurrentKiloAmps MinPeakCurrentKiloAmps = CurrentKiloAmps.KiloAmps(5.0);
    private static readonly Meter ThunderRefDistanceMeters = Meter.Create(350.0); // [D] geometric roll-off distance
    private static readonly Meter ThunderAbsorbScaleMeters = Meter.Create(2800.0); // [D] atmospheric absorption scale

    public readonly ulong StrikeId;
    public readonly WorldTimeSeconds WorldTime;
    public readonly int SubX;
    public readonly int SubZ;
    public readonly Meter WorldXMeters;
    public readonly Meter WorldZMeters;
    public readonly Meter StrikeHeightMeters;
    /// <summary>StableId of the struck tree or snag, or 0 for an open-ground strike.</summary>
    public readonly ulong HitTreeStableId;
    public readonly bool FelledTree;
    public readonly bool ScarredSnag;
    /// <summary>Peak lightning return-stroke current (Berger et al. 1975; Rakov &amp; Uman 2003 log-normal median ~30 kA).</summary>
    public readonly CurrentKiloAmps PeakCurrentKiloAmps;
    /// <summary>Normalized visual bolt flash brightness in [0.3, 1.0].</summary>
    public readonly Fraction FlashIntensityFrac;

    public EcoLightningStrikeEvent(
        ulong strikeId,
        WorldTimeSeconds worldTime,
        int subX,
        int subZ,
        Meter worldXMeters,
        Meter worldZMeters,
        Meter strikeHeightMeters,
        ulong hitTreeStableId,
        bool felledTree,
        bool scarredSnag,
        CurrentKiloAmps peakCurrentKiloAmps,
        Fraction flashIntensityFrac)
    {
        StrikeId = strikeId;
        WorldTime = worldTime;
        SubX = subX;
        SubZ = subZ;
        WorldXMeters = worldXMeters;
        WorldZMeters = worldZMeters;
        StrikeHeightMeters = Meter.Max(Meter.Zero, strikeHeightMeters);
        HitTreeStableId = hitTreeStableId;
        FelledTree = felledTree;
        ScarredSnag = scarredSnag;
        PeakCurrentKiloAmps = CurrentKiloAmps.Max(MinPeakCurrentKiloAmps, peakCurrentKiloAmps);
        FlashIntensityFrac = flashIntensityFrac.LimitTo(Fraction.Of(0.3), Fraction.One);
    }

    /// <summary>
    /// Distance-attenuated thunder rumble intensity in [0, 1] combining inverse-square geometric spreading
    /// (350 m roll-off [D]) and exponential atmospheric absorption (2,800 m scale [D]).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction ComputeThunderAttenuationFrac(Meter distanceMeters)
    {
        Meter d = Meter.Max(Meter.Zero, distanceMeters);
        Fraction dNorm = d / ThunderRefDistanceMeters;
        Fraction geom = Fraction.One / (Fraction.One + dNorm * dNorm);
        Fraction absorb = (-(d / ThunderAbsorbScaleMeters)).Exp();
        return (geom * absorb).Limit01();
    }

    public bool Equals(EcoLightningStrikeEvent other) =>
        StrikeId == other.StrikeId &&
        WorldTime.Seconds() == other.WorldTime.Seconds() &&
        SubX == other.SubX &&
        SubZ == other.SubZ &&
        WorldXMeters.Meters() == other.WorldXMeters.Meters() &&
        WorldZMeters.Meters() == other.WorldZMeters.Meters() &&
        StrikeHeightMeters.Meters() == other.StrikeHeightMeters.Meters() &&
        HitTreeStableId == other.HitTreeStableId &&
        FelledTree == other.FelledTree &&
        ScarredSnag == other.ScarredSnag &&
        PeakCurrentKiloAmps.KiloAmps() == other.PeakCurrentKiloAmps.KiloAmps() &&
        FlashIntensityFrac == other.FlashIntensityFrac;

    public override bool Equals(object? obj) => obj is EcoLightningStrikeEvent other && Equals(other);

    public override int GetHashCode() => StrikeId.GetHashCode();
}
