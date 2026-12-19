using System.Text;
using MikeSurvival.Model;

namespace MikeSurvival.Harness;

/// <summary>Three march days at fifteen-minute resolution: what the body is
/// doing and what state it is in, stepped one world-clock minute at a time.</summary>
public static class MarchTimelineReport
{
    private const double MarchSpeedMps = 1.39;
    private const double CarrySpeedMps = 0.56;
    private static readonly LoadKg MarchPackKg = LoadKg.Kg(16.0);
    private static readonly LoadKg CarryWaterKg = LoadKg.Kg(20.0);
    private static readonly FoodFraction MarchFoodFraction = FoodFraction.Fraction(0.65);

    private static double Num(Fraction quantity) => quantity.ToDisplayDouble();

    public static string Render()
    {
        var body = new Body();
        var worldClock = new WorldClock(HourOfDay.Hours(6.0));
        double elapsedWorldHours = 0.0;

        var lines = new StringBuilder();
        lines.AppendLine("# Three March Days — Body State Every 15 Minutes");
        lines.AppendLine();
        lines.AppendLine("The same three days the plausibility diaries hold: four moving " +
                         "hours with a 16 kg pack, 06:00 to 10:00 each morning, at 5.0 km/h, " +
                         "then the 20 kg water can hauled one-handed 11:00 to 12:00 at " +
                         "2.0 km/h. Sampled every 15 minutes from 06:00 through the night to " +
                         "the next 06:00, with the model stepped every world-clock minute between " +
                         "samples.");
        lines.AppendLine();
        lines.AppendLine("Reserves are a percent of that muscle group's own anaerobic reserve " +
                         "(legs 44.2 kJ, arms 20 kJ, back 8 kJ), so the three are not directly " +
                         "comparable: one percent of the legs is 442 J and one percent of the " +
                         "back is 80 J. Load is the group's share of the work actually performed " +
                         "in watts against its live sustainable power limit, averaged over the " +
                         "fifteen minutes; a value marked ! means the group was drawing on its " +
                         "anaerobic reserve. Arms and back carry weight rather than high metabolic " +
                         "power on a march, so their shares stay below their limits.");
        lines.AppendLine();
        lines.AppendLine("While muscle glycogen limits the anaerobic reserves, each reserve sits " +
                         "at its refill cap, so the reserve columns track the refill cap and fuel " +
                         "store behind it. They diverge when a group exceeds its sustainable power " +
                         "limit (a climb) or where downhill muscle damage lowers the legs' ceiling " +
                         "without affecting arms or back (a descent).");
        lines.AppendLine();
        lines.AppendLine("Held back counts the muscle groups whose pace or act is capped because " +
                         "their anaerobic reserve reached the 2% exhaustion threshold. Muscle " +
                         "glycogen at or below 20% is the out-of-fuel floor, which slows the pace " +
                         "to a shuffle.");
        lines.AppendLine();

        for (int day = 1; day <= 3; day++)
        {
            SampleMarchHours(
                lines,
                body,
                worldClock,
                $"March day {day} of 3 — 06:00 to 22:00",
                fromElapsedHours: 24.0 * (day - 1),
                toElapsedHours: 24.0 * (day - 1) + 16.0,
                asleep: false,
                ref elapsedWorldHours);
            SampleMarchHours(
                lines,
                body,
                worldClock,
                $"Night after march day {day} of 3 — 22:00 to 06:00, asleep",
                fromElapsedHours: 24.0 * (day - 1) + 16.0,
                toElapsedHours: 24.0 * day,
                asleep: true,
                ref elapsedWorldHours);
        }

        return lines.ToString();
    }

