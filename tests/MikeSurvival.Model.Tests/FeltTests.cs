using MikeSurvival.Model;
using Xunit;

namespace MikeSurvival.Model.Tests;

/// <summary>The three-component felt vocabulary: the wind, muscle, and sore
/// band tables, the band-boundary lookups, and the composition of a group's
/// felt read into prose with deterministic variant selection. The wind keys
/// on the draw above the group's own line, not on the tank.</summary>
public class FeltTests
{
    // --- the component tables

    [Fact]
    public void TheWindTablePinsEachBandFloorAndWord()
    {
        // The wind bands: silent at or under the limit, "breathing hard"
        // from 0.25 W, "gasping" from 1.5 W, "breathless" from 3 W, and
        // "starved of air" from 5 W.
        Assert.Equal(5, MuscleGroup.BreathBands.Length);
        Assert.Equal(0.0, MuscleGroup.BreathBands[0].MinDrainWatts.Value);
        Assert.Null(MuscleGroup.BreathBands[0].Word);
        Assert.Equal(0.25, MuscleGroup.BreathBands[1].MinDrainWatts.Value);
        Assert.Equal("breathing hard", MuscleGroup.BreathBands[1].Word);
        Assert.Equal(1.5, MuscleGroup.BreathBands[2].MinDrainWatts.Value);
        Assert.Equal("gasping — can't get enough air",
            MuscleGroup.BreathBands[2].Word);
        Assert.Equal(3.0, MuscleGroup.BreathBands[3].MinDrainWatts.Value);
        Assert.Equal("breathless — can't fill the lungs",
            MuscleGroup.BreathBands[3].Word);
        Assert.Equal(5.0, MuscleGroup.BreathBands[4].MinDrainWatts.Value);
        Assert.Equal("starved of air — every breath burns", MuscleGroup.BreathBands[4].Word);
    }

    [Fact]
    public void TheMuscleTablePinsEachBandFloorAndWord()
    {
        // The muscle bands: strong near-full, heavy, like lead, spent at the
        // bottom. A low tank's weakness reads here too; the wind channel only
        // breathes.
        Assert.Equal(4, MuscleGroup.MuscleBands.Length);
        Assert.Equal(93.0, MuscleGroup.MuscleBands[0].MinPct.Value);
        Assert.Equal("strong", MuscleGroup.MuscleBands[0].Word);
        Assert.Equal(75.0, MuscleGroup.MuscleBands[1].MinPct.Value);
        Assert.Equal("heavy", MuscleGroup.MuscleBands[1].Word);
        Assert.Equal(60.0, MuscleGroup.MuscleBands[2].MinPct.Value);
        Assert.Equal("legs like lead", MuscleGroup.MuscleBands[2].Word);
        Assert.Equal(0.0, MuscleGroup.MuscleBands[3].MinPct.Value);
        Assert.Equal("spent — nothing left in them",
            MuscleGroup.MuscleBands[3].Word);
    }

