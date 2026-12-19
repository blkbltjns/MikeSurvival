using System;
using MikeSurvival.Model;

namespace MikeSurvival.GpuCompute;

public sealed partial class GpuStageBCompute
{
    // Single-outlet records live in the uniform block and fixed statistics header.
    // Competing outlets append a sorted control table after the 5 indirect command/count words.
    internal const int BoundaryCommandWord = StageBLayout.BoundaryCommandWord;
    internal const int FirstControl = StageBLayout.FirstControlWord;

    private static void PrepareBoundary(
        PackedGrid grid,
        float[] initialSurfaceMeters,
        double valleyDatumAslMeters,
        double baseElevLocalMeters,
        uint[] stats,
        ref GpuStepParams parameters)
    {
        var faces = grid.ResolvedInput.Basin.OutletFaces;
        for (int i = 0; i < faces.Count; i++)
        {
            var face = faces[i];
            int packedCell = grid.Pack(face.LogicalCell);
            uint axis = 255u;
            for (int d = 0; d < 8; d += 2)
            {
                if (StageBLayout.Dx8[d] == face.StepX && StageBLayout.Dz8[d] == face.StepZ)
                    axis = (uint)d;
            }

            float controlMeters = initialSurfaceMeters[packedCell];
            float distanceMeters = parameters.Dx;
            if (face.ControlAslMeters is Meter elevation)
            {
                controlMeters = (float)(elevation.Meters().ToDisplayDouble() - valleyDatumAslMeters - baseElevLocalMeters);
                distanceMeters = (float)face.ControlDistanceMeters.Meters().ToDisplayDouble();
            }

            if (!float.IsFinite(controlMeters) || !float.IsFinite(distanceMeters) || distanceMeters <= 0f)
                throw new InvalidOperationException("Sub-basin outlet control elevation or distance is invalid.");

            if (faces.Count == 1)
            {
                parameters.OutletAxis = axis;
                parameters.OutletControl = controlMeters;
                parameters.OutletDistance = distanceMeters;
                return;
            }

            if (axis >= 8u || distanceMeters <= parameters.Dx * 0.5f)
                throw new InvalidOperationException("Each competing sub-basin outlet control must lie across its exterior face.");

            int offset = StageBLayout.FirstControlWord + i * StageBLayout.ControlRecordStride;
            stats[offset + StageBStatIndex.ControlLogicalCellOffset] = (uint)face.LogicalCell;
            stats[offset + StageBStatIndex.ControlAxisOffset] = axis;
            stats[offset + StageBStatIndex.ControlHeadOffset] = BitConverter.SingleToUInt32Bits(controlMeters);
            stats[offset + StageBStatIndex.ControlDistanceOffset] = BitConverter.SingleToUInt32Bits(distanceMeters);
        }

        stats[StageBStatIndex.OutletControlCount] = (uint)faces.Count;
    }

