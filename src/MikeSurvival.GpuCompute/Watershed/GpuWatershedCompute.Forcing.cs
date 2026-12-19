using System;
using System.Runtime.InteropServices;
using MikeSurvival.Model;

namespace MikeSurvival.GpuCompute;

public sealed partial class GpuWatershedCompute
{
    private static readonly Meter WeatherReferenceElevationAslMeters = Meter.Create(2800.0);

    private static int WeatherColumns(ResidentSubBasin b)
        => 2 + (int)Math.Ceiling((b.MaxX - b.OriginX) / WeatherPitchMeters);

    private static int WeatherRows(ResidentSubBasin b)
        => 2 + (int)Math.Ceiling((b.MaxZ - b.OriginZ) / WeatherPitchMeters);

    private static byte[] BuildWeatherGrid(
        ResidentSubBasin b,
        RockiesWeatherModel weather,
        WorldTimeSeconds worldTime,
        RockiesWeatherOverride? weatherOverride,
        float stepSeconds,
        uint climateModeFlags)
    {
        int columns = WeatherColumns(b);
        int rows = WeatherRows(b);
        double x0 = Math.Floor(b.OriginX / WeatherPitchMeters) * WeatherPitchMeters;
        double z0 = Math.Floor(b.OriginZ / WeatherPitchMeters) * WeatherPitchMeters;

        int headerBytes = Marshal.SizeOf<GpuVertParams>();
        var payload = new byte[headerBytes + columns * rows * 32];
        Span<float> grid = MemoryMarshal.Cast<byte, float>(payload.AsSpan(headerBytes));

        for (int j = 0; j < rows; j++)
        {
            Meter sampleZMeters = Meter.Create(z0 + j * WeatherPitchMeters);
            for (int i = 0; i < columns; i++)
            {
                Meter sampleXMeters = Meter.Create(x0 + i * WeatherPitchMeters);
                UnifiedWatershedForcing forcing = UnifiedWatershedForcing.FromRockiesWeather(
                    weather,
                    sampleXMeters,
                    sampleZMeters,
                    WeatherReferenceElevationAslMeters,
                    worldTime,
                    weatherOverride,
                    out Fraction relHumidityFrac,
                    out IrradianceWPerM2 diffuseHorizontalWPerM2);

                float precipRateMps = (float)forcing.PrecipRateMps.Mps().ToDisplayDouble();
                float tempRefC = (float)forcing.TempRefC.Celsius().ToDisplayDouble();
                float solarWm2 = (float)forcing.SolarIrradianceWPerM2.WPerM2().ToDisplayDouble();
                float windMps = (float)forcing.WindSpeedMps.Mps().ToDisplayDouble();
                float vpdKpa = (float)forcing.VpdKpa.Kpa().ToDisplayDouble();
                float rh = (float)relHumidityFrac.ToDisplayDouble();
                float diffuseWm2 = (float)diffuseHorizontalWPerM2.WPerM2().ToDisplayDouble();

                int k = 8 * (j * columns + i);
                grid[k + 0] = precipRateMps;
                grid[k + 1] = tempRefC;
                grid[k + 2] = solarWm2;
                grid[k + 3] = windMps;
                grid[k + 4] = vpdKpa;
                grid[k + 5] = rh;
                grid[k + 6] = diffuseWm2;

                if (k == 0)
                {
                    GpuVertParams header = BuildConstantVertParams(
                        b.Width,
                        b.Height,
                        stepSeconds,
                        precipRateMps,
                        tempRefC,
                        (float)forcing.RefElevAslMeters.Meters().ToDisplayDouble(),
                        solarWm2,
                        (float)forcing.SunDirX.ToDisplayDouble(),
                        (float)forcing.SunDirY.ToDisplayDouble(),
                        (float)forcing.SunDirZ.ToDisplayDouble(),
                        windMps,
                        vpdKpa,
                        climateModeFlags,
                        b.InBasinTileCount,
                        rh);
                    header.WeatherGridPitchMeters = (float)WeatherPitchMeters;
                    header.WeatherXOffsetMeters = (float)(b.OriginX - x0);
                    header.WeatherZOffsetMeters = (float)(b.OriginZ - z0);
                    header.WeatherColumns = columns;
                    MemoryMarshal.Write(payload.AsSpan(), in header);
                }
            }
        }
        return payload;
    }

