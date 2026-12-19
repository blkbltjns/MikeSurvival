#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace MikeSurvival.Godot;

internal struct FramePerfMetrics
{
    public double FrameMs, ViewportCpuMs, ViewportGpuMs;
    public double ProcessMs;
    public double RenderAndEngineMs;
    public double EnvMs;
    public double WorldAdvanceMs;
    public double ReadoutMs;
    public double StreamerMs;
    public double DynFocusMs;
    public double ParticlesMs;
    public double LightningPollMs;
    public double DirtyBedMs;
    public double CameraMs;
    public double DynRenderSyncMs;
    public double MeshRebuildMs;
    public double SurfaceTexMs;
    public double MaskTexMs;
    public double ObstaclesMs;
    public double AtmoMs;
    public double HudMs;
    public double AudioMs;
    public double DrawCalls;
    public double Primitives;
    public double RenderObjects;
}

/// <summary>
/// Accumulates last, average, and peak frame-timing telemetry for <c>GET /status</c> (<c>perf.*</c>).
/// </summary>
internal sealed class FramePerfTracker
{
    private int _frameCount;
    private FramePerfMetrics _last;
    private FramePerfMetrics _sum;
    private FramePerfMetrics _peak;
    private bool _hasPrevProcessEnd;
    private long _prevProcessEndTicks;

    public void ResetPreviousFrameTimestamp() => _hasPrevProcessEnd = false;

    public void MarkProcessEnd()
    {
        _prevProcessEndTicks = Stopwatch.GetTimestamp();
        _hasPrevProcessEnd = true;
    }

    public double BeginProcessAndGetRenderAndEngineMs(out long processStartTicks)
    {
        processStartTicks = Stopwatch.GetTimestamp();
        return _hasPrevProcessEnd
            ? GodotMath.StopwatchTicksToMilliseconds(processStartTicks - _prevProcessEndTicks)
            : 0.0;
    }

    public void Record(in FramePerfMetrics s)
    {
        _last = s;
        _frameCount++;

        _sum.FrameMs += s.FrameMs;
        _sum.ViewportCpuMs += s.ViewportCpuMs;
        _sum.ViewportGpuMs += s.ViewportGpuMs;
        _sum.ProcessMs += s.ProcessMs;
        _sum.RenderAndEngineMs += s.RenderAndEngineMs;
        _sum.EnvMs += s.EnvMs;
        _sum.WorldAdvanceMs += s.WorldAdvanceMs;
        _sum.ReadoutMs += s.ReadoutMs;
        _sum.StreamerMs += s.StreamerMs;
        _sum.DynFocusMs += s.DynFocusMs;
        _sum.ParticlesMs += s.ParticlesMs;
        _sum.LightningPollMs += s.LightningPollMs;
        _sum.DirtyBedMs += s.DirtyBedMs;
        _sum.CameraMs += s.CameraMs;
        _sum.DynRenderSyncMs += s.DynRenderSyncMs;
        _sum.MeshRebuildMs += s.MeshRebuildMs;
        _sum.SurfaceTexMs += s.SurfaceTexMs;
        _sum.MaskTexMs += s.MaskTexMs;
        _sum.ObstaclesMs += s.ObstaclesMs;
        _sum.AtmoMs += s.AtmoMs;
        _sum.HudMs += s.HudMs;
        _sum.AudioMs += s.AudioMs;
        _sum.DrawCalls += s.DrawCalls;
        _sum.Primitives += s.Primitives;
        _sum.RenderObjects += s.RenderObjects;

        _peak.ViewportCpuMs = Math.Max(_peak.ViewportCpuMs, s.ViewportCpuMs);
        _peak.ViewportGpuMs = Math.Max(_peak.ViewportGpuMs, s.ViewportGpuMs);
        _peak.FrameMs = Math.Max(_peak.FrameMs, s.FrameMs);
        _peak.ProcessMs = Math.Max(_peak.ProcessMs, s.ProcessMs);
        _peak.RenderAndEngineMs = Math.Max(_peak.RenderAndEngineMs, s.RenderAndEngineMs);
        _peak.EnvMs = Math.Max(_peak.EnvMs, s.EnvMs);
        _peak.WorldAdvanceMs = Math.Max(_peak.WorldAdvanceMs, s.WorldAdvanceMs);
        _peak.ReadoutMs = Math.Max(_peak.ReadoutMs, s.ReadoutMs);
        _peak.StreamerMs = Math.Max(_peak.StreamerMs, s.StreamerMs);
        _peak.DynFocusMs = Math.Max(_peak.DynFocusMs, s.DynFocusMs);
        _peak.ParticlesMs = Math.Max(_peak.ParticlesMs, s.ParticlesMs);
        _peak.LightningPollMs = Math.Max(_peak.LightningPollMs, s.LightningPollMs);
        _peak.DirtyBedMs = Math.Max(_peak.DirtyBedMs, s.DirtyBedMs);
        _peak.CameraMs = Math.Max(_peak.CameraMs, s.CameraMs);
        _peak.DynRenderSyncMs = Math.Max(_peak.DynRenderSyncMs, s.DynRenderSyncMs);
        _peak.MeshRebuildMs = Math.Max(_peak.MeshRebuildMs, s.MeshRebuildMs);
        _peak.SurfaceTexMs = Math.Max(_peak.SurfaceTexMs, s.SurfaceTexMs);
        _peak.MaskTexMs = Math.Max(_peak.MaskTexMs, s.MaskTexMs);
        _peak.ObstaclesMs = Math.Max(_peak.ObstaclesMs, s.ObstaclesMs);
        _peak.AtmoMs = Math.Max(_peak.AtmoMs, s.AtmoMs);
        _peak.HudMs = Math.Max(_peak.HudMs, s.HudMs);
        _peak.AudioMs = Math.Max(_peak.AudioMs, s.AudioMs);
        _peak.DrawCalls = Math.Max(_peak.DrawCalls, s.DrawCalls);
        _peak.Primitives = Math.Max(_peak.Primitives, s.Primitives);
        _peak.RenderObjects = Math.Max(_peak.RenderObjects, s.RenderObjects);
    }