    /// <summary>Samples one stretch of a march day every fifteen minutes, stepping
    /// the model one world-clock minute at a time. Time is counted from the start
    /// of the first day so midnight crossings keep clean sample boundaries.</summary>
    private static void SampleMarchHours(
        StringBuilder lines,
        Body body,
        WorldClock worldClock,
        string title,
        double fromElapsedHours,
        double toElapsedHours,
        bool asleep,
        ref double elapsedWorldHours)
    {
        TimelineTable.OpenTable(lines, title);
        const double sampleHours = 0.25;
        int sampleCount = (int)Math.Round((toElapsedHours - fromElapsedHours) / sampleHours);
        var marchAct = new March(SpeedMps.Mps(MarchSpeedMps), GradePct.Pct(0.0), MarchPackKg);
        var carryAct = new HandCarry(SpeedMps.Mps(CarrySpeedMps), GradePct.Pct(0.0), CarryWaterKg);

        for (int sample = 0; sample <= sampleCount; sample++)
        {
            double targetElapsedHours = fromElapsedHours + sample * sampleHours;
            var wattsSum = new double[3];
            var limitsSum = new double[3];
            double speedSumMps = 0.0;
            int stepCount = 0;
            int marchedStepCount = 0;
            int carriedStepCount = 0;
            int refusedStepCount = 0;

            while (elapsedWorldHours < targetElapsedHours - 0.0001)
            {
                double stepMinutes = Math.Min((targetElapsedHours - elapsedWorldHours) * 60.0, 1.0);
                double hourOfDay = Math.Round((6.0 + elapsedWorldHours) % 24.0, 6);
                if (hourOfDay >= 24.0) hourOfDay = 0.0;
                bool marching = !asleep && hourOfDay >= 6.0 && hourOfDay < 10.0;
                bool carrying = !asleep && hourOfDay >= 11.0 && hourOfDay < 12.0;

                bool refused =
                    (marching && body.RefusalReason(marchAct).Length > 0)
                    || (carrying && body.RefusalReason(carryAct).Length > 0);

                Second realSeconds = WorldClock.RealSecondsFor(
                    WorldSeconds.Seconds(stepMinutes * 60.0), asleep);
                worldClock.Advance(realSeconds, asleep);
                HourOfDay stepPhase = HourOfDay.Hours(hourOfDay);
                var ctx = new SimContext
                {
                    SurfaceName = "road",
                    FoodFraction = MarchFoodFraction,
                    Sleeping = asleep,
                    HourOfDay = stepPhase,
                };
                WorldHours stepWorldHours = WorldHours.Hours(stepMinutes / 60.0);

                for (int i = 0; i < 3; i++)
                    limitsSum[i] += Num(body.State.GroupLimitWattsNow((GroupKind)i, stepPhase).W());

                PerformResult tick = asleep || refused
                    ? body.Perform(new Stand(), ctx, stepWorldHours)
                    : marching
                        ? body.Perform(marchAct, ctx, stepWorldHours)
                        : carrying
                            ? body.Perform(carryAct, ctx, stepWorldHours)
                            : body.Perform(new Stand(), ctx, stepWorldHours);

                if (refused)
                {
                    refusedStepCount++;
                }
                else if (marching || carrying)
                {
                    if (marching) marchedStepCount++;
                    else carriedStepCount++;
                    Snapshot snap = tick.Tick!;
                    GroupTriple<PowerW> groupWatts = carrying
                        ? BodyState.SplitWattsTriple(snap.EffortWatts, ActClass.HandCarry, CarryWaterKg)
                        : BodyState.SplitWattsTriple(snap.EffortWatts, ActClass.Locomotion);
                    wattsSum[0] += Num(groupWatts.Legs.W());
                    wattsSum[1] += Num(groupWatts.Arms.W());
                    wattsSum[2] += Num(groupWatts.Back.W());
                    speedSumMps += Num(snap.SpeedMps.Mps());
                }

                stepCount++;
                elapsedWorldHours = Math.Round(elapsedWorldHours + stepMinutes / 60.0, 6);
            }

            double nowHour = Math.Round((6.0 + elapsedWorldHours) % 24.0, 6);
            if (nowHour >= 24.0) nowHour = 0.0;
            bool isMarching = !asleep && nowHour >= 6.0 && nowHour < 10.0;
            bool isCarrying = !asleep && nowHour >= 11.0 && nowHour < 12.0;
            bool sampled = stepCount > 0;

            double[] watts;
            PowerW[] limits;
            double speedKmh;
            bool openingRefused = false;
            if (sampled)
            {
                watts = [wattsSum[0] / stepCount, wattsSum[1] / stepCount, wattsSum[2] / stepCount];
                limits =
                [
                    PowerW.W(limitsSum[0] / stepCount),
                    PowerW.W(limitsSum[1] / stepCount),
                    PowerW.W(limitsSum[2] / stepCount),
                ];
                speedKmh = speedSumMps / stepCount * 3.6;
            }
            else
            {
                (watts, speedKmh, openingRefused) = GroupWattsFor(
                    body, HourOfDay.Hours(nowHour), asleep, isMarching, isCarrying, marchAct, carryAct);
                limits =
                [
                    body.State.GroupLimitWattsNow(GroupKind.Legs, HourOfDay.Hours(nowHour)),
                    body.State.GroupLimitWattsNow(GroupKind.Arms, HourOfDay.Hours(nowHour)),
                    body.State.GroupLimitWattsNow(GroupKind.Back, HourOfDay.Hours(nowHour)),
                ];
            }

            int heldBackGroupCount = 0;
            for (int i = 0; i < 3; i++)
            {
                if (body.State.ExhaustedOf((GroupKind)i))
                    heldBackGroupCount++;
            }

            bool allRefused = (sampled && refusedStepCount == stepCount) || (!sampled && openingRefused);
            string doing = asleep ? "asleep"
                : allRefused ? "refused"
                : sampled
                    ? (marchedStepCount > 0 ? "marching" : carriedStepCount > 0 ? "carrying" : "camp")
                    : (isMarching ? "marching" : isCarrying ? "carrying" : "camp");

            TimelineTable.WriteRow(
                lines,
                worldClock.HourOfDay.ToClockText(),
                doing,
                speedKmh,
                body.State.GlycogenStorePct,
                body.State.CeilingPct(GroupKind.Legs),
                body.State.MuscleDamagePct,
                body.State.ReserveLegsPct, watts[0], limits[0],
                body.State.ReserveArmsPct, watts[1], limits[1],
                body.State.ReserveBackPct, watts[2], limits[2],
                body.State.StrengthLevelLegsPct,
                heldBackGroupCount);
        }
    }