    [Fact]
    public void TheSoreTablePinsEachBandFloorAndWord()
    {
        // The legs' damage bands: unremarked under 3, a dull ache from 3,
        // sore from 8, wrecked from 15. The arms and the back carry no damage.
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

    // --- band boundaries

    [Fact]
    public void ABandReadsFloorInclusiveNextFloorExclusive()
    {
        // A drain rate reads the highest band whose floor it meets: 0.2 W
        // is unremarked and 0.3 is not; 1.4 is breathing hard and 1.6 is
        // not; 5 is empty and 4.9 is not. Negative rates read the
        // unremarked floor-0 band.
        Assert.Null(MuscleGroup.BreathBandOf(PowerW.FromRaw(-3.0)).Word);
        Assert.Null(MuscleGroup.BreathBandOf(PowerW.FromRaw(0.0)).Word);
        Assert.Null(MuscleGroup.BreathBandOf(PowerW.FromRaw(0.2)).Word);
        Assert.Equal("breathing hard",
            MuscleGroup.BreathBandOf(PowerW.FromRaw(0.25)).Word);
        Assert.Equal("breathing hard",
            MuscleGroup.BreathBandOf(PowerW.FromRaw(1.4)).Word);
        Assert.Equal("gasping — can't get enough air",
            MuscleGroup.BreathBandOf(PowerW.FromRaw(1.5)).Word);
        Assert.Equal("gasping — can't get enough air",
            MuscleGroup.BreathBandOf(PowerW.FromRaw(2.9)).Word);
        Assert.Equal("breathless — can't fill the lungs",
            MuscleGroup.BreathBandOf(PowerW.FromRaw(3.0)).Word);
        Assert.Equal("breathless — can't fill the lungs",
            MuscleGroup.BreathBandOf(PowerW.FromRaw(4.9)).Word);
        Assert.Equal("starved of air — every breath burns",
            MuscleGroup.BreathBandOf(PowerW.FromRaw(5.0)).Word);
        Assert.Equal("starved of air — every breath burns",
            MuscleGroup.BreathBandOf(PowerW.FromRaw(20.0)).Word);

        Assert.Equal("strong", MuscleGroup.MuscleBandOf(StrengthPct.Pct(100.0)).Word);
        Assert.Equal("strong", MuscleGroup.MuscleBandOf(StrengthPct.Pct(93.0)).Word);
        Assert.Equal("heavy", MuscleGroup.MuscleBandOf(StrengthPct.Pct(92.999)).Word);
        Assert.Equal("heavy", MuscleGroup.MuscleBandOf(StrengthPct.Pct(75.0)).Word);
        Assert.Equal("legs like lead", MuscleGroup.MuscleBandOf(StrengthPct.Pct(74.999)).Word);
        Assert.Equal("legs like lead", MuscleGroup.MuscleBandOf(StrengthPct.Pct(60.0)).Word);
        Assert.Equal("spent — nothing left in them",
            MuscleGroup.MuscleBandOf(StrengthPct.Pct(59.999)).Word);
        Assert.Equal("spent — nothing left in them",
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

    // --- the above-limit drain record
    [Fact]
    public void TheDrainRecordReadsTheLastTicksAboveLimitLine()
    {
        // The wind channel's input: the group's share of the last tick's
        // effort above its own limit, in watts, positive part.
        var body = new Body(new BodyState());
        var inputs = new SimInputs
        {
            SpeedMps = SpeedMps.Create(Meter.Create(1.4), Second.Create(1.0)),
            GradePct = GradePct.Pct(15.0),
            LoadKg = LoadKg.From(Kilogram.Create(25.0)),
            HourOfDay = HourOfDay.Hours(11.0),
        };
        body.TakeStep(inputs, WorldHours.FromRaw(1.0 / 60.0));
        Assert.True(body.State.AboveLimitDrainWattsOf(GroupKind.Legs).Value > 0.0,
            "a steep loaded march draws above the legs' line");

        body.TakeStep(new SimInputs { HourOfDay = HourOfDay.Hours(11.0) },
            WorldHours.FromRaw(1.0 / 60.0));
        Assert.Equal(0.0, body.State.AboveLimitDrainWattsOf(GroupKind.Legs).Value);

        var sleepingInputs = new SimInputs { Sleeping = true };
        body.TakeStep(sleepingInputs, WorldHours.FromRaw(1.0 / 60.0));
        Assert.Equal(0.0, body.State.AboveLimitDrainWattsOf(GroupKind.Legs).Value);
    }

    [Fact]
    public void TheWindKeyIsTheDrainRateNotTheTank()
    {
        // A fuel-depleted tank is not breathlessness: a low tank with no
        // above-limit draw reads the wind silent.
        var body = new Body(new BodyState
        {
            ReserveLegsPct = ReserveTankPct.Pct(30.0),
            StrengthLevelLegsPct = StrengthPct.Pct(90.0),
        });
        Assert.Equal(0.0, body.State.AboveLimitDrainWattsOf(GroupKind.Legs).Value);
        FeltAnswer feltAnswer = body.State.DescribeFeltOf(GroupKind.Legs);
        Assert.Null(feltAnswer.Breath.Word);                        // no draw, no breathlessness
        Assert.Equal(0, feltAnswer.Breath.Band);
        Assert.Equal("heavy", feltAnswer.Muscle.Word);            // the strength's own word

        // The same tank drawn above the line breathes: the drain record set,
        // the wind word from the drain's band.
        body.TakeStep(new SimInputs
        {
            SpeedMps = SpeedMps.Create(Meter.Create(1.4), Second.Create(1.0)),
            GradePct = GradePct.Pct(15.0),
            LoadKg = LoadKg.From(Kilogram.Create(25.0)),
            HourOfDay = HourOfDay.Hours(11.0),
        }, WorldHours.FromRaw(1.0 / 60.0));
        PowerW drainWatts = body.State.AboveLimitDrainWattsOf(GroupKind.Legs);
        Assert.True(drainWatts.Value > 0.0);
        Assert.Equal(MuscleGroup.BreathBandOf(drainWatts).Word,
            body.State.DescribeFeltOf(GroupKind.Legs).Breath.Word);
    }

    // --- the structured read

    [Fact]
    public void DescribeFeltReadsTheThreeComponentsOffTheGroupsOwnState()
    {
        // The structured felt read: wind off the above-limit drain record,
        // muscle off the strength, sore off the damage handed in. The arms
        // and back read sore at zero damage however damaged the legs are.
        var legs = new BodyState
        {
            StrengthLevelLegsPct = StrengthPct.Pct(80.0),
            EimdPct = EimdPct.Pct(5.0),
        };
        legs.Legs.WriteAboveLimitDrainWatts(PowerW.FromRaw(0.6));
        FeltAnswer legsFelt = legs.DescribeFeltOf(GroupKind.Legs);
        Assert.Equal("breathing hard", legsFelt.Breath.Word); // 0.6 W draw
        Assert.Equal(1, legsFelt.Breath.Band);
        Assert.Equal("heavy", legsFelt.Muscle.Word);        // strength 80
        Assert.Equal(1, legsFelt.Muscle.Band);
        Assert.Equal("a dull ache", legsFelt.Sore.Word);    // damage 5
        Assert.Equal(1, legsFelt.Sore.Band);

        var arms = new BodyState
        {
            StrengthLevelArmsPct = StrengthPct.Pct(50.0),
            EimdPct = EimdPct.Pct(40.0),
        };
        arms.Arms.WriteAboveLimitDrainWatts(PowerW.FromRaw(2.0));
        FeltAnswer armsFelt = arms.DescribeFeltOf(GroupKind.Arms);
        Assert.Equal("gasping — can't get enough air", armsFelt.Breath.Word);
        Assert.Equal(2, armsFelt.Breath.Band);
        Assert.Equal("spent — nothing left in them", armsFelt.Muscle.Word);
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
        // under 3 stays silent.
        Assert.Equal("legs feel fresh and strong", FeltProse.Line(
            BuildFelt(null, 0, "strong", 0, null, 0), FeltPart.Legs, 0));
        Assert.Equal("the legs feel fresh and strong", FeltProse.Line(
            BuildFelt(null, 0, "strong", 0, null, 0), FeltPart.Legs, 1));
        Assert.Equal("the grip feels fresh and strong", FeltProse.Line(
            BuildFelt(null, 0, "strong", 0, null, 0), FeltPart.Grip, 7));
        Assert.Equal("the back feels fresh and strong", FeltProse.Line(
            BuildFelt(null, 0, "strong", 0, null, 0), FeltPart.Back, 7));
    }

    [Fact]
    public void TheCompositionGivesEachComplaintItsWordWithTheWorstLeading()
    {
        // Mild complaints phrase soft (feel), severe ones hard (are); the
        // worst component leads and equals keep the wind, muscle, sore order.
        Assert.Equal("legs feel heavy", FeltProse.Line(
            BuildFelt(null, 0, "heavy", 1, null, 0), FeltPart.Legs, 0));
        Assert.Equal("legs like lead", FeltProse.Line(
            BuildFelt(null, 0, "legs like lead", 2, null, 0), FeltPart.Legs, 0));
        Assert.Equal("breathing hard; legs feel heavy", FeltProse.Line(
            BuildFelt("breathing hard", 1, "heavy", 1, null, 0), FeltPart.Legs, 0));
        Assert.Equal("gasping — can't get enough air; legs feel heavy",
            FeltProse.Line(
                BuildFelt("gasping — can't get enough air", 2, "heavy", 1, null, 0),
                FeltPart.Legs, 0));
        Assert.Equal("breathless — can't fill the lungs; " +
            "the legs are spent — nothing left in them", FeltProse.Line(
                BuildFelt("breathless — can't fill the lungs", 3,
                    "spent — nothing left in them", 3, null, 0),
                FeltPart.Legs, 0));
        Assert.Equal("legs feel heavy; a dull ache in the legs", FeltProse.Line(
            BuildFelt(null, 0, "heavy", 1, "a dull ache", 1), FeltPart.Legs, 0));
        Assert.Equal("sore — aching with every step; breathing hard; " +
            "legs feel heavy", FeltProse.Line(
                BuildFelt("breathing hard", 1, "heavy", 1,
                    "sore — aching with every step", 2),
                FeltPart.Legs, 0));
        Assert.Equal("the legs are spent — nothing left in them; breathing hard",
            FeltProse.Line(
                BuildFelt("breathing hard", 1, "spent — nothing left in them", 3,
                    null, 0), FeltPart.Legs, 0));
    }

    [Fact]
    public void TheSeedVariesPerRowSoConsecutiveRowsDrawDifferentPhrasings()
    {
        // Within a band the bank holds variant phrasings, and the seed picks
        // among them: the same state always speaks the same words.
        FeltAnswer heavyAnswer = BuildFelt(null, 0, "heavy", 1, null, 0);
        Assert.Equal("legs feel heavy", FeltProse.Line(heavyAnswer, FeltPart.Legs, 0));
        Assert.Equal("the legs are heavy", FeltProse.Line(heavyAnswer, FeltPart.Legs, 1));
        Assert.Equal("legs heavy under me", FeltProse.Line(heavyAnswer, FeltPart.Legs, 2));
        Assert.Equal("legs feeling their day", FeltProse.Line(heavyAnswer, FeltPart.Legs, 3));
        Assert.Equal(FeltProse.Line(heavyAnswer, FeltPart.Legs, 11),
            FeltProse.Line(heavyAnswer, FeltPart.Legs, 11));   // the same state, the same words

        // The wind's variants.
        FeltAnswer windyAnswer = BuildFelt("breathing hard", 1, "heavy", 1, null, 0);
        Assert.Equal("the breath running hard; the legs are heavy",
            FeltProse.Line(windyAnswer, FeltPart.Legs, 1));

        // The lead band's variants.
        FeltAnswer leadAnswer = BuildFelt(null, 0, "legs like lead", 2, null, 0);
        Assert.Equal("the legs drag like lead", FeltProse.Line(leadAnswer, FeltPart.Legs, 1));
        Assert.Equal("lead all through the legs", FeltProse.Line(leadAnswer, FeltPart.Legs, 2));

        // The sore band's variants.
        FeltAnswer achingAnswer = BuildFelt(null, 0, "strong", 0, "a dull ache", 1);
        Assert.Equal("a dull ache sitting in the legs",
            FeltProse.Line(achingAnswer, FeltPart.Legs, 1));
    }

    [Fact]
    public void ThePartLinesNameTheirOwnPartAtTheSharedThresholds()
    {
        // The grip and back speak the same tables at the same thresholds,
        // in their own part's words.
        Assert.Equal("the grip is like lead", FeltProse.Line(
            BuildFelt(null, 0, "legs like lead", 2, null, 0), FeltPart.Grip, 3));
        Assert.Equal("the back is spent — nothing left in it; breathing hard",
            FeltProse.Line(
                BuildFelt("breathing hard", 1, "spent — nothing left in them", 3,
                    null, 0), FeltPart.Back, 3));
    }

    // --- the wrecked composite

    [Fact]
    public void TheWreckedCompositeWeavesTheComponentsIntoOneSentence()
    {
        // Soreness at its worst band composes the whole line as one
        // sentence: the ache leading, the muscle woven in, the breath
        // behind it when it complains too.
        Assert.Equal("wrecked — everything aches, though the legs still feel strong",
            FeltProse.Line(
                BuildFelt(null, 0, "strong", 0, "wrecked — everything aches", 3),
                FeltPart.Legs, 0));
        Assert.Equal("wrecked — everything aches, the legs are heavy the whole way, " +
            "breathing hard", FeltProse.Line(
                BuildFelt("breathing hard", 1, "heavy", 1,
                    "wrecked — everything aches", 3), FeltPart.Legs, 1));
        Assert.Equal("wrecked — everything aches, legs like lead on top of it",
            FeltProse.Line(
                BuildFelt(null, 0, "legs like lead", 2, "wrecked — everything aches", 3),
                FeltPart.Legs, 1));
        Assert.Equal("wrecked — everything aches, the legs emptied out besides, " +
            "gasping — can't get enough air", FeltProse.Line(
                BuildFelt("gasping — can't get enough air", 2,
                    "spent — nothing left in them", 3,
                    "wrecked — everything aches", 3), FeltPart.Legs, 1));
    }

    // --- the out-of-fuel lines

    [Fact]
    public void TheTankOutLinesSpeakFeelingNotGauge()
    {
        // The out-of-fuel line speaks feeling, not gauge: no fuel figure,
        // no store percent, and the variants select by the state's numbers.
        foreach (int seed in new[] { 0, 1, 2, 3, 7, -4 })
        {
            string lineText = FeltProse.OutOfFuelLine(false, seed);
            Assert.Contains("slow walk", lineText);
            Assert.DoesNotContain("fuel", lineText);
            Assert.DoesNotContain("glycogen", lineText);
            Assert.DoesNotContain("tank", lineText);
        }
        Assert.Equal("the legs have gone hollow — a slow walk",
            FeltProse.OutOfFuelLine(false, 0));
        Assert.Equal("run down to nothing — a slow walk",
            FeltProse.OutOfFuelLine(false, 1));
        Assert.Equal("nothing in the legs but a slow walk",
            FeltProse.OutOfFuelLine(false, 2));
        Assert.Equal("finished — the legs worn out, dragging on will alone",
            FeltProse.OutOfFuelLine(true, 0));
        Assert.Equal("out of fuel and done — a slow walk", FeltProse.OutOfFuelLine(true, 1));
    }

    // --- the morning bank

    [Fact]
    public void TheMorningBankComposesTheWakeStateWithYesterdaysActivity()
    {
        // The marches in the legs, the descent's soreness, and the
        // fresh-and-fed all-clear each have their own voice; the wake is
        // rest, so the wind's channel is silent.
        Assert.Equal("one march in, and the legs woke heavy",
            FeltProse.MorningLine(
                BuildFelt(null, 0, "heavy", 1, null, 0),
                new MorningContext(true, false, 1, false), 0));
        Assert.Equal("the first march is in the legs — they woke heavy",
            FeltProse.MorningLine(
                BuildFelt(null, 0, "heavy", 1, null, 0),
                new MorningContext(true, false, 1, false), 1));
        Assert.Equal("two marches in, and the legs woke like lead",
            FeltProse.MorningLine(
                BuildFelt(null, 0, "legs like lead", 2, null, 0),
                new MorningContext(true, false, 2, false), 0));
        Assert.Equal("two marches behind them, the legs woke like lead",
            FeltProse.MorningLine(
                BuildFelt(null, 0, "legs like lead", 2, null, 0),
                new MorningContext(true, false, 2, false), 1));
        Assert.Equal("3 marches in, and the legs woke spent — nothing left in them",
            FeltProse.MorningLine(
                BuildFelt(null, 0, "spent — nothing left in them", 3, null, 0),
                new MorningContext(true, false, 3, false), 0));

        // The descent's soreness names yesterday's descent; without one the
        // ache speaks alone.
        Assert.Equal("the legs woke with a dull ache from yesterday's descent",
            FeltProse.MorningLine(
                BuildFelt(null, 0, "strong", 0, "a dull ache", 1),
                new MorningContext(true, true, 0, false), 0));
        Assert.Equal("the legs woke sore from yesterday's descent — " +
            "aching with every step; heavy",
            FeltProse.MorningLine(
                BuildFelt(null, 0, "heavy", 1,
                    "sore — aching with every step", 2),
                new MorningContext(true, true, 0, false), 0));
        Assert.Equal("the legs woke with a dull ache",
            FeltProse.MorningLine(
                BuildFelt(null, 0, "strong", 0, "a dull ache", 1),
                new MorningContext(true, false, 0, false), 0));

        // The all-clear morning: fresh, and fed when the body woke fed.
        Assert.Equal("woke fresh and fed — legs feel fresh and strong",
            FeltProse.MorningLine(
                BuildFelt(null, 0, "strong", 0, null, 0),
                new MorningContext(false, false, 0, true), 0));
        Assert.Equal("woke fresh — legs feel fresh and strong",
            FeltProse.MorningLine(
                BuildFelt(null, 0, "strong", 0, null, 0),
                new MorningContext(false, false, 0, false), 0));
        Assert.Equal("morning found the legs fresh and strong, breakfast on",
            FeltProse.MorningLine(
                BuildFelt(null, 0, "strong", 0, null, 0),
                new MorningContext(false, false, 0, true), 1));

        // Nothing special to say: the plain line serves.
        Assert.Equal("legs feel heavy", FeltProse.MorningLine(
            BuildFelt(null, 0, "heavy", 1, null, 0),
            new MorningContext(false, false, 0, false), 0));
    }

    [Fact]
    public void TheFirstMorningNamesNoYesterday()
    {
        // Day 1 has no yesterday: a waking soreness or a march count in the
        // context cannot draw the yesterday slots.
        Assert.Equal("the legs woke with a dull ache",
            FeltProse.MorningLine(
                BuildFelt(null, 0, "strong", 0, "a dull ache", 1),
                new MorningContext(false, true, 0, false), 0));
        Assert.Equal("woke fresh — legs feel fresh and strong",
            FeltProse.MorningLine(
                BuildFelt(null, 0, "strong", 0, null, 0),
                new MorningContext(false, true, 1, false), 0));
    }

    [Fact]
    public void TheMorningPickIsDeterministicInTheStateSeed()
    {
        // The pick is arithmetic on the state's own numbers.
        FeltAnswer answer = BuildFelt(null, 0, "heavy", 1, null, 0);
        var context = new MorningContext(true, false, 1, false);
        Assert.Equal(FeltProse.MorningLine(answer, context, 4),
            FeltProse.MorningLine(answer, context, 4));
    }

    // --- the morning pins

    [Fact]
    public void TheRegeneratedMorningsReadTheirComposition()
    {
        // The three march days' measured morning strengths (the timeline's
        // 06:00 strength column, day 1 through the morning after day 3).
        Assert.Equal("legs feel fresh and strong", new BodyState
        {
            StrengthLevelLegsPct = StrengthPct.Pct(100.0),   // day-1 morning, 100.0%
        }.FeltLineOf(GroupKind.Legs));
        Assert.Equal("legs feeling their day", new BodyState
        {
            StrengthLevelLegsPct = StrengthPct.Pct(81.7),    // day-2 morning, 81.7%
        }.FeltLineOf(GroupKind.Legs));
        Assert.Equal("the legs drag like lead", new BodyState
        {
            StrengthLevelLegsPct = StrengthPct.Pct(71.4),    // day-3 morning, 71.4%
        }.FeltLineOf(GroupKind.Legs));
        Assert.Equal("lead all through the legs", new BodyState
        {
            StrengthLevelLegsPct = StrengthPct.Pct(65.6),    // the morning after day 3, 65.6%
        }.FeltLineOf(GroupKind.Legs));
    }

    [Fact]
    public void TheBodyPartLinesRideTheSameComponents()
    {
        // One vocabulary for every felt word: the grip and back lines read
        // the same component tables, named for the part.
        var arms = new BodyState { StrengthLevelArmsPct = StrengthPct.Pct(100.0) };
        var back = new BodyState { StrengthLevelBackPct = StrengthPct.Pct(80.0) };
        Assert.Equal("the grip feels fresh and strong",
            arms.FeltLineOf(GroupKind.Arms));
        Assert.Equal("the back feels heavy", back.FeltLineOf(GroupKind.Back));
        arms = new BodyState
        {
            StrengthLevelArmsPct = StrengthPct.Pct(65.0),
            ReserveArmsPct = ReserveTankPct.Pct(100.0),
        };
        back = new BodyState
        {
            StrengthLevelBackPct = StrengthPct.Pct(45.0),
            ReserveBackPct = ReserveTankPct.Pct(100.0),
        };
        Assert.Equal("the grip is like lead", arms.FeltLineOf(GroupKind.Arms));
        Assert.Equal("the back is spent — nothing left in it",
            back.FeltLineOf(GroupKind.Back));
    }

    [Fact]
    public void AWeakGroupIsReportedAsWeakNotTiredAndNeverAsAGauge()
    {
        // The words sound like feeling, not a gauge: no band word says
        // "weak", and none names a meter.
        var weak = new BodyState { StrengthLevelLegsPct = StrengthPct.Pct(25.0) };
        string weakLine = weak.FeltLineOf(GroupKind.Legs);
        Assert.DoesNotContain("weak", weakLine);
        Assert.DoesNotContain("percent", weakLine);
        Assert.DoesNotContain("reserve", weakLine);
        Assert.DoesNotContain("glycogen", weakLine);
        Assert.Contains("legs", weakLine);
    }

    [Fact]
    public void TheCapabilityLineNamesPartsOnlyAtTheirWorstBand()
    {
        // The capability line names a body part only when one of its
        // components bottoms out.
        var fresh = new BodyState();
        Assert.DoesNotContain("grip", fresh.CapabilityReport());
        Assert.DoesNotContain("back", fresh.CapabilityReport());

        // The arms' strength emptied names the grip; the arms' tank held at
        // a middle band does not.
        var muscleEmpty = new BodyState
        {
            StrengthLevelArmsPct = StrengthPct.Pct(30.0),
            StrengthLevelBackPct = StrengthPct.Pct(40.0),
            StrengthLevelLegsPct = StrengthPct.Pct(95.0),
        };
        string weakLine = muscleEmpty.CapabilityReport();
        Assert.Contains("grip", weakLine);
        Assert.Contains("back", weakLine);
        Assert.Equal("the grip is spent — nothing left in it",
            muscleEmpty.FeltLineOf(GroupKind.Arms));

        var windMiddle = new BodyState
        {
            ReserveArmsPct = ReserveTankPct.Pct(40.0),
            StrengthLevelArmsPct = StrengthPct.Pct(100.0),
        };
        Assert.DoesNotContain("grip", windMiddle.CapabilityReport());
    }

    // --- the acute now-states still lead the legs' line

    [Fact]
    public void TheAcuteNowStatesOverrideTheComposedLine()
    {
        // Out of fuel, empty past the exhaustion threshold, and the held
        // pace cap are now-states that override the composed prose.
        var outOfFuel = new Body(new BodyState
        {
            GlycogenStorePct = GlycogenPct.Pct(15.0),
            StrengthLevelLegsPct = StrengthPct.Pct(50.0),
        });
        string outOfFuelLine = outOfFuel.GetStatus().LegsFelt;
        Assert.Contains("slow walk", outOfFuelLine);

        var outOfFuelExhausted = new Body(new BodyState
        {
            GlycogenStorePct = GlycogenPct.Pct(15.0),
            ExhaustedLegs = true,
        });
        Assert.Equal("finished — the legs worn out, dragging on will alone",
            outOfFuelExhausted.GetStatus().LegsFelt);
    }

    /// <summary>A felt answer for the composition pins: the components as
    /// the tables read them, constructed directly.</summary>
    private static FeltAnswer BuildFelt(string? breath, int breathBand, string muscle,
        int muscleBand, string? sore, int soreBand)
        => new(new FeltComponent(breath, breathBand),
            new FeltComponent(muscle, muscleBand),
            new FeltComponent(sore, soreBand));
}