    public Dictionary<string, object> SerializeForStatus()
    {
        double invCount = _frameCount > 0 ? 1.0 / _frameCount : 0.0;
        return Serialize(
            in _last,
            1.0,
            frameCount: _frameCount,
            avg: Serialize(in _sum, invCount),
            peak: Serialize(in _peak, 1.0));
    }

    private static Dictionary<string, object> Serialize(
        in FramePerfMetrics m,
        double scale,
        int frameCount = -1,
        object? avg = null,
        object? peak = null)
    {
        var dict = new Dictionary<string, object>(32);
        if (frameCount >= 0)
            dict["frame_count"] = frameCount;
        dict["viewport_gpu_ms"] = Math.Round(m.ViewportGpuMs * scale, 3);
        dict["viewport_cpu_ms"] = Math.Round(m.ViewportCpuMs * scale, 3);
        dict["frame_ms"] = Math.Round(m.FrameMs * scale, 3);
        dict["process_ms"] = Math.Round(m.ProcessMs * scale, 3);
        dict["render_and_engine_ms"] = Math.Round(m.RenderAndEngineMs * scale, 3);
        dict["env_ms"] = Math.Round(m.EnvMs * scale, 3);
        dict["world_advance_ms"] = Math.Round(m.WorldAdvanceMs * scale, 3);
        dict["readout_ms"] = Math.Round(m.ReadoutMs * scale, 3);
        dict["streamer_ms"] = Math.Round(m.StreamerMs * scale, 3);
        dict["dyn_focus_ms"] = Math.Round(m.DynFocusMs * scale, 3);
        dict["particles_ms"] = Math.Round(m.ParticlesMs * scale, 3);
        dict["lightning_poll_ms"] = Math.Round(m.LightningPollMs * scale, 3);
        dict["dirty_bed_ms"] = Math.Round(m.DirtyBedMs * scale, 3);
        dict["camera_ms"] = Math.Round(m.CameraMs * scale, 3);
        dict["dyn_render_sync_ms"] = Math.Round(m.DynRenderSyncMs * scale, 3);
        dict["mesh_rebuild_ms"] = Math.Round(m.MeshRebuildMs * scale, 3);
        dict["surface_tex_ms"] = Math.Round(m.SurfaceTexMs * scale, 3);
        dict["mask_tex_ms"] = Math.Round(m.MaskTexMs * scale, 3);
        dict["obstacles_ms"] = Math.Round(m.ObstaclesMs * scale, 3);
        dict["atmo_ms"] = Math.Round(m.AtmoMs * scale, 3);
        dict["hud_ms"] = Math.Round(m.HudMs * scale, 3);
        dict["audio_ms"] = Math.Round(m.AudioMs * scale, 3);
        dict["draw_calls"] = Math.Round(m.DrawCalls * scale, 1);
        dict["primitives"] = Math.Round(m.Primitives * scale, 1);
        dict["render_objects"] = Math.Round(m.RenderObjects * scale, 1);
        if (avg != null)
            dict["avg"] = avg;
        if (peak != null)
            dict["peak"] = peak;
        return dict;
    }
}
