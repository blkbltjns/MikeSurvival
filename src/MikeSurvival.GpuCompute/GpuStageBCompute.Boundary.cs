using System;
using MikeSurvival.Model;

namespace MikeSurvival.GpuCompute;

public sealed partial class GpuStageBCompute
{
    // The single-control records are in the uniform and the fixed statistics header.
    // Multiple controls use a sorted table after the five indirect command/count words.
    private const int Steps = StageBPhysicsConstants.ErosionSteps;
    internal const int BoundaryCommandWord = (16+2*Steps+3)&~3;
    internal const int FirstControl = BoundaryCommandWord+5;
    internal const int ControlStride = 7+2*Steps;
    internal static int BoundaryWords(int count) => checked(FirstControl+(count>1 ? count*ControlStride : 0));

    private static void PrepareBoundary(PackedGrid grid, float[] initial, double datum, double baseM,
        uint[] stats, ref GpuStepParams parameters)
    {
        var faces = grid.ResolvedInput.Basin.OutletFaces;
        for (int i=0; i<faces.Count; i++)
        {
            var face=faces[i];
            int p=grid.Pack(face.LogicalCell);
            uint axis=255;
            for (int d=0; d<8; d+=2)
                if (Dx8[d]==face.StepX && Dz8[d]==face.StepZ) axis=(uint)d;
            float control=initial[p], distance=parameters.Dx;
            if (face.ControlAslMeters is Meter elevation)
            {
                control=(float)(elevation.Meters().ToDisplayDouble()-datum-baseM);
                distance=(float)face.ControlDistanceMeters.Meters().ToDisplayDouble();
            }
            if (!float.IsFinite(control) || !float.IsFinite(distance) || distance<=0)
                throw new InvalidOperationException("Invalid historical outlet control.");
            if (faces.Count==1)
            {
                parameters.OutletAxis=axis;
                parameters.OutletControl=control;
                parameters.OutletDistance=distance;
                return;
            }
            if (axis>=8 || distance<=parameters.Dx*0.5f)
                throw new InvalidOperationException("Each competing control must lie across its surveyed face.");
            int j=FirstControl+i*ControlStride;
            stats[j]=(uint)face.LogicalCell;
            stats[j+1]=axis;
            stats[j+2]=BitConverter.SingleToUInt32Bits(control);
            stats[j+3]=BitConverter.SingleToUInt32Bits(distance);
        }
        stats[12]=(uint)faces.Count;
    }

    private StageBOutletResult[] ReadBoundary(PackedGrid grid, uint[] stats, float baseQ)
    {
        var basin=grid.ResolvedInput.Basin;
        var faces=basin.OutletFaces;
        var outlets=new StageBOutletResult[faces.Count];
        float Value(int i) => BitConverter.UInt32BitsToSingle(stats[i]);
        double total=0;
        LastOutletIncisionMeters=Meter.Zero;
        for (int i=0; i<faces.Count; i++)
        {
            bool single=faces.Count==1;
            int j=FirstControl+i*ControlStride;
            int series=single ? 16 : j+7;
            float rate=Value(single ? 14 : j+5);
            float cut=Value(single ? 4 : j+6);
            if (!float.IsFinite(rate) || rate<0 || !float.IsFinite(cut))
                throw new InvalidOperationException("Nonphysical historical outlet result.");
            var volume=new VolumeM3[Steps];
            var size=new Meter[Steps];
            for (int t=0; t<Steps; t++)
            {
                float v=Value(series+t), grain=Value(series+Steps+t);
                if (!float.IsFinite(v) || v<0 || !float.IsFinite(grain) || grain<0 || (v>0 && grain==0))
                    throw new InvalidOperationException("Invalid historical sediment export.");
                volume[t]=VolumeM3.CubicMeters(v);
                size[t]=Meter.Create(grain);
            }
            outlets[i]=new StageBOutletResult(faces[i],DischargeM3PerSec.M3PerSec(rate),Meter.Create(cut),
                Array.AsReadOnly(volume),Array.AsReadOnly(size));
            LastOutletIncisionMeters=Meter.Max(LastOutletIncisionMeters,outlets[i].IncisionMeters);
            total+=rate;
        }
        double expected=(double)baseQ*basin.InBasinCellCount;
        if (faces.Count>1 && Math.Abs(total-expected)>1e-5*expected)
            throw new InvalidOperationException("Historical boundary runoff does not close.");
        LastGeologicOutflowM3PerSec=DischargeM3PerSec.M3PerSec(total);
        return outlets;
    }

    private static void SumExports(StageBSubBasinOutput output, StageBOutletResult[] outlets)
    {
        for (int t=0; t<Steps; ++t)
        {
            if (outlets.Length==1)
            {
                output.SedimentExportVolumesM3[t]=outlets[0].SedimentExportVolumesM3[t];
                output.SedimentExportSizesMeters[t]=outlets[0].SedimentExportSizesMeters[t];
                continue;
            }
            double total=0, moment=0;
            foreach (var outlet in outlets)
            {
                double v=outlet.SedimentExportVolumesM3[t].CubicMeters().ToDisplayDouble();
                if (v==0) continue;
                total+=v;
                moment+=v*Math.Log(outlet.SedimentExportSizesMeters[t].Meters().ToDisplayDouble());
            }
            output.SedimentExportVolumesM3[t]=VolumeM3.CubicMeters(total);
            output.SedimentExportSizesMeters[t]=total==0 ? Meter.Zero : Meter.Create(Math.Exp(moment/total));
        }
    }
}
