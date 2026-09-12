using MikeSurvival.Model;
using Xunit;

namespace MikeSurvival.Model.Tests;

/// <summary>The three-component felt vocabulary. The tables ARE the design:
/// the wind off the group's tank, the muscle off its strength, the sore off
/// the legs' descent damage — each a pinned mapping from a percent to the
/// words that sound like feeling, not a gauge. The composition renders a
/// group's structured felt read (<see cref="FeltAnswer"/>) as the hiker's
/// prose; the phrase bank's special voices — the morning rows, the tank-out
/// shuffles, the wrecked composite — select deterministically, by day seed
/// or by the state's own words. These pins hold every band boundary and
/// word, the composition matrix's representative outputs, and the morning
/// strengths the graded prose must track.</summary>
public class FeltTests
{
    // --- the component tables: every band boundary and word

    [Fact]
    public void TheWindTablePinsEachBandFloorAndWord()
    {
        // The tank's percent to the breath's words: unremarked at 75+,
        // then the breath closing down to the empty burn at 2% — the
        // exhaustion threshold, below which nothing is left to spend.
        Assert.Equal(5, MuscleGroup.WindBands.Length);
        Assert.Equal(75.0, MuscleGroup.WindBands[0].MinPct.Value);
        Assert.Null(MuscleGroup.WindBands[0].Word);
        Assert.Equal(50.0, MuscleGroup.WindBands[1].MinPct.Value);
        Assert.Equal("breathing hard", MuscleGroup.WindBands[1].Word);
        Assert.Equal(25.0, MuscleGroup.WindBands[2].MinPct.Value);
        Assert.Equal("gasping — can't get enough air",
            MuscleGroup.WindBands[2].Word);
        Assert.Equal(2.0, MuscleGroup.WindBands[3].MinPct.Value);
        Assert.Equal("gassed — nothing left in the lungs",
            MuscleGroup.WindBands[3].Word);
        Assert.Equal(0.0, MuscleGroup.WindBands[4].MinPct.Value);
        Assert.Equal("empty — every breath burns", MuscleGroup.WindBands[4].Word);
    }

    [Fact]
    public void TheMuscleTablePinsEachBandFloorAndWord()
    {
        // The strength's percent to the legs' words: strong near-full, heavy
        // after a day's work, like lead in the middle, empty at the bottom.
        Assert.Equal(4, MuscleGroup.MuscleBands.Length);
        Assert.Equal(93.0, MuscleGroup.MuscleBands[0].MinPct.Value);
        Assert.Equal("strong", MuscleGroup.MuscleBands[0].Word);
        Assert.Equal(75.0, MuscleGroup.MuscleBands[1].MinPct.Value);
        Assert.Equal("heavy", MuscleGroup.MuscleBands[1].Word);
        Assert.Equal(60.0, MuscleGroup.MuscleBands[2].MinPct.Value);
        Assert.Equal("legs like lead", MuscleGroup.MuscleBands[2].Word);
        Assert.Equal(0.0, MuscleGroup.MuscleBands[3].MinPct.Value);
        Assert.Equal("empty — nothing left in them",
            MuscleGroup.MuscleBands[3].Word);
    }

    [Fact]
    public void TheSoreTablePinsEachBandFloorAndWord()
    {
        // The legs' damage to the ache's words: unremarked under 3, a dull
        // ache, sore with every step, wrecked at the top. The arms and
        // trunk have no damage condition and never read this table with a
        // percent but zero.
        Assert.Equal(4, MuscleGroup.SoreBands.Length);
        Assert.Equal(15.0, MuscleGroup.SoreBands[0].MinPct.Value);
        Assert.Equal("wrecked — everything aches",
            MuscleGroup.SoreBands[0].Word);
        Assert.Equal(8.0, MuscleGroup.SoreBands[1].MinPct.Value);
        Assert.Equal("sore — aching with every step",
            MuscleGroup.SoreBands[1].Word);
        Assert.Equal(3.0, MuscleGroup.SoreBands[2].MinPct.Value);
        Assert.Equal("a dull ache", MuscleGroup.SoreBands[2].Word);
        Assert.Equal(0.0, MuscleGroup.SoreBands[3].MinPct.Value);
        Assert.Null(MuscleGroup.SoreBands[3].Word);
    }

    // --- the bands read [floor, next floor)

