using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Silk.NET.Core.Contexts;
using Silk.NET.Shaderc;

namespace MikeSurvival.GpuCompute;

/// <summary>
/// Compiles GLSL compute shaders to SPIR-V via Silk.NET.Shaderc with in-memory and disk caching.
/// </summary>
internal sealed unsafe class SpirvShaderCompiler : IDisposable
{
    private static readonly ConcurrentDictionary<string, byte[]> s_memoryCache = new(StringComparer.Ordinal);
    private static readonly string s_shadercVersion =
        typeof(Shaderc).Assembly.GetName().Version?.ToString() ?? "0";
    private static readonly string s_diskCacheDirectory = GetDiskCacheDirectory();

    private const uint DiskCacheMagic = 0x5650534Du; // "MSPV"
    private const uint DiskCacheVersion = 1u;
    private const uint SpirvHeaderMagic = 0x07230203u;
    private const int DiskHeaderBytes = 12;
    private const int MinSpirvPayloadBytes = 20;
    private const int MaxSpirvPayloadBytes = 16 * 1024 * 1024;

    private Shaderc? _shaderc;

    internal byte[] CompileSingle(string glslSource, string debugName)
    {
        string normalized = NormalizeSource(glslSource);
        string cacheKey = ComputeCacheKey(normalized, debugName);
        if (TryGetCachedSpirv(cacheKey, out byte[]? cached))
            return cached!;

        Shaderc shaderc = EnsureShaderc();
        CreateCompilerAndOptions(shaderc, out Compiler* compiler, out CompileOptions* options);
        try
        {
            byte[] compiled = CompileToSpirv(shaderc, compiler, options, normalized, debugName);
            StoreInCaches(cacheKey, compiled);
            return compiled;
        }
        finally
        {
            ReleaseCompilerAndOptions(shaderc, compiler, options);
        }
    }

    internal byte[][] CompileBatch(ReadOnlySpan<VulkanComputeDevice.ComputeShaderSpec> specs)
    {
        int count = specs.Length;
        var normalized = new string[count];
        var cacheKeys = new string[count];
        var debugNames = new string[count];
        var results = new byte[count][];
        var missIndices = new List<int>();

        for (int i = 0; i < count; i++)
        {
            normalized[i] = NormalizeSource(specs[i].Source);
            debugNames[i] = specs[i].DebugName;
            cacheKeys[i] = ComputeCacheKey(normalized[i], debugNames[i]);
            if (TryGetCachedSpirv(cacheKeys[i], out byte[]? cached))
                results[i] = cached!;
            else
                missIndices.Add(i);
        }

        if (missIndices.Count > 0)
        {
            Shaderc shaderc = EnsureShaderc();
            Parallel.For<(nint Compiler, nint Options)>(
                0,
                missIndices.Count,
                () =>
                {
                    CreateCompilerAndOptions(shaderc, out Compiler* compiler, out CompileOptions* options);
                    return ((nint)compiler, (nint)options);
                },
                (missIndex, _, state) =>
                {
                    int i = missIndices[missIndex];
                    byte[] compiled = CompileToSpirv(
                        shaderc,
                        (Compiler*)state.Compiler,
                        (CompileOptions*)state.Options,
                        normalized[i],
                        debugNames[i]);
                    StoreInCaches(cacheKeys[i], compiled);
                    results[i] = compiled;
                    return state;
                },
                state => ReleaseCompilerAndOptions(shaderc, (Compiler*)state.Compiler, (CompileOptions*)state.Options));
        }

        return results;
    }

    public void Dispose()
    {
        _shaderc?.Dispose();
        _shaderc = null;
    }

    private Shaderc EnsureShaderc() => _shaderc ??= CreateShadercApi();

    private static string NormalizeSource(string glslSource)
    {
        if (string.IsNullOrEmpty(glslSource))
            throw new ArgumentException("GLSL compute shader source cannot be empty.", nameof(glslSource));

        return glslSource[0] == '\uFEFF' ? glslSource[1..] : glslSource;
    }

