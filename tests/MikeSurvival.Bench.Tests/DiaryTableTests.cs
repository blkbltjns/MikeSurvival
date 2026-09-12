using MikeSurvival.BodyBench;
using Xunit;

namespace MikeSurvival.Bench.Tests;

/// <summary>The diary's food cell: the meal shows on its hour — the first
/// of the block it was packed into — and the hours after read as an
/// em-dash. A repeated meal text on every row reads as a claim the
/// character ate the same meal four times.</summary>
public class DiaryTableTests
{
    [Fact]
    public void TheMealShowsOnItsHourAndTheHoursAfterReadAsAnEmDash()
    {
        Assert.Equal("breakfast 800 kcal at 06:00",
            DiaryTable.FoodFor("breakfast 800 kcal at 06:00", 0));
        Assert.Equal("—", DiaryTable.FoodFor("breakfast 800 kcal at 06:00", 1));
        Assert.Equal("—", DiaryTable.FoodFor("breakfast 800 kcal at 06:00", 2));
        Assert.Equal("—", DiaryTable.FoodFor("breakfast 800 kcal at 06:00", 3));
    }

    [Fact]
    public void ABlockWithNoMealStaysEmptyOnEveryRow()
    {
        Assert.Equal("—", DiaryTable.FoodFor("—", 0));
        Assert.Equal("—", DiaryTable.FoodFor("—", 1));
    }
}