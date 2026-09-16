using MikeSurvival.Model;
using Xunit;

namespace MikeSurvival.Model.Tests;

/// <summary>The three-component felt vocabulary. The tables ARE the design:
/// the wind off the group's above-limit drain rate, the muscle off its
/// strength, the sore off the legs' descent damage — each a pinned mapping
/// to the words that sound like feeling, not a gauge. The wind keys on the
/// draw above the group's own line, not on the tank: a low tank walking
/// gently is weakness (the muscle channel's word), a low tank at rest is
/// silence, and breathlessness is the effort above the line — easing to
/// silence at rest and sleep, where the drain is zero. The composition
/// renders a group's structured felt read (<see cref="FeltAnswer"/>) as
/// the hiker's prose; the bank holds within-band variants picked per row
/// by the state's own numbers, and the special voices — the morning rows,
/// the out-of-fuel lines, the wrecked composite — select deterministically.
/// These pins hold every band boundary and word, the composition matrix's
/// representative outputs, and the morning strengths the graded prose must
/// track.</summary>
public class FeltTests
{
    // --- the component tables: every band boundary and word

    [Fact]
    public void TheWindTablePinsEachBandFloorAndWord()
    {
        // The above-limit drain rate's bands, a phrasing calibration [D]:
        // silent at or under the limit, "breathing hard" from a 0.25 W draw
        // (the steady loaded-march draw runs 0.6-0.8 W), "gasping" from
        // 1.5 W (the climb's draw), "breathless" from 3 W, and "starved of air" from
        // 5 W — the draw that empties a full legs tank inside the hour.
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
        // The strength's percent to the legs' words: strong near-full, heavy
        // after a day's work, like lead in the middle, empty at the bottom.
        // The low tank's weakness reads here too: the muscle channel is
        // where weakness is spoken, the wind channel only breathes.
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
        // The legs' damage to the ache's words: unremarked under 3, a dull
        // ache, sore with every step, wrecked at the top. The arms and
        // back have no damage condition and never read this table with a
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
        // A drain rate reads the highest band whose floor it meets: 0.2 W
        // is unremarked and 0.3 is not; 1.4 is breathing hard and 1.6 is
        // not; 5 is empty and 4.9 is not. Negative rates (effort at or
        // under the limit) read the unremarked floor-0 band. Every renderer
        // that maps state to words reads through these lookups, so these
        // edges pin the mapping everywhere prose is generated.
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
    public void TheDrainRecordReadsTheLastTicksSupraLine()
    {
        // The wind channel's input: the group's share of the last tick's
        // effort above its own limit, in watts, positive part. A tick whose
        // effort stays at or under the limit — rest, sleep, a gentle pace —
        // leaves the record at zero and the wind silent; a steep loaded
        // climb draws above it.
        var body = new Body(new BodyState());
        var Inp = new SimInputs
        {
            SpeedMps = SpeedMps.Create(Meter.Create(1.4), Second.Create(1.0)),
            GradePct = GradePct.Pct(15.0),
            LoadKg = LoadKg.From(Kilogram.Create(25.0)),
            HourOfDay = HourOfDay.Hours(11.0),
        };
        body.TakeStep(Inp, WorldHours.FromRaw(1.0 / 60.0));
        Assert.True(body.State.AboveLimitDrainWattsOf(GroupKind.Legs).Value > 0.0,
            "a steep loaded march draws above the legs' line");

        body.TakeStep(new SimInputs { HourOfDay = HourOfDay.Hours(11.0) },
            WorldHours.FromRaw(1.0 / 60.0));
        Assert.Equal(0.0, body.State.AboveLimitDrainWattsOf(GroupKind.Legs).Value);

        var Sleeping = new SimInputs { Sleeping = true };
        body.TakeStep(Sleeping, WorldHours.FromRaw(1.0 / 60.0));
        Assert.Equal(0.0, body.State.AboveLimitDrainWattsOf(GroupKind.Legs).Value);
    }

    [Fact]
    public void TheWindKeyIsTheDrainRateNotTheTank()
    {
        // The ruling's semantic fix: a fuel-depleted tank is not
        // breathlessness. A body with a low tank and no above-limit draw —
        // walking gently, or resting — reads the wind silent; the low
        // tank's weakness belongs to the muscle channel, and a low tank at
        // rest is silence.
        var body = new Body(new BodyState
        {
            ReserveLegsPct = ReserveTankPct.Pct(30.0),
            StrengthLevelLegsPct = StrengthPct.Pct(90.0),
        });
        Assert.Equal(0.0, body.State.AboveLimitDrainWattsOf(GroupKind.Legs).Value);
        FeltAnswer Felt = body.State.DescribeFeltOf(GroupKind.Legs);
        Assert.Null(Felt.Breath.Word);                        // no draw, no breathlessness
        Assert.Equal(0, Felt.Breath.Band);
        Assert.Equal("heavy", Felt.Muscle.Word);            // the strength's own word

        // The same tank drawn above the line breathes: the drain record set,
        // the wind word from the drain's band.
        body.TakeStep(new SimInputs
        {
            SpeedMps = SpeedMps.Create(Meter.Create(1.4), Second.Create(1.0)),
            GradePct = GradePct.Pct(15.0),
            LoadKg = LoadKg.From(Kilogram.Create(25.0)),
            HourOfDay = HourOfDay.Hours(11.0),
        }, WorldHours.FromRaw(1.0 / 60.0));
        PowerW Drain = body.State.AboveLimitDrainWattsOf(GroupKind.Legs);
        Assert.True(Drain.Value > 0.0);
        Assert.Equal(MuscleGroup.BreathBandOf(Drain).Word,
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
        // under 3 stays silent — the complete report reads whole. The legs'
        // voice draws its variant from the bank; the part lines speak their
        // fixed forms.
        Assert.Equal("legs feel fresh and strong", FeltProse.Line(
            Felt(null, 0, "strong", 0, null, 0), FeltPart.Legs, 0));
        Assert.Equal("the legs feel fresh and strong", FeltProse.Line(
            Felt(null, 0, "strong", 0, null, 0), FeltPart.Legs, 1));
        Assert.Equal("the grip feels fresh and strong", FeltProse.Line(
            Felt(null, 0, "strong", 0, null, 0), FeltPart.Grip, 7));
        Assert.Equal("the back feels fresh and strong", FeltProse.Line(
            Felt(null, 0, "strong", 0, null, 0), FeltPart.Back, 7));
    }

    [Fact]
    public void TheCompositionGivesEachComplaintItsWordWithTheWorstLeading()
    {
        // Mild complaints phrase soft (feel), severe ones hard (are); the
        // word stands alone at its lead band; the worst component leads and
        // equals keep the vocabulary's own wind, muscle, sore order.
        Assert.Equal("legs feel heavy", FeltProse.Line(
            Felt(null, 0, "heavy", 1, null, 0), FeltPart.Legs, 0));
        Assert.Equal("legs like lead", FeltProse.Line(
            Felt(null, 0, "legs like lead", 2, null, 0), FeltPart.Legs, 0));
        Assert.Equal("breathing hard; legs feel heavy", FeltProse.Line(
            Felt("breathing hard", 1, "heavy", 1, null, 0), FeltPart.Legs, 0));
        Assert.Equal("gasping — can't get enough air; legs feel heavy",
            FeltProse.Line(
                Felt("gasping — can't get enough air", 2, "heavy", 1, null, 0),
                FeltPart.Legs, 0));
        Assert.Equal("breathless — can't fill the lungs; " +
            "the legs are spent — nothing left in them", FeltProse.Line(
                Felt("breathless — can't fill the lungs", 3,
                    "spent — nothing left in them", 3, null, 0),
                FeltPart.Legs, 0));
        Assert.Equal("legs feel heavy; a dull ache in the legs", FeltProse.Line(
            Felt(null, 0, "heavy", 1, "a dull ache", 1), FeltPart.Legs, 0));
        Assert.Equal("sore — aching with every step; breathing hard; " +
            "legs feel heavy", FeltProse.Line(
                Felt("breathing hard", 1, "heavy", 1,
                    "sore — aching with every step", 2),
                FeltPart.Legs, 0));
        Assert.Equal("the legs are spent — nothing left in them; breathing hard",
            FeltProse.Line(
                Felt("breathing hard", 1, "spent — nothing left in them", 3,
                    null, 0), FeltPart.Legs, 0));
    }

    [Fact]
    public void TheSeedVariesPerRowSoConsecutiveRowsDrawDifferentPhrasings()
    {
        // Within a band the bank holds variant phrasings, and the seed —
        // the state's own numbers — picks among them: consecutive hours in
        // one band, whose numbers moved, draw different words from the
        // bank, while the same state always speaks the same words.
        FeltAnswer Heavy = Felt(null, 0, "heavy", 1, null, 0);
        Assert.Equal("legs feel heavy", FeltProse.Line(Heavy, FeltPart.Legs, 0));
        Assert.Equal("the legs are heavy", FeltProse.Line(Heavy, FeltPart.Legs, 1));
        Assert.Equal("legs heavy under me", FeltProse.Line(Heavy, FeltPart.Legs, 2));
        Assert.Equal("legs feeling their day", FeltProse.Line(Heavy, FeltPart.Legs, 3));
        Assert.Equal(FeltProse.Line(Heavy, FeltPart.Legs, 11),
            FeltProse.Line(Heavy, FeltPart.Legs, 11));   // the same state, the same words

        // The wind's variants.
        FeltAnswer Windy = Felt("breathing hard", 1, "heavy", 1, null, 0);
        Assert.Equal("the breath running hard; the legs are heavy",
            FeltProse.Line(Windy, FeltPart.Legs, 1));

        // The lead band's variants.
        FeltAnswer Lead = Felt(null, 0, "legs like lead", 2, null, 0);
        Assert.Equal("the legs drag like lead", FeltProse.Line(Lead, FeltPart.Legs, 1));
        Assert.Equal("lead all through the legs", FeltProse.Line(Lead, FeltPart.Legs, 2));

        // The sore band's variants.
        FeltAnswer Aching = Felt(null, 0, "strong", 0, "a dull ache", 1);
        Assert.Equal("a dull ache sitting in the legs",
            FeltProse.Line(Aching, FeltPart.Legs, 1));
    }

    [Fact]
    public void ThePartLinesNameTheirOwnPartAtTheSharedThresholds()
    {
        // The grip and back speak the same tables at the same thresholds,
        // in their own part's words where the table's word names the legs.
        Assert.Equal("the grip is like lead", FeltProse.Line(
            Felt(null, 0, "legs like lead", 2, null, 0), FeltPart.Grip, 3));
        Assert.Equal("the back is spent — nothing left in it; breathing hard",
            FeltProse.Line(
                Felt("breathing hard", 1, "spent — nothing left in them", 3,
                    null, 0), FeltPart.Back, 3));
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
                FeltPart.Legs, 0));
        Assert.Equal("wrecked — everything aches, the legs are heavy the whole way, " +
            "breathing hard", FeltProse.Line(
                Felt("breathing hard", 1, "heavy", 1,
                    "wrecked — everything aches", 3), FeltPart.Legs, 1));
        Assert.Equal("wrecked — everything aches, legs like lead on top of it",
            FeltProse.Line(
                Felt(null, 0, "legs like lead", 2, "wrecked — everything aches", 3),
                FeltPart.Legs, 1));
        Assert.Equal("wrecked — everything aches, the legs emptied out besides, " +
            "gasping — can't get enough air", FeltProse.Line(
                Felt("gasping — can't get enough air", 2,
                    "spent — nothing left in them", 3,
                    "wrecked — everything aches", 3), FeltPart.Legs, 1));
    }