    private static bool TryGetCachedSpirv(string cacheKey, out byte[]? spirv)
    {
        if (s_memoryCache.TryGetValue(cacheKey, out spirv))
            return true;

        spirv = TryLoadFromDisk(cacheKey);
        if (spirv is not null)
        {
            s_memoryCache.TryAdd(cacheKey, spirv);
            return true;
        }
        return false;
    }

    private static void StoreInCaches(string cacheKey, byte[] spirv)
    {
        TrySaveToDisk(cacheKey, spirv);
        s_memoryCache.TryAdd(cacheKey, spirv);
    }

    private static void CreateCompilerAndOptions(Shaderc shaderc, out Compiler* compiler, out CompileOptions* options)
    {
        compiler = shaderc.CompilerInitialize();
        if (compiler == null)
            throw new InvalidOperationException("Failed to initialize the Shaderc GLSL compiler.");

        options = shaderc.CompileOptionsInitialize();
        if (options == null)
        {
            shaderc.CompilerRelease(compiler);
            compiler = null;
            throw new InvalidOperationException("Failed to initialize Shaderc compile options.");
        }

        shaderc.CompileOptionsSetOptimizationLevel(options, OptimizationLevel.Performance);
        shaderc.CompileOptionsSetTargetEnv(options, TargetEnv.Vulkan, (uint)EnvVersion.Vulkan11);
    }

    private static void ReleaseCompilerAndOptions(Shaderc shaderc, Compiler* compiler, CompileOptions* options)
    {
        if (options != null)
            shaderc.CompileOptionsRelease(options);
        if (compiler != null)
            shaderc.CompilerRelease(compiler);
    }

    private static byte[] CompileToSpirv(
        Shaderc shaderc,
        Compiler* compiler,
        CompileOptions* options,
        string glslSource,
        string debugName)
    {
        CompilationResult* compilationResult = null;
        try
        {
            byte[] sourceBytes = Encoding.UTF8.GetBytes(glslSource);
            byte[] fileNameBytes = Encoding.UTF8.GetBytes(debugName + "\0");
            ReadOnlySpan<byte> entryPointUtf8 = "main\0"u8;

            fixed (byte* pSource = sourceBytes)
            fixed (byte* pFileName = fileNameBytes)
            fixed (byte* pEntryPoint = entryPointUtf8)
            {
                compilationResult = shaderc.CompileIntoSpv(
                    compiler,
                    pSource,
                    (nuint)sourceBytes.Length,
                    ShaderKind.ComputeShader,
                    pFileName,
                    pEntryPoint,
                    options);
            }

            if (compilationResult == null)
                throw new InvalidOperationException($"Shaderc returned no result while compiling compute shader '{debugName}'.");

            CompilationStatus status = shaderc.ResultGetCompilationStatus(compilationResult);
            if (status != CompilationStatus.Success)
            {
                string errorMessage = shaderc.ResultGetErrorMessageS(compilationResult) ?? status.ToString();
                throw new InvalidOperationException($"Compute shader '{debugName}' failed to compile ({status}):\n{errorMessage}");
            }

            nuint lengthBytes = shaderc.ResultGetLength(compilationResult);
            byte* bytesPtr = shaderc.ResultGetBytes(compilationResult);
            if (lengthBytes == 0 || bytesPtr == null)
                throw new InvalidOperationException($"Compute shader '{debugName}' produced empty SPIR-V output.");

            var spirv = new byte[(int)lengthBytes];
            Marshal.Copy((IntPtr)bytesPtr, spirv, 0, (int)lengthBytes);
            return spirv;
        }
        finally
        {
            if (compilationResult != null)
                shaderc.ResultRelease(compilationResult);
        }
    }

    private static string GetDiskCacheDirectory()
    {
        string localAppData = Environment.GetFolderPath(
            Environment.SpecialFolder.LocalApplicationData,
            Environment.SpecialFolderOption.DoNotVerify);
        string baseDir = !string.IsNullOrWhiteSpace(localAppData)
            ? localAppData
            : Path.GetTempPath();
        return Path.Combine(baseDir, "MikeSurvival", "spirv_cache");
    }

