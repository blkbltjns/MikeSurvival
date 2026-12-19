using System;
using System.Collections.Generic;

namespace MikeSurvival.Model;

/// <summary>Source table that produced the muscle component of a
/// <see cref="FeltAnswer"/>.</summary>
public enum MuscleFeltSource
{
    Strength = 0,
    Reserve = 1,
    Day = 2,
}

/// <summary>One band of the breath component table: the phrase an above-limit
/// drain rate at or above <see cref="MinDrainWatts"/> renders as. A null word
/// is the unremarked resting/sub-limit band [D].</summary>
public sealed record BreathBand(PowerW MinDrainWatts, string? Word);

/// <summary>One band of the muscle strength table: the phrase a strength level
/// at or above <see cref="MinPct"/> renders as [D].</summary>
public sealed record MuscleBand(StrengthPct MinPct, string Word);

/// <summary>One band of the downhill-soreness table: the phrase a muscle-damage
/// level at or above <see cref="MinPct"/> renders as [D].</summary>
public sealed record SoreBand(MuscleDamagePct MinPct, string? Word);

/// <summary>One band of the legs' glycogen-reserve felt table: the muscle
/// glycogen floor at which the band starts and its phrase [D].</summary>
public sealed record ReserveBand(GlycogenPct MinStorePct, string? Word);

/// <summary>One band of the legs' walked-hours felt table: the walked hours
/// since sleep at which the band starts and its phrase [D].</summary>
public sealed record DayBand(WorldHours MinWalkedHours, string? Word);

/// <summary>One component of a group's felt read: the phrase from the matching
/// band, its severity index (0 = mildest, higher = worse), and the table that
/// won for muscle sensations.</summary>
public sealed record FeltComponent(
    string? Word,
    int Band,
    MuscleFeltSource Source = MuscleFeltSource.Strength);

/// <summary>Structured three-component felt read for one muscle group (breath,
/// muscle, and soreness). Rendered into prose by <see cref="FeltProse"/>.</summary>
public sealed record FeltAnswer(
    FeltComponent Breath,
    FeltComponent Muscle,
    FeltComponent Sore);

/// <summary>Felt-band lookup tables (all ordered uniformly from band 0 mildest
/// to worst) and benchmark capability act names.</summary>
internal static class BodyFeltTables
{
    /// <summary>Benchmark acts evaluated by <see cref="BodyState.CapabilityReport"/>,
    /// in display order.</summary>
    internal static readonly IReadOnlyList<(ActKind Act, string Name)> ReportedActs =
        Array.AsReadOnly(new (ActKind Act, string Name)[]
        {
            (ActKind.LoadedMarch, "loaded march"),
            (ActKind.OneHandCarry, "20 kg one-hand carry"),
            (ActKind.FarmersCarry, "farmer's carry"),
            (ActKind.PullCart, "cart pull"),
            (ActKind.LadderClimb, "ladder climb"),
            (ActKind.Fight, "strike"),
        });

    /// <summary>Above-limit drain rate bands (ascending, band 0 = unremarked) [D].</summary>
    internal static readonly BreathBand[] BreathBands =
    {
        new(PowerW.Zero, null),
        new(PowerW.W(20.0), "breathing hard"),
        new(PowerW.W(80.0), "gasping — can't get enough air"),
        new(PowerW.W(180.0), "breathless — can't fill the lungs"),
        new(PowerW.W(320.0), "starved of air — every breath burns"),
    };

    /// <summary>Strength bands (descending floors, band 0 = strongest) [D].</summary>
    internal static readonly MuscleBand[] MuscleBands =
    {
        new(StrengthPct.Pct(93.0), "strong"),
        new(StrengthPct.Pct(75.0), "heavy"),
        new(StrengthPct.Pct(60.0), "like lead"),
        new(StrengthPct.Pct(0.0), "spent — nothing left in them"),
    };

    /// <summary>Downhill muscle-damage soreness bands (ascending, band 0 = unremarked) [D].</summary>
    internal static readonly SoreBand[] SoreBands =
    {
        new(MuscleDamagePct.Zero, null),
        new(MuscleDamagePct.Pct(3.0), "a dull ache"),
        new(MuscleDamagePct.Pct(8.0), "sore — aching with every step"),
        new(MuscleDamagePct.Pct(15.0), "wrecked — everything aches"),
    };

    /// <summary>Legs glycogen-reserve felt bands (descending floors, band 0 = unremarked) [D].</summary>
    internal static readonly ReserveBand[] ReserveBands =
    {
        new(GlycogenPct.Pct(70.0), null),
        new(GlycogenPct.Pct(40.0), "the legs are tired — running low"),
        new(GlycogenPct.Pct(20.0), "the legs are heavy and worn"),
        new(GlycogenPct.Zero, "the legs are running on nothing"),
    };

    /// <summary>Legs walked-hours felt bands (ascending, band 0 = unremarked) [D].</summary>
    internal static readonly DayBand[] DayBands =
    {
        new(WorldHours.Zero, null),
        new(WorldHours.Hours(6.0), "the legs are feeling the miles"),
        new(WorldHours.Hours(8.0), "the legs are heavy from the day's miles"),
        new(WorldHours.Hours(10.0), "the legs are worn through — too many miles"),
    };

    private static (T Band, int Severity) MatchAscending<T>(T[] bands, Func<T, bool> meetsFloor)
    {
        int matched = 0;
        for (int i = 1; i < bands.Length; i++)
        {
            if (meetsFloor(bands[i]))
                matched = i;
        }
        return (bands[matched], matched);
    }

    private static (T Band, int Severity) MatchDescending<T>(T[] bands, Func<T, bool> meetsFloor)
    {
        for (int i = 0; i < bands.Length; i++)
        {
            if (meetsFloor(bands[i]))
                return (bands[i], i);
        }
        int last = bands.Length - 1;
        return (bands[last], last);
    }

    /// <summary>Builds a structured <see cref="FeltAnswer"/> from the group's
    /// live state, picking the worst band across strength, glycogen reserve,
    /// and walked hours for the muscle component.</summary>
    internal static FeltAnswer DescribeFelt(
        PowerW aboveLimitDrainWatts,
        StrengthPct strengthPct,
        MuscleDamagePct muscleDamagePct,
        GlycogenPct storePct,
        WorldHours walkedSinceSleepHours)
    {
        var (breath, breathBand) = MatchAscending(BreathBands, b => aboveLimitDrainWatts >= b.MinDrainWatts);
        var (muscle, muscleBand) = MatchDescending(MuscleBands, b => strengthPct >= b.MinPct);
        var (sore, soreBand) = MatchAscending(SoreBands, b => muscleDamagePct >= b.MinPct);
        var (reserve, reserveBand) = MatchDescending(ReserveBands, b => storePct >= b.MinStorePct);
        var (day, dayBand) = MatchAscending(DayBands, b => walkedSinceSleepHours >= b.MinWalkedHours);

        string? word = muscle.Word;
        int band = muscleBand;
        MuscleFeltSource source = MuscleFeltSource.Strength;

        if (reserve.Word is not null && reserveBand > band)
        {
            word = reserve.Word;
            band = reserveBand;
            source = MuscleFeltSource.Reserve;
        }
        if (day.Word is not null && dayBand > band)
        {
            word = day.Word;
            band = dayBand;
            source = MuscleFeltSource.Day;
        }

        return new FeltAnswer(
            Breath: new FeltComponent(breath.Word, breathBand),
            Muscle: new FeltComponent(word, band, source),
            Sore: new FeltComponent(sore.Word, soreBand));
    }
}
