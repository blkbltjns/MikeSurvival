#nullable enable
using Godot;

namespace MikeSurvival.Godot;

/// <summary>
/// Manages mouse-lock cursor confinement, Windows Precision Touchpad edge-warp recentering,
/// and drag-look input deltas for the third-person camera.
/// </summary>
internal sealed class MouseLookController
{
    private const float SensitivityRadPerPx = 0.0030f;
    // Warp settlement thresholds prevent synthetic WarpMouse jumps from spiking camera yaw/pitch.
    private const float WarpArriveRadiusPx = 48.0f;
    private const float WarpDepartRadiusPx = 48.0f;
    private const float WarpCloseRadiusPx = 16.0f;
    private const ulong WarpIgnoreTimeoutUsec = 60_000UL;
    private const float WarpEdgeMarginPx = 70.0f;
    private const float MinViewportDimForWarpPx = 160.0f;
    private const float MaxLockedMotionDeltaPx = 110.0f;
    private const float MaxMotionStepPerEventPx = 60.0f;

    private bool _mouseLocked;
    private bool _dragLooking;
    private Vector2? _lastMousePos;
    private bool _ignoringWarp;
    private Vector2 _warpTarget;
    private Vector2 _preWarpPos;
    private ulong _warpIgnoreUntilUsec;

    public bool IsLocked => _mouseLocked;
    public bool IsDragLooking => _dragLooking;

    public void SetLocked(bool locked)
    {
        _mouseLocked = locked;
        _ignoringWarp = false;
        _lastMousePos = null;
        Input.MouseMode = locked
            ? Input.MouseModeEnum.ConfinedHidden
            : Input.MouseModeEnum.Visible;
    }

    public void CancelDrag() => _dragLooking = false;

    public void BeginDrag(Vector2 pos, bool lockCursor)
    {
        _dragLooking = true;
        _lastMousePos = pos;
        if (lockCursor && !_mouseLocked)
            SetLocked(true);
    }

    public void OnFocusLost()
    {
        SetLocked(false);
        _dragLooking = false;
    }

    public bool TryProcessMouseMotion(
        InputEventMouseMotion mm,
        Viewport viewport,
        Vector2 viewSize,
        float sceneRightEdgePx,
        bool sliderDragging,
        float minPitchRad,
        float maxPitchRad,
        ref float yawRad,
        ref float pitchRad)
    {
        if (_ignoringWarp)
        {
            if ((mm.Position.DistanceTo(_warpTarget) < WarpArriveRadiusPx && mm.Position.DistanceTo(_preWarpPos) > WarpDepartRadiusPx)
                || mm.Position.DistanceTo(_warpTarget) < WarpCloseRadiusPx)
            {
                _ignoringWarp = false;
                _lastMousePos = mm.Position;
                return false;
            }
            if (Time.GetTicksUsec() > _warpIgnoreUntilUsec)
            {
                _ignoringWarp = false;
                _lastMousePos = mm.Position;
            }
        }

        if ((_mouseLocked || _dragLooking) && !sliderDragging)
        {
            Vector2 delta = _lastMousePos.HasValue
                ? mm.Position - _lastMousePos.Value
                : mm.Relative;
            if (_mouseLocked && delta.Length() > MaxLockedMotionDeltaPx)
            {
                _lastMousePos = mm.Position;
                return false;
            }
            _lastMousePos = mm.Position;

            float dx = Mathf.Clamp(delta.X, -MaxMotionStepPerEventPx, MaxMotionStepPerEventPx);
            float dy = Mathf.Clamp(delta.Y, -MaxMotionStepPerEventPx, MaxMotionStepPerEventPx);
            yawRad -= dx * SensitivityRadPerPx;
            pitchRad = Mathf.Clamp(pitchRad - dy * SensitivityRadPerPx, minPitchRad, maxPitchRad);

            // In ConfinedHidden mode (reliable on Windows Precision Touchpads where Captured raw-HID can drop motion),
            // recenter the cursor when it approaches the viewport edge.
            if (_mouseLocked && !_ignoringWarp && sceneRightEdgePx > MinViewportDimForWarpPx && viewSize.Y > MinViewportDimForWarpPx)
            {
                if (mm.Position.X < WarpEdgeMarginPx || mm.Position.X > sceneRightEdgePx - WarpEdgeMarginPx
                    || mm.Position.Y < WarpEdgeMarginPx || mm.Position.Y > viewSize.Y - WarpEdgeMarginPx)
                {
                    Vector2 center = new Vector2(sceneRightEdgePx * 0.5f, viewSize.Y * 0.5f);
                    _preWarpPos = mm.Position;
                    _warpTarget = center;
                    _ignoringWarp = true;
                    _warpIgnoreUntilUsec = Time.GetTicksUsec() + WarpIgnoreTimeoutUsec;
                    viewport.WarpMouse(center);
                }
            }
            return true;
        }

        _lastMousePos = mm.Position;
        return false;
    }
}
