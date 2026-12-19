using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using MikeSurvival.Model;

namespace MikeSurvival.GpuCompute;

public sealed partial class GpuWatershedCompute
{
    private sealed partial class ResidentSubBasin
    {
        public List<WatershedRoutingHistory.ActionAt>? History;
        public int InputCursor;
        public bool AwaitingInput;
    }

    private readonly record struct Target(ResidentSubBasin Basin, int Index, int Tile);

    private static bool TryTarget(ResidentSubBasin b, WaterColumnInput input, out Target target)
    {
        target = default;
        if (!b.Descriptor.TryWorldToCell(input.XMeters, input.ZMeters, out int x, out int z))
            return false;
        int index = b.ToPublishedStorageIndex(z * b.Width + x);
        if (index < 0 || (b.CpuStatics[index].PackedBioFlags & InBasinFlagBit) == 0u)
            return false;
        target = new Target(b, index, (z >> 4) * b.TilesX + (x >> 4));
        return true;
    }

    private bool ResolveInput(WaterColumnInput input, out Target target)
    {
        target = default;
        foreach (var b in _residentBasins.Values)
        {
            if (b.AwaitingInput || !MayEdit(b) || !TryTarget(b, input, out var candidate))
                continue;
            if (target.Basin != null)
                return false;
            target = candidate;
        }
        if (!_activeOnly)
        {
            foreach (var page in _pages.Values)
            {
                if (page.State.Basin.AwaitingInput || !TryTarget(page.State.Basin, input, out var candidate))
                    continue;
                if (target.Basin != null)
                    return false;
                target = candidate;
            }
        }
        return target.Basin != null;
    }

    private bool ApplySingleInput(WaterColumnInput input)
        => RunOnGpuThread(() => ApplyInputsOnWorker([input], publish: false));

    /// <summary>
    /// Atomically applies a batch of player terrain or liquid column edits on the GPU worker and
    /// immediately publishes the updated resident hydrology snapshot.
    /// </summary>
    public bool TryApplyInputs(ReadOnlySpan<WaterColumnInput> inputs)
    {
        if (inputs.IsEmpty)
            return true;
        var action = inputs.ToArray();
        return RunOnGpuThread(() => ApplyInputsOnWorker(action, publish: true));
    }

    private bool ApplyInputsOnWorker(WaterColumnInput[] action, bool publish)
    {
        var targets = new Target[action.Length];
        for (int k = 0; k < action.Length; ++k)
        {
            if (action[k].Kind is < WaterInputKind.Earth or > WaterInputKind.Fill
                || action[k].Kind != action[0].Kind
                || !ResolveInput(action[k], out targets[k]))
                return false;
            var b = targets[k].Basin;
            if (publish && (b.LastCanonicalMinute != _publishedMinute
                || !Array.Exists(_snapshots, s => ReferenceEquals(s.Basin, b))))
                return false;
            if (targets[0].Basin.LastCanonicalMinute != b.LastCanonicalMinute
                || !ReferenceEquals(targets[0].Basin.History, b.History))
                return false;
        }

        var owner = targets[0].Basin;
        var history = owner.History;
        if (history != null)
        {
            if (history.Count > 0 && history[^1].MinuteIndex > owner.LastCanonicalMinute)
                return false;

            // Advance each target basin over any unrelated actions already recorded at <= its current minute
            // without touching sibling basins that may be at different canonical minutes.
            foreach (var t in targets)
            {
                if (t.Basin.InputCursor < history.Count)
                    ReplayInputs(t.Basin);
                if (t.Basin.InputCursor != history.Count)
                    return false;
            }
        }

        for (int k = 0; k < action.Length; ++k)
            ChangeColumn(targets[k], action[k]);

        if (history != null)
        {
            history.Add(new WatershedRoutingHistory.ActionAt(owner.LastCanonicalMinute, action));
            int nextCursor = history.Count;
            for (int k = 0; k < targets.Length; ++k)
                targets[k].Basin.InputCursor = nextCursor;
        }
        if (publish)
            PublishResidentHydrologyOnWorker();
        return true;
    }

