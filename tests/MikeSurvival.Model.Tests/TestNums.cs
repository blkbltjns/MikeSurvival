namespace MikeSurvival.Model.Tests;

/// <summary>The test-side door to a quantity's number: every unit formats
/// its raw value through IFormattable, so the number comes out through the
/// invariant text. Comparisons stay on the units' own operators wherever
/// they can; Num is for Assert.InRange, expected-value arithmetic and
/// computed thresholds, where a raw double is what the assertion takes.</summary>
internal static class TestNums
{
    internal static double Num(IFormattable Quantity)
        => double.Parse(
            Quantity.ToString(null, System.Globalization.CultureInfo.InvariantCulture),
            System.Globalization.CultureInfo.InvariantCulture);
}
