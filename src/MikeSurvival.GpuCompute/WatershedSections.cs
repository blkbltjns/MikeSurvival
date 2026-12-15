using System;
using MikeSurvival.Model;

namespace MikeSurvival.GpuCompute;

public sealed partial class GpuWatershedCompute
{
    private int _publicationRevision;
    public int PublicationRevision => System.Threading.Volatile.Read(ref _publicationRevision);

    /// <summary>Integrate specific discharge projected on the section normal.
    /// Countercurrents subtract before reporting the magnitude. Survey ends at
    /// dry ground or the edge of the published domain.</summary>
    public void MeasureSection(Meter xMeters, Meter zMeters, Fraction flowX, Fraction flowZ,
        out Meter widthMeters, out DischargeM3PerSec dischargeM3PerSec)
        => ReadSection(_snapshots,xMeters,zMeters,flowX,flowZ,out widthMeters,out dischargeM3PerSec);

    private static void ReadSection(BasinSnapshot[] snapshots,Meter xMeters, Meter zMeters, Fraction flowX, Fraction flowZ,
        out Meter widthMeters, out DischargeM3PerSec dischargeM3PerSec)
    {
        widthMeters = Meter.Zero;
        dischargeM3PerSec = DischargeM3PerSec.Zero;
        if (snapshots.Length == 0 || (flowX == Fraction.Zero && flowZ == Fraction.Zero)) return;
        var step = UnifiedWatershedConstants.CellSizeMeters;
        double ux = flowX.ToDisplayDouble(), uz = flowZ.ToDisplayDouble();
        double sum = 0;
        if (!SampleResident(snapshots,xMeters,zMeters,out var center,fine:true) || center.Depth <= 0) return;
        if (center.UsesWetGrid) step *= Fraction.Of(0.25);
        int count = 1;
        sum += center.Qx * ux + center.Qz * uz;
        for (int sign = -1; sign <= 1; sign += 2)
        {
            for (int k = 1; ; k++)
            {
                var offset = step * Fraction.Of(sign*k);
                if (!SampleResident(snapshots, xMeters-offset*flowZ, zMeters+offset*flowX,
                    out var sample,fine:center.UsesWetGrid) || sample.Depth <= 0) break;
                count++;
                sum += sample.Qx * ux + sample.Qz * uz;
            }
        }
        widthMeters = step * Fraction.Of(count);
        dischargeM3PerSec = DischargeM3PerSec.M3PerSec(Math.Abs(sum) * step.Meters().ToDisplayDouble());
    }
}