    /// <summary>Estimates opening-row group power demand and capped speed via
    /// <see cref="Body.EstimateLocomotion"/> so unsampled opening rows match
    /// stepped minutes identically.</summary>
    private static (double[] Watts, double SpeedKmh, bool Refused) GroupWattsFor(
        Body body,
        HourOfDay phase,
        bool asleep,
        bool marching,
        bool carrying,
        March marchAct,
        HandCarry carryAct)
    {
        if (asleep || (!marching && !carrying))
            return (new double[3], 0.0, false);

        if (marching && body.RefusalReason(marchAct).Length > 0)
            return (new double[3], 0.0, true);
        if (carrying && body.RefusalReason(carryAct).Length > 0)
            return (new double[3], 0.0, true);

        var (cappedPaceMps, effortWatts) = marching
            ? body.EstimateLocomotion(marchAct.AskedPaceMps, marchAct.GradePct,
                marchAct.PackKg, LoadKg.Zero, "road", phase)
            : body.EstimateLocomotion(carryAct.AskedPaceMps, carryAct.GradePct,
                LoadKg.Zero, carryAct.CarriedKg, "road", phase);

        GroupTriple<PowerW> groupWatts = carrying
            ? BodyState.SplitWattsTriple(effortWatts, ActClass.HandCarry, carryAct.CarriedKg)
            : BodyState.SplitWattsTriple(effortWatts, ActClass.Locomotion);
        return (
            [Num(groupWatts.Legs.W()), Num(groupWatts.Arms.W()), Num(groupWatts.Back.W())],
            Num(cappedPaceMps.Kmh()),
            false);
    }
}
