namespace MikeSurvival.Model.Tests;

/// <summary>Acts: stomach clearance while full and while walking.</summary>
public class ActTests
{
    [Fact]
    public void FoodOnBoardClearsWhenStoreIsFullAndWhileWalking()
    {
        // Eating when glycogen is already full clears food on board over time
        // rather than leaving it stuck forever.
        var fullBody = new Body();
        fullBody.Perform(new Eat(EnergyKcal.Kcal(Fraction.Of(300.0))));
        fullBody.Perform(new Stand(), new SimContext(), WorldHours.Hours(2.0));
        Assert.Equal(EnergyKcal.Zero, fullBody.State.FoodOnBoardKcal);

        // Eating and then walking also clears the stomach so hunger can return.
        var walkingBody = new Body(new BodyState
        {
            GlycogenStorePct = GlycogenPct.Pct(30.0),
        });
        walkingBody.Perform(new Eat(EnergyKcal.Kcal(Fraction.Of(200.0))));
        Assert.Null(walkingBody.GetStatus().Hunger);
        walkingBody.Perform(
            new Walk(SpeedMps.Mps(Fraction.Of(1.2)), GradePct.Pct(0.0), LoadKg.Zero),
            new SimContext { FoodFraction = FoodFraction.Fraction(0.0) },
            WorldHours.Hours(1.5));
        Assert.Equal(EnergyKcal.Zero, walkingBody.State.FoodOnBoardKcal);
        Assert.NotNull(walkingBody.GetStatus().Hunger);
    }
}
