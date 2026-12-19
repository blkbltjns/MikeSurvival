using System;
using System.Globalization;

namespace MikeSurvival.Godot;

/// <summary>Shared invariant-culture Imperial display conversions for HUD, inspector, and map overlays.</summary>
internal static class DisplayUnits
{
    public const double FeetPerMeter = 3.280839895013123;
    public const double MilesPerMeter = 0.0006213711922373339;
    public const double MphPerMps = 2.2369362920544025;
    public const double PoundsPerKg = 2.2046226218487757;
    public const double QuartsPerLiter = 1.0566882094325938;
    public const double FluidOuncesPerLiter = 33.814022701843;
    public const double InHgPerKpa = 0.29529983071445;
    public const double InchesPerMm = 1.0 / 25.4;

    public static double CelsiusToFahrenheit(double tempC) => tempC * 9.0 / 5.0 + 32.0;
    public static double MetersToFeet(double meters) => meters * FeetPerMeter;
    public static double MetersToMiles(double meters) => meters * MilesPerMeter;
    public static double MpsToMph(double mps) => mps * MphPerMps;
    public static double KgToPounds(double kg) => kg * PoundsPerKg;
    public static double LitersToQuarts(double liters) => liters * QuartsPerLiter;
    public static double LitersToFluidOunces(double liters) => liters * FluidOuncesPerLiter;
    public static double KpaToInHg(double kpa) => kpa * InHgPerKpa;
    public static double MmToInches(double mm) => mm * InchesPerMm;

    public static string Inv(FormattableString text) => FormattableString.Invariant(text);

    public static string FormatOdometer(double meters)
    {
        double miles = MetersToMiles(meters);
        return miles < 0.10
            ? string.Create(CultureInfo.InvariantCulture, $"{MetersToFeet(meters):0} ft")
            : string.Create(CultureInfo.InvariantCulture, $"{miles:0.00} mi");
    }

    public static string FormatVisibility(double meters)
    {
        double miles = MetersToMiles(meters);
        return miles < 0.25
            ? string.Create(CultureInfo.InvariantCulture, $"{MetersToFeet(meters):0} ft")
            : string.Create(CultureInfo.InvariantCulture, $"{miles:0.0} mi");
    }
}
