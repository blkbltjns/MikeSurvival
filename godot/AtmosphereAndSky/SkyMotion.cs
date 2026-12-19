using System;
using System.Runtime.InteropServices;
using Godot;
using Godot.Collections;

namespace MikeSurvival.Godot;

/// <summary>Supply sky velocity to Forward+ temporal antialiasing for a centered perspective camera.</summary>
public sealed partial class SkyMotion : CompositorEffect
{
    // The opaque pass writes velocities at geometry pixels. Godot draws the
    // sky into color only. At clear reverse-Z depth, transport its ray to
    // the previous frame without a translation or a second temporal jitter.
    private const string ComputeShader = """
        #version 450
        layout(local_size_x=8, local_size_y=8) in;
        layout(set=0, binding=0) uniform sampler2D depth;
        layout(rg16f, set=0, binding=1) uniform restrict writeonly image2D velocity;
        layout(push_constant, std430) uniform Reprojection {
            mat3 current_to_previous;
        } camera;

        void main() {
            ivec2 xy = ivec2(gl_GlobalInvocationID.xy);
            ivec2 size = imageSize(velocity);
            if (any(greaterThanEqual(xy, size)) || texelFetch(depth, xy, 0).r != 0.0) {
                return;
            }
            vec2 uv = (vec2(xy) + 0.5) / vec2(size);
            vec3 previous = camera.current_to_previous * vec3(2.0 * uv - 1.0, 1.0);
            // A full screen displacement is already outside history. Bound
            // the encoding at the projection singularity and behind the eye.
            vec2 motion = previous.z > 0.0
                ? clamp(0.5 * previous.xy / previous.z + 0.5 - uv, vec2(-1.0), vec2(1.0))
                : vec2(-1.0);
            imageStore(velocity, xy, vec4(motion, 0.0, 0.0));
        }
        """;

    private RenderingDevice? _device;
    private Rid _shader, _pipeline, _sampler;
    private RDUniform? _depth, _velocity;
    private Array<RDUniform>? _bindings;
    private Basis? _previous;
    private bool _released;

    public SkyMotion()
    {
        EffectCallbackType = EffectCallbackTypeEnum.PostTransparent;
        AccessResolvedDepth = true;
        NeedsMotionVectors = true;
    }

    private void Initialize()
    {
        _device = RenderingServer.GetRenderingDevice();
        if (_device == null) return;
        using var source = new RDShaderSource { SourceCompute = ComputeShader };
        using var spirv = _device.ShaderCompileSpirVFromSource(source);
        if (spirv == null || !string.IsNullOrEmpty(spirv.CompileErrorCompute))
        {
            GD.PushError($"Sky motion shader failed to compile: {spirv?.CompileErrorCompute}");
            return;
        }
        _shader = _device.ShaderCreateFromSpirV(spirv);
        _pipeline = _device.ComputePipelineCreate(_shader);
        using var state = new RDSamplerState();
        _sampler = _device.SamplerCreate(state);
        _depth = new RDUniform { UniformType = RenderingDevice.UniformType.SamplerWithTexture, Binding = 0 };
        _velocity = new RDUniform { UniformType = RenderingDevice.UniformType.Image, Binding = 1 };
        _bindings = new Array<RDUniform> { _depth, _velocity };
    }

    public override void _RenderCallback(int effectCallbackType, RenderData data)
    {
        if (_released)
            return;

        if (data.GetRenderSceneBuffers() is not RenderSceneBuffersRD buffers
            || !buffers.GetUseTaa() || buffers.GetViewCount() != 1)
        {
            _previous = null;
            return;
        }

        Vector2I size = buffers.GetInternalSize();
        if (size.X <= 0 || size.Y <= 0)
        {
            _previous = null;
            return;
        }

        if (_device == null) Initialize();
        if (_device == null || !_pipeline.IsValid || _depth == null || _velocity == null || _bindings == null) return;

        var scene = data.GetRenderSceneData();
        var p = scene.GetCamProjection();
        if (!float.IsFinite(p.X.X) || !float.IsFinite(p.Y.Y)
            || MathF.Abs(p.X.X) <= 1e-5f || MathF.Abs(p.Y.Y) <= 1e-5f)
        {
            _previous = null;
            return;
        }

        Basis camBasis = scene.GetCamTransform().Basis;
        if (MathF.Abs(camBasis.Determinant()) <= 1e-6f)
        {
            _previous = null;
            return;
        }

        // Godot exposes the jittered projection. Its two diagonal focal
        // scales include the render-target Y sign but no jitter offset.
        var focal = Basis.FromScale(new Vector3(p.X.X, p.Y.Y, -1));
        var current = focal * camBasis.Inverse();
        if (MathF.Abs(current.Determinant()) <= 1e-6f)
        {
            _previous = null;
            return;
        }

        var previous = _previous;
        _previous = current;
        if (!previous.HasValue || previous.Value == current) return;

        Basis map = previous.Value * current.Inverse();
        // std430 mat3 is three columns with 16-byte strides.
        ReadOnlySpan<Vector4> columns = stackalloc Vector4[]
        {
            new(map.X.X, map.X.Y, map.X.Z, 0),
            new(map.Y.X, map.Y.Y, map.Y.Z, 0),
            new(map.Z.X, map.Z.Y, map.Z.Z, 0),
        };
        var constants = MemoryMarshal.AsBytes(columns);

        _depth.ClearIds();
        _depth.AddId(_sampler);
        _depth.AddId(buffers.GetDepthLayer(0));
        _velocity.ClearIds();
        _velocity.AddId(buffers.GetVelocityLayer(0));
        Rid set = UniformSetCacheRD.GetCache(_shader, 0, _bindings);
        long list = _device.ComputeListBegin();
        _device.ComputeListBindComputePipeline(list, _pipeline);
        _device.ComputeListBindUniformSet(list, set, 0);
        _device.ComputeListSetPushConstant(list, constants, (uint)constants.Length);
        _device.ComputeListDispatch(list, (uint)(size.X + 7) / 8, (uint)(size.Y + 7) / 8, 1);
        _device.ComputeListEnd();
    }

    internal void Release()
    {
        RenderingServer.CallOnRenderThread(Callable.From(ReleaseOnRenderThread));
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_released)
            Release();
        base.Dispose(disposing);
    }

    private void ReleaseOnRenderThread()
    {
        if (_released) return;
        _released = true;
        if (_device != null)
        {
            if (_shader.IsValid) _device.FreeRid(_shader); // Also frees its dependent pipeline and uniform sets.
            if (_sampler.IsValid) _device.FreeRid(_sampler);
        }
        _shader = default;
        _pipeline = default;
        _sampler = default;
        if (_bindings != null)
        {
            _bindings.Clear();
            _bindings = null;
        }
        _depth?.Dispose();
        _velocity?.Dispose();
        _depth = null;
        _velocity = null;
        _device = null;
        _previous = null;
    }
}
