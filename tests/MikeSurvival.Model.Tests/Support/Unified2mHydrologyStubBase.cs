using System;
using System.Threading;

namespace MikeSurvival.Model.Tests;

/// <summary>
/// Reusable base stub for <see cref="IUnified2mHydrologySource"/> test doubles with safe
/// dry defaults and an explicit <see cref="BumpPublicationRevision"/> invalidation counter.
/// </summary>
internal abstract class Unified2mHydrologyStubBase : IUnified2mHydrologySource
{
    private int _publicationRevision;

    public int PublicationRevision => Volatile.Read(ref _publicationRevision);

    public void BumpPublicationRevision() => Interlocked.Increment(ref _publicationRevision);

    public virtual WaterControlReader? CaptureWaterControls() => null;

    public virtual bool HasSurfaceWater(Meter xMeters, Meter zMeters)
        => TrySampleAt(xMeters, zMeters, out _, out _, out Meter depth, out _, out _, out _)
            && depth > Meter.Zero;

    public virtual Meter SampleSurfaceIceMeters(Meter xMeters, Meter zMeters) => Meter.Zero;

    public virtual bool TrySampleColumn(
        Meter xMeters,
        Meter zMeters,
        out Meter bedDeltaMeters,
        out Meter? waterSurfaceAslMeters,
        out Fraction soilSaturationFrac,
        out SpeedMps flowSpeedMps,
        out Fraction flowDirXFrac,
        out Fraction flowDirZFrac)
    {
        bedDeltaMeters = Meter.Zero;
        bool covered = TrySampleAt(
            xMeters, zMeters,
            out _, out soilSaturationFrac, out Meter depthMeters,
            out flowSpeedMps, out flowDirXFrac, out flowDirZFrac);
        waterSurfaceAslMeters = covered && TryGetWaterSurfaceAslMeters(xMeters, zMeters, depthMeters, out Meter stageAsl)
            ? stageAsl
            : null;
        return covered;
    }

    protected virtual bool TryGetWaterSurfaceAslMeters(
        Meter xMeters,
        Meter zMeters,
        Meter surfaceDepthMeters,
        out Meter waterSurfaceAslMeters)
    {
        waterSurfaceAslMeters = Meter.Zero;
        return false;
    }

    public virtual bool TrySampleBedDeltaMeters(Meter xMeters, Meter zMeters, out Meter deltaMeters)
    {
        deltaMeters = Meter.Zero;
        return false;
    }

    public virtual void MeasureSection(
        Meter xMeters,
        Meter zMeters,
        Fraction flowX,
        Fraction flowZ,
        out Meter widthMeters,
        out DischargeM3PerSec dischargeM3PerSec)
    {
        widthMeters = Meter.Zero;
        dischargeM3PerSec = DischargeM3PerSec.Zero;
    }

    public virtual bool TryApplyInputs(ReadOnlySpan<WaterColumnInput> inputs)
    {
        BumpPublicationRevision();
        return true;
    }

    public abstract bool TrySampleAt(
        Meter xMeters,
        Meter zMeters,
        out Meter snowSweMeters,
        out Fraction soilSaturationFrac,
        out Meter surfaceDepthMeters,
        out SpeedMps flowSpeedMps,
        out Fraction flowDirXFrac,
        out Fraction flowDirZFrac);

    public virtual bool TrySampleClimateSummary(
        Meter xMeters,
        Meter zMeters,
        out UnifiedCell2mClimateSummary summary)
    {
        summary = default;
        return false;
    }
}
