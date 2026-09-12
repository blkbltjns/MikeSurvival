using MikeSurvival.Model;
using Xunit;

namespace MikeSurvival.Model.Tests;

/// <summary>The strength-to-feel translation table. The table IS the design:
/// one mapping from a group's binding constraint to the felt words, and every
/// felt word
/// the diary renders — day rows, sleep rows, self-reports, body-part notes —
/// reads its band from this table. These pins hold the floors and the words,
/// and they hold the morning strengths the recalibration was made for, so the
/// prose cannot quietly drift away from the number again.</summary>
public class FeltBandTests
{
    [Fact]
    public void TheTableMapsEachBandFloorToItsOwnWords()
    {
        // The four bands at their own floors: fresh only near-full (93+),
        // a distinct sore band for the post-heavy-day range 75-93, tired in
        // the middle, failing low. The legs' text is the graded self-report's
        // band; the grip and back texts are the body-part notes' band.
        Assert.Equal(93.0, MuscleGroup.FeltBands[0].MinStrengthPct.Value);
        Assert.Equal("fresh — could run", MuscleGroup.FeltBands[0].Legs);
        Assert.Equal("fresh grip", MuscleGroup.FeltBands[0].Grip);
        Assert.Equal("fresh back", MuscleGroup.FeltBands[0].Back);

        Assert.Equal(75.0, MuscleGroup.FeltBands[1].MinStrengthPct.Value);
        Assert.Equal("sore — legs heavy", MuscleGroup.FeltBands[1].Legs);
        Assert.Equal("sore grip", MuscleGroup.FeltBands[1].Grip);
        Assert.Equal("sore back", MuscleGroup.FeltBands[1].Back);

        Assert.Equal(60.0, MuscleGroup.FeltBands[2].MinStrengthPct.Value);
        Assert.Equal("tired — legs heavy", MuscleGroup.FeltBands[2].Legs);
        Assert.Equal("tired grip", MuscleGroup.FeltBands[2].Grip);
        Assert.Equal("tired back", MuscleGroup.FeltBands[2].Back);

        Assert.Equal(0.0, MuscleGroup.FeltBands[3].MinStrengthPct.Value);
        Assert.Equal("failing — legs heavy and slow", MuscleGroup.FeltBands[3].Legs);
        Assert.Equal("failing grip", MuscleGroup.FeltBands[3].Grip);
        Assert.Equal("failing back", MuscleGroup.FeltBands[3].Back);
    }

    [Fact]
    public void AStrengthValueReadsItsBandAsFloorInclusiveNextFloorExclusive()
    {
        // The bands read [floor, next floor): 93 is fresh and 92.9 is not;
        // 75 is sore and 74.9 is not; 60 is tired and 59.9 is not. Every
        // renderer that maps strength to words goes through FeltBandOf, so
        // these edges pin the mapping everywhere narrative is generated.
        Assert.Equal("fresh — could run", MuscleGroup.FeltBandOf(StrengthPct.Pct(100.0)).Legs);
        Assert.Equal("fresh — could run", MuscleGroup.FeltBandOf(StrengthPct.Pct(93.0)).Legs);
        Assert.Equal("sore — legs heavy", MuscleGroup.FeltBandOf(StrengthPct.Pct(92.999)).Legs);
        Assert.Equal("sore — legs heavy", MuscleGroup.FeltBandOf(StrengthPct.Pct(85.0)).Legs);
        Assert.Equal("sore — legs heavy", MuscleGroup.FeltBandOf(StrengthPct.Pct(75.0)).Legs);
        Assert.Equal("tired — legs heavy", MuscleGroup.FeltBandOf(StrengthPct.Pct(74.999)).Legs);
        Assert.Equal("tired — legs heavy", MuscleGroup.FeltBandOf(StrengthPct.Pct(65.0)).Legs);
        Assert.Equal("tired — legs heavy", MuscleGroup.FeltBandOf(StrengthPct.Pct(60.0)).Legs);
        Assert.Equal("failing — legs heavy and slow", MuscleGroup.FeltBandOf(StrengthPct.Pct(59.999)).Legs);
        Assert.Equal("failing — legs heavy and slow", MuscleGroup.FeltBandOf(StrengthPct.Pct(0.0)).Legs);
        Assert.Same(MuscleGroup.FeltBands[3], MuscleGroup.FeltBandOf(StrengthPct.Pct(-1.0)));
    }

    [Fact]
    public void TheRegeneratedMorningsReadTheirBands()
    {
        // The three march days' measured morning strengths (the timeline's
        // 06:00 strength column, day 1 through the morning after day 3) and
        // the words each now renders. Under the old thresholds 81.7 rendered
        // "holding pace" and the sleep rows rendered "legs fine"; the
        // recalibration makes the prose track the number.
        Assert.Equal("fresh — could run",
            MuscleGroup.FeltBandOf(StrengthPct.Pct(100.0)).Legs);   // day-1 morning, 100.0%
        Assert.Equal("sore — legs heavy",
            MuscleGroup.FeltBandOf(StrengthPct.Pct(81.7)).Legs);    // day-2 morning, 81.7%
        Assert.Equal("tired — legs heavy",
            MuscleGroup.FeltBandOf(StrengthPct.Pct(71.4)).Legs);    // day-3 morning, 71.4%
        Assert.Equal("tired — legs heavy",
            MuscleGroup.FeltBandOf(StrengthPct.Pct(65.6)).Legs);    // the morning after day 3, 65.6%
    }

    [Fact]
    public void TheBodyPartNotesRideTheSameTable()
    {
        // One table for every felt word: the grip and back notes read the
        // same floors the legs' self-report does, named for the part, off
        // the binding constraint. With the tank full the binding constraint
        // is strength, so a fresh body reads fresh; the lower strengths bind
        // on strength.
        var arms = new BodyState { StrengthArmsPct = StrengthPct.Pct(100.0) };
        var trunk = new BodyState { StrengthTrunkPct = StrengthPct.Pct(80.0) };
        Assert.Equal("fresh grip", arms.BodyNoteOf(GroupKind.Arms));
        Assert.Equal("sore back", trunk.BodyNoteOf(GroupKind.Trunk));
        arms = new BodyState { StrengthArmsPct = StrengthPct.Pct(65.0) };
        trunk = new BodyState { StrengthTrunkPct = StrengthPct.Pct(45.0) };
        Assert.Equal("tired grip", arms.BodyNoteOf(GroupKind.Arms));
        Assert.Equal("failing back", trunk.BodyNoteOf(GroupKind.Trunk));
    }
}