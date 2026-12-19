using System;
using MikeSurvival.Model;

namespace MikeSurvival.GpuCompute;

public sealed partial class GpuStageBCompute
{
    internal static string LoadStepShader() => EmbeddedShaders.Load("stageb_basin_step.glsl");

    // A chunk holds 16 columns; one creep workgroup handles eight chunks.
    internal static (uint X, uint Y) CreepInteriorGrid(uint chunks, uint rowLimit = StageBLayout.MaxWorkgroupsPerAxis)
    {
        if (chunks == 0u)
            return (0u, 0u);
        if (rowLimit == 0u)
            throw new ArgumentOutOfRangeException(nameof(rowLimit), "Creep workgroup row limit must be positive.");
        uint groups = (chunks + 7u) / 8u;
        uint rows = (groups + rowLimit - 1u) / rowLimit;
        return ((groups + rows - 1u) / rows, rows);
    }

    internal static void ScheduleCreep(
        int step,
        long originL3Ix,
        long originL3Iz,
        bool refined,
        Action<uint, uint> dispatch,
        Func<bool>? isCancelled = null)
    {
        // Global L3-coordinate parity ((originL3 & 1)) aligns red-black face colors across
        // adjacent L3 pages because StageBL3Container.SideL0 (27) is odd (asserted in StageBLayout).
        // Pass 8 builds the chunk map; 4..7 visit pairs within refined patches;
        // 0..3 visit parent boundaries, including unrefined hillslopes.
        if (refined)
        {
            dispatch((uint)StageBCreepPass.MapChunks, 0u);
            if (isCancelled?.Invoke() == true)
                return;
        }

        int lastPass = refined ? 14 : 6;
        const int substeps = StageBPhysicsConstants.HillSubstepsPerSpaceStep;
        for (int substep = 0; substep < substeps; ++substep)
        {
            int order = step * substeps + substep;
            for (int pass = 0; pass <= lastPass; ++pass)
            {
                int offset = Math.Min(pass, lastPass - pass);
                int face = (order + offset) & 3;
                if (refined && offset < 4)
                    face += (int)StageBCreepPass.InteriorMin;
                else
                    face ^= (int)((face < 2 ? originL3Ix : originL3Iz) & 1L);

                dispatch((uint)face, 2 * pass == lastPass ? 1u : 0u);
                if (isCancelled?.Invoke() == true)
                    return;
            }
        }
    }

    // All cells take the same weathering, creep, and river-routing intervals so physical
    // transfers cross tile boundaries in identical dispatches regardless of discovery order.
    private static void SolveEpochs(StageBSolveContext context)
    {
        var basin = context.Input.Basin;
        for (int step = 0; step < StageBPhysicsConstants.ErosionSteps; ++step)
        {
            if (context.IsCancelled)
                return;

            RunWeatheringAndCreepPhase(context, step, basin.OriginL3Ix, basin.OriginL3Iz);
            if (context.IsCancelled)
                return;

            RunDrainageAndHydraulicsPhase(context, step);
            if (context.IsCancelled)
                return;

            RunIncisionAndDepositionPhase(context, step);
            if (context.IsCancelled)
                return;

            context.RelaxGravity();
            if (context.IsCancelled)
                return;

            context.LaunchClastHistoryAdvance(step);
            if (step + 1 < StageBPhysicsConstants.ErosionSteps)
                context.PrepareNextClastStep(step + 1);
        }

        context.RunSweep(StageBPass.FillInit, StageBPass.FillSweep, refreshSurface: false);
        if (context.IsCancelled)
            return;
        context.RunSweep(StageBPass.FlowInit, StageBPass.FlowSweep, refreshSurface: false);
    }

    private static void RunWeatheringAndCreepPhase(StageBSolveContext context, int step, long originL3Ix, long originL3Iz)
    {
        context.BeginBatch(StageBPacingPhase.Creep);
        if (step % StageBPhysicsConstants.ErosionStepsPerWeatheringStep == 0)
        {
            context.DispatchInBasin(StageBPass.SurveyFreeFace);
            context.DispatchInBasin(StageBPass.ProduceMaterial);
        }

        bool hasColumns = context.HasColumns;
        ScheduleCreep(step, originL3Ix, originL3Iz, hasColumns, context.DispatchCreep, () => context.IsCancelled);
        if (context.IsCancelled)
            return;
        // Reconcile sub-cell columns with parent soil means and check conservation error after creep.
        if (hasColumns)
            context.DispatchInBasin(StageBPass.ReconcileColumns, option: 1u);
        context.EndBatch(splitByBudget: false);
    }

    private static void RunDrainageAndHydraulicsPhase(StageBSolveContext context, int step)
    {
        context.RunSweep(StageBPass.FillInit, StageBPass.FillSweep, refreshSurface: true);
        if (context.IsCancelled)
            return;
        context.RunSweep(StageBPass.FlowInit, StageBPass.FlowSweep, refreshSurface: false);
        if (context.IsCancelled)
            return;

        context.BeginBatch(StageBPacingPhase.RiverSweep);
        context.DispatchInBasin(StageBPass.NormalDepth);
        context.DispatchInBasin(StageBPass.CrossSection);
        context.DispatchInBasin(StageBPass.AllocatePatch);
        context.DispatchInBasin(StageBPass.ClastJournal);
        uint usedChunks = context.CaptureClastPassAAndReadChunkCount(step);
        if (context.IsCancelled)
            return;

        context.ResizeColumns(usedChunks);
    }

    private static void RunIncisionAndDepositionPhase(StageBSolveContext context, int step)
    {
        context.BeginBatch(StageBPacingPhase.RiverSweep);
        context.DispatchInBasin(StageBPass.DistributePower);
        context.EndBatch(splitByBudget: false);
        if (context.IsCancelled)
            return;

        context.RunSweep(StageBPass.IncisionInit, StageBPass.IncisionSweep, refreshSurface: false);
        if (context.IsCancelled)
            return;

        context.PrepareClastPassB();
        context.BeginBatch(StageBPacingPhase.RiverSweep);
        context.DispatchInBasin(StageBPass.CommitIncision);
        context.DispatchInBasin(StageBPass.ClastJournal);
        context.CaptureClastPassB(step);
        if (context.IsCancelled)
            return;

        context.RunSweep(StageBPass.SedimentInit, StageBPass.SedimentSweep, refreshSurface: false);
        if (context.IsCancelled)
            return;

        context.BeginBatch(StageBPacingPhase.RiverSweep);
        context.DispatchInBasin(StageBPass.SettleSediment, ping: (uint)step);
        context.EndBatch(splitByBudget: false);
    }
}
