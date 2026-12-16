using System;
using MikeSurvival.Model;

namespace MikeSurvival.GpuCompute;

public sealed partial class GpuStageBCompute
{
    internal static string LoadStepShader() => EmbeddedShaders.Load("stageb_basin_step.glsl")
        .Replace("// @clasts", EmbeddedShaders.Load("stageb_clasts.glsl"))
        .Replace("// @materials", EmbeddedShaders.Load("stageb_materials.glsl"));

    // A chunk holds 16 columns. One workgroup handles eight chunks.
    internal static (uint X, uint Y) CreepInteriorGrid(uint chunks, uint rowLimit = 65535)
    {
        uint groups = (chunks + 7u) / 8u;
        uint rows = (groups + rowLimit - 1u) / rowLimit;
        return ((groups + rows - 1u) / rows, rows);
    }

    internal static void ScheduleCreep(int step, long originX, long originZ, bool refined,
        Action<uint,uint> dispatch)
    {
        // 8 builds the chunk map. 4..7 visit pairs within resolved patches.
        // 0..3 visit parent boundaries, including unrefined hillslopes.
        if (refined) dispatch(8, 0);
        int last = refined ? 14 : 6;
        const int substeps = StageBPhysicsConstants.HillSubstepsPerSpaceStep;
        for (int hs = 0; hs < substeps; ++hs)
        {
            int order = step * substeps + hs;
            for (int pass = 0; pass <= last; ++pass)
            {
                int offset = Math.Min(pass, last - pass);
                int face = (order + offset) & 3;
                if (refined && offset < 4) face += 4;
                else face ^= (int)((face < 2 ? originX : originZ) & 1);
                dispatch((uint)face, 2 * pass == last ? 1u : 0u);
            }
        }
    }

    // All cells take the same weathering and routing interval. Physical
    // transfers cross tile boundaries in exactly the same dispatch.
    private void SolveEpochs(StageBSubBasinInput input, Action<uint,uint,uint> dispatch,
        Action<uint,uint> dispatchCreep,
        Action<uint,uint,bool> RunIter, Action ResizeColumns, ClastCapture clasts,
        VulkanComputeDevice.GpuBuffer bufF, Action Begin, Action End, Func<bool> HasColumns, Action RelaxGravity)
    {
        var basin = input.Basin;
        void Dispatch(uint pass, uint ping=0, uint option=0) => dispatch(pass,ping,option);
        for (int step=0;step<StageBPhysicsConstants.ErosionSteps;++step)
        {
            Begin();
            if (step % StageBPhysicsConstants.ErosionStepsPerWeatheringStep == 0)
            {
                Dispatch(22);
                Dispatch(0);
            }
            bool refined = HasColumns();
            ScheduleCreep(step, basin.OriginL3Ix, basin.OriginL3Iz, refined, dispatchCreep);
            if (refined) Dispatch(16);
            End();

            RunIter(5,6,true);
            RunIter(7,8,false);
            Begin();
            Dispatch(17);
            Dispatch(14);
            Dispatch(15);
            Dispatch(23);
            clasts.Record(step,bufF,() => { Begin(); Dispatch(23); });
            ResizeColumns();
            if (step+1<StageBPhysicsConstants.ErosionSteps) clasts.PrepareNext(step+1);
            Begin();
            Dispatch(9);
            End();
            RunIter(11,12,false);

            Begin();
            Dispatch(13);
            End();
            RunIter(20,10,false);
            Begin();
            Dispatch(21,(uint)step);
            End();
            RelaxGravity();
        }

        RunIter(5,6,false);
        RunIter(7,8,false);
    }
}
