using MikeSurvival.Model;

namespace MikeSurvival.GpuCompute;

public sealed partial class GpuStageBCompute
{
    internal const int F_JOINTS = 4;
    internal const int CfgInitialMobileDepth = 23;
    private const int CfgInitialGrain = 24;

    private static void PopulateMaterialConfig(uint[] cfg)
    {
        SetF(cfg, CfgInitialMobileDepth, StageBPhysicsConstants.InitialMobileDepthMeters.Meters().ToDisplayDouble());
        SetF(cfg, CfgInitialGrain, StageBPhysicsConstants.InitialGrainDiameterMeters.Meters().ToDisplayDouble());
    }
}