    [Fact]
    public void ABandReadsFloorInclusiveNextFloorExclusive()
    {
        // A value reads the first band whose floor it meets: 75 is
        // unremarked and 74.9 is not; 2 is gassed and 1.9 is not; 3 is a
        // dull ache and 2.9 is not; 15 is wrecked and 14.9 is not. Every
        // renderer that maps state to words reads through these lookups,
        // so these edges pin the mapping everywhere prose is generated.
        Assert.Null(MuscleGroup.WindBandOf(ReservePct.Pct(100.0)).Word);
        Assert.Null(MuscleGroup.WindBandOf(ReservePct.Pct(75.0)).Word);
        Assert.Equal("breathing hard",
            MuscleGroup.WindBandOf(ReservePct.Pct(74.999)).Word);
        Assert.Equal("breathing hard",
            MuscleGroup.WindBandOf(ReservePct.Pct(50.0)).Word);
        Assert.Equal("gasping — can't get enough air",
            MuscleGroup.WindBandOf(ReservePct.Pct(49.999)).Word);
        Assert.Equal("gasping — can't get enough air",
            MuscleGroup.WindBandOf(ReservePct.Pct(25.0)).Word);
        Assert.Equal("gassed — nothing left in the lungs",
            MuscleGroup.WindBandOf(ReservePct.Pct(24.999)).Word);
        Assert.Equal("gassed — nothing left in the lungs",
            MuscleGroup.WindBandOf(ReservePct.Pct(2.0)).Word);
        Assert.Equal("empty — every breath burns",
            MuscleGroup.WindBandOf(ReservePct.Pct(1.999)).Word);
        Assert.Equal("empty — every breath burns",
            MuscleGroup.WindBandOf(ReservePct.Pct(0.0)).Word);

        Assert.Equal("strong", MuscleGroup.MuscleBandOf(StrengthPct.Pct(100.0)).Word);
        Assert.Equal("strong", MuscleGroup.MuscleBandOf(StrengthPct.Pct(93.0)).Word);
        Assert.Equal("heavy", MuscleGroup.MuscleBandOf(StrengthPct.Pct(92.999)).Word);
        Assert.Equal("heavy", MuscleGroup.MuscleBandOf(StrengthPct.Pct(75.0)).Word);
        Assert.Equal("legs like lead", MuscleGroup.MuscleBandOf(StrengthPct.Pct(74.999)).Word);
        Assert.Equal("legs like lead", MuscleGroup.MuscleBandOf(StrengthPct.Pct(60.0)).Word);
        Assert.Equal("empty — nothing left in them",
            MuscleGroup.MuscleBandOf(StrengthPct.Pct(59.999)).Word);
        Assert.Equal("empty — nothing left in them",
            MuscleGroup.MuscleBandOf(StrengthPct.Pct(0.0)).Word);

        Assert.Null(MuscleGroup.SoreBandOf(EimdPct.Pct(0.0)).Word);
        Assert.Null(MuscleGroup.SoreBandOf(EimdPct.Pct(2.999)).Word);
        Assert.Equal("a dull ache", MuscleGroup.SoreBandOf(EimdPct.Pct(3.0)).Word);
        Assert.Equal("a dull ache", MuscleGroup.SoreBandOf(EimdPct.Pct(7.999)).Word);
        Assert.Equal("sore — aching with every step",
            MuscleGroup.SoreBandOf(EimdPct.Pct(8.0)).Word);
        Assert.Equal("sore — aching with every step",
            MuscleGroup.SoreBandOf(EimdPct.Pct(14.999)).Word);
        Assert.Equal("wrecked — everything aches",
            MuscleGroup.SoreBandOf(EimdPct.Pct(15.0)).Word);
        Assert.Equal("wrecked — everything aches",
            MuscleGroup.SoreBandOf(EimdPct.Pct(100.0)).Word);
    }

    // --- the structured read