    private static (StageBOutletResult[] Outlets, DischargeM3PerSec TotalOutflowM3PerSec) ReadBoundary(
        PackedGrid grid,
        uint[] stats,
        float baseCellDischargeM3PerSec)
    {
        var basin = grid.ResolvedInput.Basin;
        var faces = basin.OutletFaces;
        var outlets = new StageBOutletResult[faces.Count];
        float ReadFloat(int index) => BitConverter.UInt32BitsToSingle(stats[index]);

        double totalOutflowM3PerSec = 0.0;
        const int steps = StageBLayout.ErosionSteps;
        for (int i = 0; i < faces.Count; i++)
        {
            bool singleOutlet = faces.Count == 1;
            int offset = StageBLayout.FirstControlWord + i * StageBLayout.ControlRecordStride;
            int seriesStart = singleOutlet
                ? StageBStatIndex.ExportSeriesStart
                : offset + StageBStatIndex.ControlExportSeriesOffset;
            float dischargeM3PerSec = ReadFloat(singleOutlet
                ? StageBStatIndex.SingleOutletDischarge
                : offset + StageBStatIndex.ControlDischargeOffset);
            float incisionMeters = ReadFloat(singleOutlet
                ? StageBStatIndex.SingleOutletIncision
                : offset + StageBStatIndex.ControlIncisionOffset);
            if (!float.IsFinite(dischargeM3PerSec) || dischargeM3PerSec < 0f
                || !float.IsFinite(incisionMeters) || incisionMeters < 0f)
            {
                throw new InvalidOperationException(
                    $"Sub-basin outlet {i} produced non-physical discharge ({dischargeM3PerSec} m^3/s) or incision ({incisionMeters} m).");
            }

            var exportVolumesM3 = new VolumeM3[steps];
            var exportGrainSizesMeters = new Meter[steps];
            for (int t = 0; t < steps; t++)
            {
                float volumeM3 = ReadFloat(seriesStart + t);
                float grainMeters = ReadFloat(seriesStart + steps + t);
                if (!float.IsFinite(volumeM3) || volumeM3 < 0f
                    || !float.IsFinite(grainMeters) || grainMeters < 0f
                    || (volumeM3 > 0f && grainMeters == 0f))
                {
                    throw new InvalidOperationException(
                        $"Sub-basin outlet {i} produced invalid sediment export at step {t} (volume={volumeM3} m^3, grain={grainMeters} m).");
                }
                exportVolumesM3[t] = VolumeM3.CubicMeters(volumeM3);
                exportGrainSizesMeters[t] = Meter.Create(grainMeters);
            }

            outlets[i] = new StageBOutletResult(
                faces[i],
                DischargeM3PerSec.M3PerSec(dischargeM3PerSec),
                Meter.Create(incisionMeters),
                Array.AsReadOnly(exportVolumesM3),
                Array.AsReadOnly(exportGrainSizesMeters));
            totalOutflowM3PerSec += dischargeM3PerSec;
        }

        double expectedOutflowM3PerSec = (double)baseCellDischargeM3PerSec * basin.InBasinCellCount;
        if (faces.Count > 1 && Math.Abs(totalOutflowM3PerSec - expectedOutflowM3PerSec) > 1e-5 * expectedOutflowM3PerSec)
        {
            throw new InvalidOperationException(
                $"Sub-basin boundary runoff did not close (measured {totalOutflowM3PerSec:F6} m^3/s, expected {expectedOutflowM3PerSec:F6} m^3/s).");
        }

        return (outlets, DischargeM3PerSec.M3PerSec(totalOutflowM3PerSec));
    }

    private static void SumExports(StageBSubBasinOutput output, StageBOutletResult[] outlets)
    {
        for (int t = 0; t < StageBLayout.ErosionSteps; ++t)
        {
            if (outlets.Length == 1)
            {
                output.SedimentExportVolumesM3[t] = outlets[0].SedimentExportVolumesM3[t];
                output.SedimentExportSizesMeters[t] = outlets[0].SedimentExportSizesMeters[t];
                continue;
            }

            double totalVolumeM3 = 0.0;
            double logGrainMoment = 0.0;
            foreach (var outlet in outlets)
            {
                double volumeM3 = outlet.SedimentExportVolumesM3[t].CubicMeters().ToDisplayDouble();
                if (volumeM3 == 0.0)
                    continue;
                totalVolumeM3 += volumeM3;
                logGrainMoment += volumeM3 * Math.Log(outlet.SedimentExportSizesMeters[t].Meters().ToDisplayDouble());
            }

            output.SedimentExportVolumesM3[t] = VolumeM3.CubicMeters(totalVolumeM3);
            output.SedimentExportSizesMeters[t] = totalVolumeM3 == 0.0
                ? Meter.Zero
                : Meter.Create(Math.Exp(logGrainMoment / totalVolumeM3));
        }
    }
}