    // --- the out-of-fuel lines

    [Fact]
    public void TheTankOutLinesSpeakFeelingNotGauge()
    {
        // The out of fuel's line: the slow walk in the legs' own words — no fuel
        // figure, no store percent. The variants select by the state's own
        // numbers, so a given state always shuffles the same words.
        foreach (int Seed in new[] { 0, 1, 2, 3, 7, -4 })
        {
            string Line = FeltProse.SlowLine(false, Seed);
            Assert.Contains("slow walk", Line);
            Assert.DoesNotContain("fuel", Line);
            Assert.DoesNotContain("glycogen", Line);
            Assert.DoesNotContain("tank", Line);
        }
        Assert.Equal("the legs have gone hollow — a slow walk",
            FeltProse.SlowLine(false, 0));
        Assert.Equal("run down to nothing — a slow walk",
            FeltProse.SlowLine(false, 1));
        Assert.Equal("nothing in the legs but a slow walk",
            FeltProse.SlowLine(false, 2));
        Assert.Equal("finished — the legs worn out, dragging on will alone",
            FeltProse.SlowLine(true, 0));
        Assert.Equal("out of fuel and done — a slow walk", FeltProse.SlowLine(true, 1));
    }

    // --- the morning bank

    [Fact]
    public void TheMorningBankComposesTheWakeStateWithYesterdaysActivity()
    {
        // The marches in the legs, the descent's soreness, and the
        // fresh-and-fed all-clear each have their own voice; the wake is
        // rest, so nothing trails — the wind's channel is silent.
        Assert.Equal("one march in, and the legs woke heavy",
            FeltProse.MorningLine(
                Felt(null, 0, "heavy", 1, null, 0),
                new MorningContext(true, false, 1, false), 0));
        Assert.Equal("the first march is in the legs — they woke heavy",
            FeltProse.MorningLine(
                Felt(null, 0, "heavy", 1, null, 0),
                new MorningContext(true, false, 1, false), 1));
        Assert.Equal("two marches in, and the legs woke like lead",
            FeltProse.MorningLine(
                Felt(null, 0, "legs like lead", 2, null, 0),
                new MorningContext(true, false, 2, false), 0));
        Assert.Equal("two marches behind them, the legs woke like lead",
            FeltProse.MorningLine(
                Felt(null, 0, "legs like lead", 2, null, 0),
                new MorningContext(true, false, 2, false), 1));
        Assert.Equal("3 marches in, and the legs woke spent — nothing left in them",
            FeltProse.MorningLine(
                Felt(null, 0, "spent — nothing left in them", 3, null, 0),
                new MorningContext(true, false, 3, false), 0));

        // The descent's soreness names yesterday's descent; without one the
        // ache speaks alone.
        Assert.Equal("the legs woke with a dull ache from yesterday's descent",
            FeltProse.MorningLine(
                Felt(null, 0, "strong", 0, "a dull ache", 1),
                new MorningContext(true, true, 0, false), 0));
        Assert.Equal("the legs woke sore from yesterday's descent — " +
            "aching with every step; heavy",
            FeltProse.MorningLine(
                Felt(null, 0, "heavy", 1,
                    "sore — aching with every step", 2),
                new MorningContext(true, true, 0, false), 0));
        Assert.Equal("the legs woke with a dull ache",
            FeltProse.MorningLine(
                Felt(null, 0, "strong", 0, "a dull ache", 1),
                new MorningContext(true, false, 0, false), 0));

        // The all-clear morning: fresh, and fed when the body woke fed.
        Assert.Equal("woke fresh and fed — legs feel fresh and strong",
            FeltProse.MorningLine(
                Felt(null, 0, "strong", 0, null, 0),
                new MorningContext(false, false, 0, true), 0));
        Assert.Equal("woke fresh — legs feel fresh and strong",
            FeltProse.MorningLine(
                Felt(null, 0, "strong", 0, null, 0),
                new MorningContext(false, false, 0, false), 0));
        Assert.Equal("morning found the legs fresh and strong, breakfast on",
            FeltProse.MorningLine(
                Felt(null, 0, "strong", 0, null, 0),
                new MorningContext(false, false, 0, true), 1));

        // Nothing special to say: the plain line serves.
        Assert.Equal("legs feel heavy", FeltProse.MorningLine(
            Felt(null, 0, "heavy", 1, null, 0),
            new MorningContext(false, false, 0, false), 0));
    }