    [Fact]
    public void DescribeFeltReadsTheThreeComponentsOffTheGroupsOwnState()
    {
        // The structured felt read: wind off the group's own tank, muscle
        // off its own strength, sore off the damage handed in. A group's
        // read is data — word and band per component — and the arms and
        // trunk read sore at zero damage however damaged the legs are.
        var legs = new BodyState
        {
            ReserveLegsPct = ReservePct.Pct(80.0),
            StrengthLegsPct = StrengthPct.Pct(80.0),
            EimdPct = EimdPct.Pct(5.0),
        };
        FeltAnswer legsFelt = legs.DescribeFeltOf(GroupKind.Legs);
        Assert.Null(legsFelt.Wind.Word);                    // tank 80: unremarked (75+)
        Assert.Equal(0, legsFelt.Wind.Band);
        Assert.Equal("heavy", legsFelt.Muscle.Word);        // strength 80
        Assert.Equal(1, legsFelt.Muscle.Band);
        Assert.Equal("a dull ache", legsFelt.Sore.Word);    // damage 5
        Assert.Equal(1, legsFelt.Sore.Band);

        var arms = new BodyState
        {
            ReserveArmsPct = ReservePct.Pct(30.0),
            StrengthArmsPct = StrengthPct.Pct(50.0),
            EimdPct = EimdPct.Pct(40.0),
        };
        FeltAnswer armsFelt = arms.DescribeFeltOf(GroupKind.Arms);
        Assert.Equal("gasping — can't get enough air", armsFelt.Wind.Word);
        Assert.Equal(2, armsFelt.Wind.Band);
        Assert.Equal("empty — nothing left in them", armsFelt.Muscle.Word);
        Assert.Equal(3, armsFelt.Muscle.Band);
        Assert.Null(armsFelt.Sore.Word);                    // no damage condition
        Assert.Equal(0, armsFelt.Sore.Band);
    }

    // --- the composition matrix: representative composed outputs

    [Fact]
    public void TheCompleteReportOfAComplainingFreeBodyIsThePositive()
    {
        // Every component its word, positives included: the wind's top band
        // speaks as "fresh", the muscle's as "strong", and the soreness
        // under 3 stays silent — the complete report reads whole.
        Assert.Equal("legs feel fresh and strong", FeltProse.Line(
            Felt(null, 0, "strong", 0, null, 0), FeltPart.Legs));
        Assert.Equal("the grip feels fresh and strong", FeltProse.Line(
            Felt(null, 0, "strong", 0, null, 0), FeltPart.Grip));
        Assert.Equal("the back feels fresh and strong", FeltProse.Line(
            Felt(null, 0, "strong", 0, null, 0), FeltPart.Back));
    }

    [Fact]
    public void TheCompositionGivesEachComplaintItsWordWithTheWorstLeading()
    {
        // Mild complaints phrase soft (feel), severe ones hard (are); the
        // word stands alone at its lead band; the worst component leads and
        // equals keep the vocabulary's own wind, muscle, sore order.
        Assert.Equal("legs feel heavy", FeltProse.Line(
            Felt(null, 0, "heavy", 1, null, 0), FeltPart.Legs));
        Assert.Equal("legs like lead", FeltProse.Line(
            Felt(null, 0, "legs like lead", 2, null, 0), FeltPart.Legs));
        Assert.Equal("breathing hard; legs feel heavy", FeltProse.Line(
            Felt("breathing hard", 1, "heavy", 1, null, 0), FeltPart.Legs));
        Assert.Equal("gasping — can't get enough air; legs feel heavy",
            FeltProse.Line(
                Felt("gasping — can't get enough air", 2, "heavy", 1, null, 0),
                FeltPart.Legs));
        Assert.Equal("gassed — nothing left in the lungs; " +
            "legs are empty — nothing left in them", FeltProse.Line(
                Felt("gassed — nothing left in the lungs", 3,
                    "empty — nothing left in them", 3, null, 0),
                FeltPart.Legs));
        Assert.Equal("legs feel heavy; a dull ache in the legs", FeltProse.Line(
            Felt(null, 0, "heavy", 1, "a dull ache", 1), FeltPart.Legs));
        Assert.Equal("sore — aching with every step; breathing hard; " +
            "legs feel heavy", FeltProse.Line(
                Felt("breathing hard", 1, "heavy", 1,
                    "sore — aching with every step", 2),
                FeltPart.Legs));
        Assert.Equal("legs are empty — nothing left in them; breathing hard",
            FeltProse.Line(
                Felt("breathing hard", 1, "empty — nothing left in them", 3,
                    null, 0), FeltPart.Legs));
    }

    [Fact]
    public void ThePartLinesNameTheirOwnPartAtTheSharedThresholds()
    {
        // The grip and back speak the same tables at the same thresholds,
        // in their own part's words where the table's word names the legs.
        Assert.Equal("the grip is like lead", FeltProse.Line(
            Felt(null, 0, "legs like lead", 2, null, 0), FeltPart.Grip));
        Assert.Equal("the back is empty — nothing left in it; breathing hard",
            FeltProse.Line(
                Felt("breathing hard", 1, "empty — nothing left in them", 3,
                    null, 0), FeltPart.Back));
    }

