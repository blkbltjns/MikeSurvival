namespace MikeSurvival.Model;

/// <summary>Volume inputs and ice on the same surface as the runoff ledger.</summary>
public interface ISurfaceWaterColumns
{
    void PublishResidentHydrology();
    Meter SampleSurfaceIceMeters(Meter xMeters, Meter zMeters);
    bool ApplyWaterDepth2m(Meter xMeters, Meter zMeters, Meter depthMeters, Meter? targetAslMeters, Fraction coverageFrac);
    bool ApplyObstacleHeight2m(Meter xMeters, Meter zMeters, Meter signedHeightMeters);
}

/// <summary>Natural changes relative to the initial bed, exclusive of local edits.</summary>
public interface IMobileBedSource
{
    /// <summary>Stage is absent when the interpolation stencil is dry.</summary>
    bool TrySampleColumn(Meter xMeters, Meter zMeters, out Meter deltaMeters, out Meter? stageAslMeters,
        out Fraction saturationFrac, out SpeedMps speedMps, out Fraction dirXFrac, out Fraction dirZFrac);

    bool TrySampleBedDeltaMeters(Meter xMeters, Meter zMeters, out Meter deltaMeters);
}

/// <summary>Section integration requires a bounded survey and a single published time slice.</summary>
public interface IWaterSectionSource
{
    int PublicationRevision { get; }
    void MeasureSection(Meter xMeters, Meter zMeters, Fraction flowX, Fraction flowZ,
        out Meter widthMeters, out DischargeM3PerSec dischargeM3PerSec);
}

/// <summary>Immutable presentation view of completed routing steps.</summary>
public interface ILiveWaterView : IMobileBedSource, IWaterSectionSource
{
    bool HasSurfaceWater(Meter xMeters, Meter zMeters);
    Meter SampleSurfaceIceMeters(Meter xMeters, Meter zMeters);
}