    [Fact]
    public void TheFirstMorningNamesNoYesterday()
    {
        // Day 1 has no yesterday, and the bank guards it: a waking soreness
        // or a march count in the context cannot draw the yesterday slots —
        // no "yesterday's descent" without a yesterday.
        Assert.Equal("the legs woke with a dull ache",
            FeltProse.MorningLine(
                Felt(null, 0, "strong", 0, "a dull ache", 1),
                new MorningContext(false, true, 0, false), 0));
        Assert.Equal("woke fresh — legs feel fresh and strong",
            FeltProse.MorningLine(
                Felt(null, 0, "strong", 0, null, 0),
                new MorningContext(false, true, 1, false), 0));
    }

    [Fact]
    public void TheMorningPickIsDeterministicInTheStateSeed()
    {
        // The same state always wakes to the same words; no wall clock, no
        // language model — the seed is the state's own numbers and the pick
        // is arithmetic.
        FeltAnswer Answer = Felt(null, 0, "heavy", 1, null, 0);
        var Context = new MorningContext(true, false, 1, false);
        Assert.Equal(FeltProse.MorningLine(Answer, Context, 4),
            FeltProse.MorningLine(Answer, Context, 4));
    }

    // --- the single-band pins, re-derived

    [Fact]
    public void TheRegeneratedMorningsReadTheirComposition()
    {
        // The three march days' measured morning strengths (the timeline's
        // 06:00 strength column, day 1 through the morning after day 3) and
        // the words each now renders. The same numbers the single-band
        // table once graded now compose from all three components.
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
        // the same component tables, named for the part, off the group's
        // own tank and strength. With the tank full the wind is
        // unremarked, so a fresh body reads the all-clear; the lower
        // strengths speak their band.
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
        // The vocabulary rule: the words sound like feeling, not a gauge.
        // No band word says "weak" (lost force renders as the carry figure
        // and the refusals), and none names a meter.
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
        // components bottoms out — the higher bands' part words belong to
        // the bench's per-group lines — and never repeats the legs' line.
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
        // pace cap are now-states, not cumulative ones: they override the
        // composed prose the way they always have.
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
    private static FeltAnswer Felt(string? Breath, int BreathBand, string Muscle,
        int MuscleBand, string? Sore, int SoreBand)
        => new(new FeltComponent(Breath, BreathBand),
            new FeltComponent(Muscle, MuscleBand),
            new FeltComponent(Sore, SoreBand));
}