    // --- the wrecked composite

    [Fact]
    public void TheWreckedCompositeWeavesTheComponentsIntoOneSentence()
    {
        // Soreness at its worst band composes the whole line as one
        // sentence — the ache leading, the muscle woven in, the breath
        // behind it when it complains too.
        Assert.Equal("wrecked — everything aches, though the legs still feel strong",
            FeltProse.Line(
                Felt(null, 0, "strong", 0, "wrecked — everything aches", 3),
                FeltPart.Legs));
        Assert.Equal("wrecked — everything aches, the legs are heavy the whole way, " +
            "breathing hard", FeltProse.Line(
                Felt("breathing hard", 1, "heavy", 1,
                    "wrecked — everything aches", 3), FeltPart.Legs));
        Assert.Equal("wrecked — everything aches, legs like lead on top of it",
            FeltProse.Line(
                Felt(null, 0, "legs like lead", 2, "wrecked — everything aches", 3),
                FeltPart.Legs));
        Assert.Equal("wrecked — everything aches, the legs emptied out besides, " +
            "gasping — can't get enough air", FeltProse.Line(
                Felt("gasping — can't get enough air", 2,
                    "empty — nothing left in them", 3,
                    "wrecked — everything aches", 3), FeltPart.Legs));
    }

    // --- the tank-out shuffles

    [Fact]
    public void TheTankOutShufflesSpeakFeelingNotGauge()
    {
        // The bonk's line: the shuffle in the legs' own words — no fuel
        // figure, no store percent. The variants select by the state's own
        // words, so a given state always shuffles the same words.
        foreach (int Seed in new[] { 0, 1, 2, 3, 7, -4 })
        {
            string Line = FeltProse.ShuffleLine(false, Seed);
            Assert.Contains("shuffl", Line);
            Assert.DoesNotContain("fuel", Line);
            Assert.DoesNotContain("glycogen", Line);
            Assert.DoesNotContain("tank", Line);
        }
        Assert.Equal("the legs have gone hollow — shuffling",
            FeltProse.ShuffleLine(false, 0));
        Assert.Equal("run down to nothing — shuffling",
            FeltProse.ShuffleLine(false, 1));
        Assert.Equal("nothing in the legs but the shuffle",
            FeltProse.ShuffleLine(false, 2));
        Assert.Equal("finished — the legs empty, shuffling on will alone",
            FeltProse.ShuffleLine(true, 0));
        Assert.Equal("empty and done — shuffling", FeltProse.ShuffleLine(true, 1));

        // The state's own words seed the pick: the same felt answer always
        // picks the same variant, whatever the process.
        FeltAnswer Answer = Felt("breathing hard", 1, "heavy", 1, null, 0);
        Assert.Equal(FeltProse.ShuffleLine(false, FeltProse.SeedOf(Answer)),
            FeltProse.ShuffleLine(false, FeltProse.SeedOf(Answer)));
    }

    // --- the morning bank