    private WaterColumnInput? BindHistoryOnWorker(UnifiedSubBasinId id, WatershedRoutingHistory history)
    {
        var b = _residentBasins.TryGetValue(id, out var resident) ? resident : _pages[id].State.Basin;
        if (b.History != null && !ReferenceEquals(b.History, history.Actions))
            throw new InvalidOperationException("A different water history requires a new initial state.");
        b.History = history.Actions;

        // A fresh surface must cover every touched column of any action it
        // intersects. Inspect this before mutating the initial state or clock.
        for (int i = b.InputCursor; i < history.Actions.Count; ++i)
        {
            bool present = false;
            WaterColumnInput? missing = null;
            foreach (var input in history.Actions[i].Inputs)
            {
                if (TryTarget(b, input, out _)) present = true;
                else missing ??= input;
                if (present && missing.HasValue)
                {
                    b.AwaitingInput = true;
                    if (ReferenceEquals(b, _primaryBasin))
                        WithdrawAllPublicationsOnWorker();
                    return missing;
                }
            }
        }
        b.AwaitingInput = false;
        ReplayInputs(b);
        return null;
    }

    // Inputs at boundary n precede forcing for [n, n+1). Storage order and
    // changing outlet identities cannot change the cells that received them.
    private void ReplayInputs(ResidentSubBasin b)
    {
        if (b.History is not { } history)
            return;
        while (b.InputCursor < history.Count)
        {
            var action = history[b.InputCursor];
            if (action.MinuteIndex > b.LastCanonicalMinute)
                return;
            var targets = new Target[action.Inputs.Length];
            int found = 0;
            foreach (var input in action.Inputs)
            {
                if (TryTarget(b, input, out var t))
                    targets[found++] = t;
            }
            if (found != 0)
            {
                if (found != targets.Length || action.MinuteIndex != b.LastCanonicalMinute)
                    throw new InvalidOperationException("A routed state must represent the whole interaction at its original time.");
                for (int k = 0; k < found; ++k)
                    ChangeColumn(targets[k], action.Inputs[k]);
            }
            ++b.InputCursor;
        }
    }

    private void ChangeColumn(Target t, WaterColumnInput input)
    {
        var b = t.Basin;
        _editedBasins.Add(b.Descriptor.Id);
        int i = t.Index;
        _pages.TryGetValue(b.Descriptor.Id, out var page);
        if (input.Kind is WaterInputKind.Liquid or WaterInputKind.Fill)
        {
            ChangeLiquid(b, page.State, page.Tiles, i, t.Tile, input);
            return;
        }

        float change = (float)input.DeltaMeters.Meters().ToDisplayDouble();
        b.DisplayTerrain.BeforeSolidEdit(i, b.CpuStatics[i].ElevAslMeters);
        _liveView = null;
        b.CpuStatics[i].ElevAslMeters += change;
        if (input.Kind == WaterInputKind.Earth)
            ChangeCover(b, i, change, page.State);
        if (page.State != null)
        {
            MemoryMarshal.Cast<byte, uint>(page.Tiles.AsSpan())[t.Tile] |= 5u;
            return;
        }
        _unpublishedTerrainInput = true;
        ulong byteOffset = TerrainUpload.HeaderBytes + 4UL * (ulong)i * (uint)b.TerrainStride;
        _vk!.BufferUpdate(b.BufStatic!, byteOffset, MemoryMarshal.AsBytes(b.CpuStatics.AsSpan(i, 1))[..8]);
        uint wetInBasinTileFlag = 5u;
        _vk.BufferUpdate(
            b.BufTileFlags!,
            4UL * (ulong)t.Tile,
            MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref wetInBasinTileFlag, 1)));
    }
}
