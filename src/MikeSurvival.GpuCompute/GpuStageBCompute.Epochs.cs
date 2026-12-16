using System;
using MikeSurvival.Model;

namespace MikeSurvival.GpuCompute;

public sealed partial class GpuStageBCompute
{
    internal static string LoadStepShader() => EmbeddedShaders.Load("stageb_basin_step.glsl")
        .Replace("// @clasts", EmbeddedShaders.Load("stageb_clasts.glsl"))
        .Replace("// @materials", EmbeddedShaders.Load("stageb_materials.glsl"));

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
            for (int hs=0;hs<StageBPhysicsConstants.HillSubstepsPerSpaceStep;++hs)
            {
                int order=step*StageBPhysicsConstants.HillSubstepsPerSpaceStep+hs;
                for (int pass=0;pass<7;++pass)
                {
                    int face=(order+Math.Min(pass,6-pass))&3;
                    long origin=face<2 ? basin.OriginL3Ix : basin.OriginL3Iz;
                    dispatchCreep((uint)(face^(int)(origin&1)),pass==3 ? 1u : 0u);
                }
            }
            if (HasColumns()) Dispatch(16);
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