    [Fact]
    public void TheMorningBankComposesTheWakeStateWithYesterdaysActivity()
    {
        // The marches in the legs, the descent's soreness, and the
        // fresh-and-fed all-clear each have their own voice; the wind's
        // complaint trails when the fuel ceiling held the tanks down
        // overnight.
        Assert.Equal("one march in, and the legs woke heavy; breathing hard",
            FeltProse.MorningLine(
                Felt("breathing hard", 1, "heavy", 1, null, 0),
                new MorningContext(false, 1, false), 6));
        Assert.Equal("the first march is in the legs — they woke heavy; " +
            "breathing hard", FeltProse.MorningLine(
                Felt("breathing hard", 1, "heavy", 1, null, 0),
                new MorningContext(false, 1, false), 7));
        Assert.Equal("two marches in, and the legs woke like lead; breathing hard",
            FeltProse.MorningLine(
                Felt("breathing hard", 1, "legs like lead", 2, null, 0),
                new MorningContext(false, 2, false), 6));
        Assert.Equal("two marches behind them, the legs woke like lead; " +
            "breathing hard", FeltProse.MorningLine(
                Felt("breathing hard", 1, "legs like lead", 2, null, 0),
                new MorningContext(false, 2, false), 7));
        Assert.Equal("3 marches in, and the legs woke empty — nothing left " +
            "in them; breathing hard", FeltProse.MorningLine(
                Felt("breathing hard", 1, "empty — nothing left in them", 3,
                    null, 0), new MorningContext(false, 3, false), 6));

        // The descent's soreness names yesterday's descent; without one the
        // ache speaks alone.
        Assert.Equal("the legs woke with a dull ache from yesterday's descent",
            FeltProse.MorningLine(
                Felt(null, 0, "strong", 0, "a dull ache", 1),
                new MorningContext(true, 0, false), 4));
        Assert.Equal("the legs woke sore from yesterday's descent — " +
            "aching with every step; heavy; breathing hard",
            FeltProse.MorningLine(
                Felt("breathing hard", 1, "heavy", 1,
                    "sore — aching with every step", 2),
                new MorningContext(true, 0, false), 4));
        Assert.Equal("the legs woke with a dull ache",
            FeltProse.MorningLine(
                Felt(null, 0, "strong", 0, "a dull ache", 1),
                new MorningContext(false, 0, false), 4));

        // The all-clear morning: fresh, and fed when the body woke fed.
        Assert.Equal("woke fresh and fed — legs feel fresh and strong",
            FeltProse.MorningLine(
                Felt(null, 0, "strong", 0, null, 0),
                new MorningContext(false, 0, true), 0));
        Assert.Equal("woke fresh — legs feel fresh and strong",
            FeltProse.MorningLine(
                Felt(null, 0, "strong", 0, null, 0),
                new MorningContext(false, 0, false), 2));
        Assert.Equal("morning found the legs fresh and strong, breakfast on",
            FeltProse.MorningLine(
                Felt(null, 0, "strong", 0, null, 0),
                new MorningContext(false, 0, true), 1));

        // Nothing special to say: the plain line serves.
        Assert.Equal("legs feel heavy", FeltProse.MorningLine(
            Felt(null, 0, "heavy", 1, null, 0),
            new MorningContext(false, 0, false), 9));
    }

    [Fact]
    public void TheMorningPickIsDeterministicInTheDaySeed()
    {
        // The same day always wakes to the same words; no wall clock, no
        // language model — the seed is the day and the pick is arithmetic.
        FeltAnswer Answer = Felt("breathing hard", 1, "heavy", 1, null, 0);
        var Context = new MorningContext(false, 1, false);
        Assert.Equal(FeltProse.MorningLine(Answer, Context, 6),
            FeltProse.MorningLine(Answer, Context, 6));
        Assert.Equal(FeltProse.MorningLine(Answer, Context, 6),
            FeltProse.MorningLine(Answer, Context, 8));   // even days agree
        Assert.Equal(FeltProse.MorningLine(Answer, Context, 7),
            FeltProse.MorningLine(Answer, Context, 9));   // odd days agree
    }

    // --- the old single-band pins, re-derived

    [Fact]
    public void TheRegeneratedMorningsReadTheirComposition()
    {
        // The three march days' measured morning strengths (the timeline's
        // 06:00 strength column, day 1 through the morning after day 3) and
        // the words each now renders. The same numbers the single-band
        // table once graded now compose from all three components.
        Assert.Equal("legs feel fresh and strong", new BodyState
        {
            StrengthLegsPct = StrengthPct.Pct(100.0),   // day-1 morning, 100.0%
        }.FeltLineOf(GroupKind.Legs));
        Assert.Equal("legs feel heavy", new BodyState
        {
            StrengthLegsPct = StrengthPct.Pct(81.7),    // day-2 morning, 81.7%
        }.FeltLineOf(GroupKind.Legs));
        Assert.Equal("legs like lead", new BodyState
        {
            StrengthLegsPct = StrengthPct.Pct(71.4),    // day-3 morning, 71.4%
        }.FeltLineOf(GroupKind.Legs));
        Assert.Equal("legs like lead", new BodyState
        {
            StrengthLegsPct = StrengthPct.Pct(65.6),    // the morning after day 3, 65.6%
        }.FeltLineOf(GroupKind.Legs));
    }