    private static GpuVertParams BuildConstantVertParams(
        int width,
        int height,
        float dtSeconds,
        float precipRateMps,
        float tempRefC,
        float refElevAslMeters,
        float solarWm2,
        float sunDirX,
        float sunDirY,
        float sunDirZ,
        float windMps,
        float vpdKpa,
        uint climateModeFlags,
        uint inBasinTileCount,
        float relHumidityFrac = 0.55f)
    {
        return new GpuVertParams
        {
            Width = (uint)width,
            Height = (uint)height,
            DxMeters = (float)UnifiedWatershedConstants.CellSizeMeters.Meters().ToDisplayDouble(),
            DtSeconds = dtSeconds,
            PrecipRateMps = precipRateMps,
            TempRefC = tempRefC,
            RefElevAslMeters = refElevAslMeters,
            SolarWm2 = solarWm2,
            SunDirX = sunDirX,
            SunDirY = sunDirY,
            SunDirZ = sunDirZ,
            WindMps = windMps,
            VpdKpa = vpdKpa,
            KSatVertMps = (float)UnifiedWatershedConstants.KsMps.Mps().ToDisplayDouble(),
            KSatLatMps = (float)UnifiedWatershedConstants.DarcyLateralKMps.Mps().ToDisplayDouble(),
            PsiFMeters = (float)UnifiedWatershedConstants.PsiFMeters.Meters().ToDisplayDouble(),
            ThetaE = (float)UnifiedWatershedConstants.ThetaEFrac.ToDisplayDouble(),
            SFc = (float)UnifiedWatershedConstants.SFcFrac.ToDisplayDouble(),
            SWp = (float)UnifiedWatershedConstants.SWpFrac.ToDisplayDouble(),
            LapseCPerMeter = (float)UnifiedWatershedConstants.LapseCPerMeter.CPerMeter().ToDisplayDouble(),
            HockTMpsPerC = (float)UnifiedWatershedConstants.HockTempFactorMpsPerC.MpsPerC().ToDisplayDouble(),
            HockRadMpsPerCWm2 = (float)UnifiedWatershedConstants.HockRadFactorMpsPerCWm2.MpsPerCWm2().ToDisplayDouble(),
            PtAlpha = (float)UnifiedWatershedConstants.PriestleyTaylorAlpha.ToDisplayDouble(),
            RelHumidityFrac = Math.Clamp(relHumidityFrac, 0.0f, 1.0f),
            HoodSublBaseMpsPerKpa = (float)UnifiedWatershedConstants.HoodSublimRateCoeff.MpsPerKpa().ToDisplayDouble(),
            CanStorePerLaiMeters = (float)UnifiedWatershedConstants.CanopyStoragePerLaiMeters.Meters().ToDisplayDouble(),
            HoodSublWindCoeff = (float)UnifiedWatershedConstants.HoodSublimWindCoeff.ToDisplayDouble(),
            HoodSublMaxRateMps = (float)UnifiedWatershedConstants.HoodSublimMaxRateMps.Mps().ToDisplayDouble(),
            WeatherGridPitchMeters = 0.0f,
            WeatherXOffsetMeters = 0.0f,
            WeatherZOffsetMeters = 0.0f,
            WeatherColumns = 0.0f,
            ManningN = (float)UnifiedWatershedConstants.ManningN.N().ToDisplayDouble(),
            GravityMps2 = (float)UnifiedWatershedConstants.GravityMps2.Mps2().ToDisplayDouble(),
            ClimateModeFlags = climateModeFlags,
            InBasinTileCount = inBasinTileCount,
        };
    }

    private static GpuAdaptiveSurfaceFlowParams BuildSurfaceFlowParams(
        ResidentSubBasin b,
        float dtSeconds,
        uint nominalTicks)
    {
        uint flags = AdaptiveFlagBankGuard | AdaptiveFlagDryCollar2Rings
            | (b.Sparse ? AdaptiveFlagSparseBed : 0u);
        return new GpuAdaptiveSurfaceFlowParams
        {
            Width = (uint)b.Width,
            Height = (uint)b.Height,
            DxMeters = (float)UnifiedWatershedConstants.CellSizeMeters.Meters().ToDisplayDouble(),
            DtSeconds = dtSeconds,
            ManningN = (float)UnifiedWatershedConstants.ManningN.N().ToDisplayDouble(),
            KSatVertMps = (float)UnifiedWatershedConstants.KsMps.Mps().ToDisplayDouble(),
            PsiFMeters = (float)UnifiedWatershedConstants.PsiFMeters.Meters().ToDisplayDouble(),
            GravityMps2 = (float)UnifiedWatershedConstants.GravityMps2.Mps2().ToDisplayDouble(),
            ThetaE = (float)UnifiedWatershedConstants.ThetaEFrac.ToDisplayDouble(),
            DatumAslMeters = b.DatumMeters,
            NominalDtSeconds = dtSeconds,
            NominalTicks = nominalTicks,
            MaxLevel = 5u,
            FlowRefineThreshold = 0.002f,
            DepthGradWeightMps = 0.5f,
            MergePlaneTolMeters = 0.15f,
            Flags = flags,
            CellCapacity = (uint)b.CellCapacity,
            BedDonorCapacity = (uint)b.BedDonorCapacity,
            CellCount = (uint)b.CellCount,
        };
    }
}