    private static string ComputeCacheKey(string normalizedSource, string debugName)
    {
        string payload = string.Concat(
            "MSSPIRV1\0",
            s_shadercVersion,
            "\0Vulkan11\0Perf\0Compute\0main\0",
            debugName,
            "\0",
            normalizedSource);
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(payload));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static byte[]? TryLoadFromDisk(string cacheKey)
    {
        string path = Path.Combine(s_diskCacheDirectory, cacheKey + ".spv");
        try
        {
            if (!File.Exists(path))
                return null;

            using var fs = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read | FileShare.Delete);

            long fileLengthBytes = fs.Length;
            if (fileLengthBytes < DiskHeaderBytes + MinSpirvPayloadBytes ||
                fileLengthBytes > DiskHeaderBytes + MaxSpirvPayloadBytes)
                return null;

            Span<byte> header = stackalloc byte[DiskHeaderBytes];
            fs.ReadExactly(header);

            if (BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(0, 4)) != DiskCacheMagic)
                return null;

            uint version = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(4, 4));
            if (version != DiskCacheVersion)
                return null;

            uint payloadLengthBytes = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(8, 4));
            if (payloadLengthBytes != (ulong)(fileLengthBytes - DiskHeaderBytes) || (payloadLengthBytes & 3u) != 0u)
                return null;

            var spirv = new byte[(int)payloadLengthBytes];
            fs.ReadExactly(spirv);

            uint spirvMagic = BinaryPrimitives.ReadUInt32LittleEndian(spirv.AsSpan(0, 4));
            return spirvMagic == SpirvHeaderMagic ? spirv : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static void TrySaveToDisk(string cacheKey, byte[] spirv)
    {
        if (spirv.Length < MinSpirvPayloadBytes || spirv.Length > MaxSpirvPayloadBytes || (spirv.Length & 3) != 0)
            return;

        string path = Path.Combine(s_diskCacheDirectory, cacheKey + ".spv");
        string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(s_diskCacheDirectory);
            Span<byte> header = stackalloc byte[DiskHeaderBytes];
            BinaryPrimitives.WriteUInt32LittleEndian(header.Slice(0, 4), DiskCacheMagic);
            BinaryPrimitives.WriteUInt32LittleEndian(header.Slice(4, 4), DiskCacheVersion);
            BinaryPrimitives.WriteUInt32LittleEndian(header.Slice(8, 4), (uint)spirv.Length);

            using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                fs.Write(header);
                fs.Write(spirv);
            }

            File.Move(tmp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
        finally
        {
            try
            {
                if (File.Exists(tmp))
                    File.Delete(tmp);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    private static Shaderc CreateShadercApi()
    {
        try
        {
            return Shaderc.GetApi();
        }
        catch (Exception ex) when (ex is FileNotFoundException or DllNotFoundException)
        {
            string rid = OperatingSystem.IsWindows()
                ? (RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "win-arm64" : "win-x64")
                : OperatingSystem.IsLinux()
                    ? (RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "linux-arm64" : "linux-x64")
                    : (RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "osx-arm64" : "osx-x64");
            string libName = OperatingSystem.IsWindows()
                ? "shaderc_shared.dll"
                : OperatingSystem.IsMacOS() ? "libshaderc_shared.dylib" : "libshaderc_shared.so";

            string? asmDir = Path.GetDirectoryName(typeof(SpirvShaderCompiler).Assembly.Location);
            string[] probeDirs = !string.IsNullOrEmpty(asmDir)
                ? [asmDir, AppContext.BaseDirectory]
                : [AppContext.BaseDirectory];

            foreach (string dir in probeDirs)
            {
                string candidate = Path.Combine(dir, "runtimes", rid, "native", libName);
                if (File.Exists(candidate))
                    return new Shaderc(new DefaultNativeContext(candidate));
                string direct = Path.Combine(dir, libName);
                if (File.Exists(direct))
                    return new Shaderc(new DefaultNativeContext(direct));
            }
            throw;
        }
    }
}