    [Fact]
    public void TheBodyPartLinesRideTheSameComponents()
    {
        // One vocabulary for every felt word: the grip and back lines read
        // the same component tables, named for the part, off the group's
        // own tank and strength. With the tank full the wind is
        // unremarked, so a fresh body reads the all-clear; the lower
        // strengths speak their band.
        var arms = new BodyState { StrengthArmsPct = StrengthPct.Pct(100.0) };
        var trunk = new BodyState { StrengthTrunkPct = StrengthPct.Pct(80.0) };
        Assert.Equal("the grip feels fresh and strong",
            arms.FeltLineOf(GroupKind.Arms));
        Assert.Equal("the back feels heavy", trunk.FeltLineOf(GroupKind.Trunk));
        arms = new BodyState
        {
            StrengthArmsPct = StrengthPct.Pct(65.0),
            ReserveArmsPct = ReservePct.Pct(100.0),
        };
        trunk = new BodyState
        {
            StrengthTrunkPct = StrengthPct.Pct(45.0),
            ReserveTrunkPct = ReservePct.Pct(100.0),
        };
        Assert.Equal("the grip is like lead", arms.FeltLineOf(GroupKind.Arms));
        Assert.Equal("the back is empty — nothing left in it",
            trunk.FeltLineOf(GroupKind.Trunk));
    }

    [Fact]
    public void AWeakGroupIsReportedAsWeakNotTiredAndNeverAsAGauge()
    {
        // The vocabulary rule: the words sound like feeling, not a gauge.
        // No band word says "weak" (lost force renders as the carry figure
        // and the refusals), and none names a meter.
        var tired = new BodyState { ReserveLegsPct = ReservePct.Pct(20.0) };
        var weak = new BodyState { StrengthLegsPct = StrengthPct.Pct(25.0) };
        string tiredLine = tired.FeltLineOf(GroupKind.Legs);
        string weakLine = weak.FeltLineOf(GroupKind.Legs);
        foreach (string Line in new[] { tiredLine, weakLine })
        {
            Assert.DoesNotContain("weak", Line);
            Assert.DoesNotContain("percent", Line);
            Assert.DoesNotContain("reserve", Line);
            Assert.DoesNotContain("glycogen", Line);
        }
        Assert.Contains("legs", weakLine);
        Assert.Equal("gassed — nothing left in the lungs", tiredLine);
    }

    [Fact]
    public void TheCapabilityLineNamesPartsOnlyAtTheirWorstBand()
    {
        // The capability line names a body part only when one of its
        // components bottoms out — the higher bands' part words belong to
        // the bench's per-group lines — and never repeats the legs' line.
        var fresh = new BodyState();
        Assert.DoesNotContain("grip", fresh.CapabilityReport());
        Assert.DoesNotContain("back", fresh.CapabilityReport());

        // The arms' strength emptied names the grip; the arms' tank held at
        // a middle band does not.
        var muscleEmpty = new BodyState
        {
            StrengthArmsPct = StrengthPct.Pct(30.0),
            StrengthTrunkPct = StrengthPct.Pct(40.0),
            StrengthLegsPct = StrengthPct.Pct(95.0),
        };
        string weakLine = muscleEmpty.CapabilityReport();
        Assert.Contains("grip", weakLine);
        Assert.Contains("back", weakLine);
        Assert.Equal("the grip is empty — nothing left in it",
            muscleEmpty.FeltLineOf(GroupKind.Arms));

        var windMiddle = new BodyState
        {
            ReserveArmsPct = ReservePct.Pct(40.0),
            StrengthArmsPct = StrengthPct.Pct(100.0),
        };
        Assert.DoesNotContain("grip", windMiddle.CapabilityReport());
    }

    // --- the acute now-states still lead the legs' line

    [Fact]
    public void TheAcuteNowStatesOverrideTheComposedLine()
    {
        // Out of fuel, empty past the exhaustion threshold, and the held
        // pace cap are now-states, not cumulative ones: they override the
        // composed prose the way they always have.
        var bonk = new Body(new BodyState
        {
            GlycogenStorePct = GlycogenPct.Pct(15.0),
            StrengthLegsPct = StrengthPct.Pct(50.0),
        });
        string bonkLine = bonk.LegsFelt;
        Assert.Contains("shuffl", bonkLine);

        var bonkExhausted = new Body(new BodyState
        {
            GlycogenStorePct = GlycogenPct.Pct(15.0),
            ExhaustedLegs = true,
        });
        Assert.Equal("finished — the legs empty, shuffling on will alone",
            bonkExhausted.LegsFelt);
    }

    /// <summary>A felt answer for the composition pins: the components as
    /// the tables read them, constructed directly.</summary>
    private static FeltAnswer Felt(string? Wind, int WindBand, string Muscle,
        int MuscleBand, string? Sore, int SoreBand)
        => new(new FeltComponent(Wind, WindBand),
            new FeltComponent(Muscle, MuscleBand),
            new FeltComponent(Sore, SoreBand));
}
