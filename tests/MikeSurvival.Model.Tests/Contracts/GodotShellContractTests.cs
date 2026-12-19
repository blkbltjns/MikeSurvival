using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using MikeSurvival.Godot;

namespace MikeSurvival.Model.Tests;

/// <summary>
/// Headless contract tests for the Godot shell's shader asset graph and
/// pure C# Godot-free helpers (<see cref="GodotMath"/>, <see cref="FarRingSpatialDistribution"/>,
/// and <see cref="LiveDevBridgeSecurity"/>; no GodotSharp runtime needed).
/// </summary>
public sealed class GodotShellContractTests
{
    private static readonly Regex CSharpShaderRefRegex = new(
        @"res://Shaders/([A-Za-z0-9_.-]+\.(?:gdshader|gdshaderinc))",
        RegexOptions.Compiled);

    private static readonly Regex ShaderIncludeRegex = new(
        @"^\s*#include\s+""res://Shaders/([A-Za-z0-9_.-]+\.(?:gdshader|gdshaderinc))""",
        RegexOptions.Compiled | RegexOptions.Multiline);

    private static readonly Regex BridgeCaseRouteRegex = new(
        @"\bcase\s+""(/[a-z0-9_/-]*)""\s*(?::|when\b)",
        RegexOptions.Compiled);

    [Fact]
    public void Shaders_AllCSharpAndIncludeRefsResolve_ZeroCycles_ZeroOrphans()
    {
        string repoRoot = TestRepoPaths.FindRepoRoot();
        string godotDir = Path.Combine(repoRoot, "godot");
        string shadersDir = Path.Combine(godotDir, "Shaders");
        Assert.True(Directory.Exists(shadersDir), $"Expected shader directory at {shadersDir}");

        var diskFiles = Directory.EnumerateFiles(shadersDir, "*", SearchOption.TopDirectoryOnly)
            .Where(p => p.EndsWith(".gdshader", StringComparison.Ordinal)
                     || p.EndsWith(".gdshaderinc", StringComparison.Ordinal))
            .Select(Path.GetFileName)
            .Where(name => name is not null)
            .Select(name => name!)
            .ToHashSet(StringComparer.Ordinal);
        Assert.NotEmpty(diskFiles);

        var csharpRefs = new HashSet<string>(StringComparer.Ordinal);
        var missingFromCSharp = new List<string>();
        foreach (string csPath in Directory.EnumerateFiles(godotDir, "*.cs", SearchOption.AllDirectories))
        {
            string relPath = Path.GetRelativePath(godotDir, csPath).Replace('\\', '/');
            if (relPath.StartsWith("bin/", StringComparison.OrdinalIgnoreCase)
                || relPath.StartsWith("obj/", StringComparison.OrdinalIgnoreCase)
                || relPath.StartsWith(".godot/", StringComparison.OrdinalIgnoreCase))
                continue;

            string text = File.ReadAllText(csPath);
            foreach (Match m in CSharpShaderRefRegex.Matches(text))
            {
                string target = m.Groups[1].Value;
                csharpRefs.Add(target);
                if (!diskFiles.Contains(target))
                    missingFromCSharp.Add($"{relPath} -> res://Shaders/{target}");
            }
        }
        Assert.True(missingFromCSharp.Count == 0,
            "Missing shader files referenced from godot/**/*.cs:\n" + string.Join("\n", missingFromCSharp));
        Assert.NotEmpty(csharpRefs);

        var includeGraph = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var missingIncludes = new List<string>();
        foreach (string fileName in diskFiles)
        {
            string fullPath = Path.Combine(shadersDir, fileName);
            string text = File.ReadAllText(fullPath);
            var includes = new List<string>();
            foreach (Match m in ShaderIncludeRegex.Matches(text))
            {
                string target = m.Groups[1].Value;
                includes.Add(target);
                if (!diskFiles.Contains(target))
                    missingIncludes.Add($"{fileName} -> #include \"res://Shaders/{target}\"");
            }
            includeGraph[fileName] = includes;
        }
        Assert.True(missingIncludes.Count == 0,
            "Missing #include targets in godot/Shaders:\n" + string.Join("\n", missingIncludes));

        // Detect #include cycles across all files in godot/Shaders/
        var state = new Dictionary<string, int>(StringComparer.Ordinal); // 0=unvisited, 1=visiting, 2=done
        var cycles = new List<string>();
        void Visit(string node, Stack<string> path)
        {
            state[node] = 1;
            path.Push(node);
            foreach (string next in includeGraph[node])
            {
                if (!includeGraph.ContainsKey(next))
                    continue;
                state.TryGetValue(next, out int s);
                if (s == 1)
                {
                    cycles.Add($"{string.Join(" -> ", path.Reverse())} -> {next}");
                }
                else if (s == 0)
                {
                    Visit(next, path);
                }
            }
            path.Pop();
            state[node] = 2;
        }

        foreach (string fileName in diskFiles)
        {
            if (!state.ContainsKey(fileName))
                Visit(fileName, new Stack<string>());
        }
        Assert.True(cycles.Count == 0,
            "Detected shader #include cycle(s):\n" + string.Join("\n", cycles));

        // Verify zero orphan files: every file in godot/Shaders/ must be reachable from C# shader refs.
        var reachable = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<string>();
        foreach (string root in csharpRefs)
        {
            if (diskFiles.Contains(root) && reachable.Add(root))
                queue.Enqueue(root);
        }
        while (queue.Count > 0)
        {
            string cur = queue.Dequeue();
            foreach (string inc in includeGraph[cur])
            {
                if (diskFiles.Contains(inc) && reachable.Add(inc))
                    queue.Enqueue(inc);
            }
        }

        var orphans = diskFiles.Where(f => !reachable.Contains(f)).OrderBy(f => f).ToList();
        Assert.True(orphans.Count == 0,
            "Orphan shader files in godot/Shaders/ not referenced from godot/**/*.cs:\n"
            + string.Join("\n", orphans));
    }

    [Fact]
    public void LinkedGodotFreeHelpers_ExecuteHeadlesslyWithinPhysicalBounds()
    {
        Assert.Equal((byte)0, GodotMath.UnitFloatToByte(float.NaN));
        Assert.Equal((byte)0, GodotMath.UnitFloatToByte(-0.25f));
        Assert.Equal((byte)0, GodotMath.UnitFloatToByte(0.0f));
        Assert.Equal((byte)128, GodotMath.UnitFloatToByte(0.5f));
        Assert.Equal((byte)255, GodotMath.UnitFloatToByte(1.0f));
        Assert.Equal((byte)255, GodotMath.UnitFloatToByte(2.5f));

        Assert.Equal(0.0f, FarRingSpatialDistribution.ComputeCellLambda(0.0f));
        Assert.Equal(0.0f, FarRingSpatialDistribution.ComputeCellLambda(-1.0f));
        float sparseLambda = FarRingSpatialDistribution.ComputeCellLambda(1.0f);
        float denseLambda = FarRingSpatialDistribution.ComputeCellLambda(4.0f);
        Assert.InRange(sparseLambda, 0.01f, FarRingSpatialDistribution.MaxCellLambda);
        Assert.InRange(denseLambda, sparseLambda, FarRingSpatialDistribution.MaxCellLambda);
    }

    [Fact]
    public void LiveDevBridgeSecurity_HostOriginAuthQueryAndJsonValidation_EnforcesContracts()
    {
        Assert.True(LiveDevBridgeSecurity.TryValidateLoopbackHost("127.0.0.1:19876"));
        Assert.True(LiveDevBridgeSecurity.TryValidateLoopbackHost("localhost:8080"));
        Assert.True(LiveDevBridgeSecurity.TryValidateLoopbackHost("[::1]:19876"));
        Assert.False(LiveDevBridgeSecurity.TryValidateLoopbackHost("evil.example:19876"));
        Assert.False(LiveDevBridgeSecurity.TryValidateLoopbackHost(""));
        Assert.False(LiveDevBridgeSecurity.TryValidateLoopbackHost("   "));
        Assert.False(LiveDevBridgeSecurity.TryValidateLoopbackHost(null));
        Assert.False(LiveDevBridgeSecurity.TryValidateLoopbackHost("127.0.0.1:abc"));
        Assert.False(LiveDevBridgeSecurity.TryValidateLoopbackHost("[::1"));

        Assert.False(LiveDevBridgeSecurity.TryValidateLoopbackOrigin(null));
        Assert.False(LiveDevBridgeSecurity.TryValidateLoopbackOrigin(""));
        Assert.True(LiveDevBridgeSecurity.TryValidateLoopbackOrigin("http://127.0.0.1:3000"));
        Assert.True(LiveDevBridgeSecurity.TryValidateLoopbackOrigin("http://localhost:5173"));
        Assert.False(LiveDevBridgeSecurity.TryValidateLoopbackOrigin("https://evil.example"));
        Assert.False(LiveDevBridgeSecurity.TryValidateLoopbackOrigin("not-a-uri"));

        // Null/empty expected token allows all requests
        Assert.True(LiveDevBridgeSecurity.TryValidateAuthToken(null, null, null));
        Assert.True(LiveDevBridgeSecurity.TryValidateAuthToken("", "any", "Bearer any"));

        // Non-empty expected token accepts exact X-Live-Bridge-Token or Bearer token and rejects mismatches
        const string expected = "bridge-secret-token";
        Assert.True(LiveDevBridgeSecurity.TryValidateAuthToken(expected, expected, null));
        Assert.True(LiveDevBridgeSecurity.TryValidateAuthToken(expected, null, $"Bearer {expected}"));
        Assert.False(LiveDevBridgeSecurity.TryValidateAuthToken(expected, null, null));
        Assert.False(LiveDevBridgeSecurity.TryValidateAuthToken(expected, "wrong-token", null));
        Assert.False(LiveDevBridgeSecurity.TryValidateAuthToken(expected, null, "Bearer wrong-token"));
        Assert.False(LiveDevBridgeSecurity.TryValidateAuthToken(expected, null, $"Basic {expected}"));

        // Route normalization, query parameter extraction, and finite JSON double reading.
        Assert.Equal("/shader/code", LiveDevBridgeSecurity.NormalizeRoutePath("  /Shader/Code/ "));
        Assert.Equal("/", LiveDevBridgeSecurity.NormalizeRoutePath(""));
        Assert.Equal("rock_seam", LiveDevBridgeSecurity.ReadQueryParam("?target=rock_seam&foo=1", "TARGET"));
        Assert.Equal("", LiveDevBridgeSecurity.ReadQueryParam("?other=1", "target"));

        using var doc = JsonDocument.Parse("""{"val": 12.5, "str": "12.5", "flag": true}""");
        Assert.True(LiveDevBridgeSecurity.TryGetDouble(doc.RootElement, "val", out double parsedVal));
        Assert.Equal(12.5, parsedVal, precision: 9);
        Assert.False(LiveDevBridgeSecurity.TryGetDouble(doc.RootElement, "str", out _));
        Assert.False(LiveDevBridgeSecurity.TryGetDouble(doc.RootElement, "flag", out _));
        Assert.False(LiveDevBridgeSecurity.TryGetDouble(doc.RootElement, "missing", out _));

        // Broad system and user profile directories must be refused as sandbox roots.
        string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(userProfile))
            Assert.True(LiveDevBridgeSecurity.IsBroadSystemOrUserRoot(userProfile));
        Assert.True(LiveDevBridgeSecurity.IsBroadSystemOrUserRoot("/"));
    }

    [Fact]
    public void LiveDevBridgeSecurity_TryValidateSandboxedPath_RejectsEscapesUncSiblingPrefixAndColons()
    {
        string uniqueRoot = "MikeSurvival_" + Guid.NewGuid().ToString("N");
        string baseDir = Path.Combine(Path.GetTempPath(), uniqueRoot);
        string normalizedRoot = LiveDevBridgeSecurity.NormalizeAllowedRoot(baseDir);
        string resRoot = Path.Combine(baseDir, "godot");
        IReadOnlyList<string> allowedRoots = new[] { normalizedRoot };

        string insidePath = Path.Combine(baseDir, "godot", "Shaders", "terrain.gdshader");
        Assert.True(
            LiveDevBridgeSecurity.TryValidateSandboxedPath(insidePath, resRoot, allowedRoots, out string fullInside, out string errInside),
            errInside);
        Assert.Equal(Path.GetFullPath(insidePath), fullInside);

        string escapePath = Path.Combine(baseDir, "..", "outside.txt");
        Assert.False(LiveDevBridgeSecurity.TryValidateSandboxedPath(escapePath, resRoot, allowedRoots, out _, out _));

        Assert.False(LiveDevBridgeSecurity.TryValidateSandboxedPath(@"\\server\share\x", resRoot, allowedRoots, out _, out _));
        Assert.False(LiveDevBridgeSecurity.TryValidateSandboxedPath("//server/share/x", resRoot, allowedRoots, out _, out _));

        string siblingBypassPath = Path.Combine(Path.GetTempPath(), uniqueRoot + "2", "x");
        Assert.False(LiveDevBridgeSecurity.TryValidateSandboxedPath(siblingBypassPath, resRoot, allowedRoots, out _, out _));

        // Reject colons / ADS / drive-relative paths in both res:// and relative forms.
        Assert.False(LiveDevBridgeSecurity.TryValidateSandboxedPath("res://Shaders/terrain.gdshader:stream", resRoot, allowedRoots, out _, out _));
        Assert.False(LiveDevBridgeSecurity.TryValidateSandboxedPath("res://C:/Windows/win.ini", resRoot, allowedRoots, out _, out _));
        Assert.False(LiveDevBridgeSecurity.TryValidateSandboxedPath("C:relative.txt", resRoot, allowedRoots, out _, out _));
        Assert.False(LiveDevBridgeSecurity.TryValidateSandboxedPath("file.txt:hidden", resRoot, allowedRoots, out _, out _));
        Assert.False(LiveDevBridgeSecurity.TryValidateSandboxedPath("file://etc/passwd", resRoot, allowedRoots, out _, out _));
    }

    [Fact]
    public void LiveDevBridgeSecurity_EnforcesReadOnlyRoutesExtensionsDeniedSegmentsAndDriveRoots()
    {
        Assert.False(LiveDevBridgeSecurity.IsReadOnlyRoute("/quit", null));
        Assert.True(LiveDevBridgeSecurity.IsReadOnlyRoute("/status", null));

        string baseDir = Path.Combine(Path.GetTempPath(), "MikeSurvivalBridgeTest_" + Guid.NewGuid().ToString("N"));
        string normalizedRoot = LiveDevBridgeSecurity.NormalizeAllowedRoot(baseDir);
        string resRoot = Path.Combine(baseDir, "godot");
        IReadOnlyList<string> allowedRoots = new[] { normalizedRoot };
        IReadOnlyList<string> shaderExtensions = new[] { ".gdshader", ".gdshaderinc" };

        // Extension allowlist: .gdshader allowed, .env rejected
        string shaderPath = Path.Combine(baseDir, "godot", "Shaders", "terrain.gdshader");
        Assert.True(
            LiveDevBridgeSecurity.TryValidateSandboxedPath(shaderPath, resRoot, allowedRoots, out _, out string errShader, shaderExtensions),
            errShader);
        string envPath = Path.Combine(baseDir, "godot", "api-keys.env");
        Assert.False(LiveDevBridgeSecurity.TryValidateSandboxedPath(envPath, resRoot, allowedRoots, out _, out _, shaderExtensions));

        // Denied secrets and .git path segments (while .gitignore stays allowed)
        Assert.False(LiveDevBridgeSecurity.TryValidateSandboxedPath(
            Path.Combine(baseDir, "secrets", "api-keys.env"), resRoot, allowedRoots, out _, out _));
        Assert.False(LiveDevBridgeSecurity.TryValidateSandboxedPath(
            Path.Combine(baseDir, "secrets", "terrain.gdshader"), resRoot, allowedRoots, out _, out _, shaderExtensions));
        Assert.False(LiveDevBridgeSecurity.TryValidateSandboxedPath(
            Path.Combine(baseDir, ".git", "config"), resRoot, allowedRoots, out _, out _));
        Assert.True(
            LiveDevBridgeSecurity.TryValidateSandboxedPath(
                Path.Combine(baseDir, ".gitignore"), resRoot, allowedRoots, out _, out string errGitignore),
            errGitignore);

        // Drive-root rejection in NormalizeAllowedRoot and TryValidateSandboxedPath
        Assert.Equal("", LiveDevBridgeSecurity.NormalizeAllowedRoot("/"));
        if (OperatingSystem.IsWindows())
        {
            Assert.Equal("", LiveDevBridgeSecurity.NormalizeAllowedRoot(@"C:\"));
            Assert.Equal("", LiveDevBridgeSecurity.NormalizeAllowedRoot(@"E:\"));
        }
        string? driveRoot = Path.GetPathRoot(baseDir);
        Assert.NotNull(driveRoot);
        Assert.False(LiveDevBridgeSecurity.TryValidateSandboxedPath(
            shaderPath, resRoot, new[] { driveRoot! }, out _, out _));
    }

    [Fact]
    public void LiveDevBridgeSecurity_FullRouteTable_HasTwoWayParityWithLiveDevBridgeHandlers()
    {
        // Strictly read-only GET routes
        string[] getOnlyRoutes = { "/", "/status", "/prop/list", "/env/sliders" };
        foreach (string route in getOnlyRoutes)
        {
            Assert.True(LiveDevBridgeSecurity.IsReadOnlyRoute(route, null), $"Expected read-only GET route: {route}");
            Assert.False(LiveDevBridgeSecurity.IsKnownMutatingRoute(route), $"Expected non-mutating route: {route}");
        }

        // Dual GET + POST routes (GET /shader/code, /snow_tracks/tune, /bench/env, /tuning)
        string[] dualGetAndPostRoutes = { "/tuning", "/shader/code", "/snow_tracks/tune", "/bench/env" };
        foreach (string route in dualGetAndPostRoutes)
        {
            Assert.True(LiveDevBridgeSecurity.IsReadOnlyRoute(route, null), $"Expected GET support on dual route: {route}");
            Assert.True(LiveDevBridgeSecurity.IsKnownMutatingRoute(route), $"Expected POST support on dual route: {route}");
        }
        Assert.True(LiveDevBridgeSecurity.IsReadOnlyRoute("/shader/code", "target=terrain"));
        Assert.True(LiveDevBridgeSecurity.IsReadOnlyRoute("/shader/code", "?target=terrain"));

        // Strictly mutating POST routes
        string[] mutatingOnlyRoutes =
        {
            "/visual/state", "/visual/mesh", "/visual/session", "/visual/pose",
            "/quit", "/teleport", "/screenshot", "/shader/set",
            "/prop/spawn", "/prop/move", "/prop/clear", "/rebuild_cells",
            "/lightning", "/input/mouse_drag", "/input/mouse_lock",
            "/asset/swap", "/asset/material", "/terrain/texture",
            "/tuning/set",
            "/bench/routing-gap", "/bench/render", "/bench/mesh-lod", "/bench/restamp",
        };
        foreach (string route in mutatingOnlyRoutes)
        {
            Assert.True(LiveDevBridgeSecurity.IsKnownMutatingRoute(route), $"Expected mutating route: {route}");
            Assert.False(LiveDevBridgeSecurity.IsReadOnlyRoute(route, null), $"Expected non-read-only route: {route}");
        }

        Assert.False(LiveDevBridgeSecurity.IsReadOnlyRoute("/unknown/route", null));
        Assert.False(LiveDevBridgeSecurity.IsKnownMutatingRoute("/unknown/route"));

        // Two-way parity against every route dispatched in godot/DevAndReplay/LiveDevBridge*.cs.
        string repoRoot = TestRepoPaths.FindRepoRoot();
        string bridgeDir = Path.Combine(repoRoot, "godot", "DevAndReplay");
        string[] bridgeFiles = Directory.EnumerateFiles(bridgeDir, "LiveDevBridge*.cs", SearchOption.TopDirectoryOnly)
            .Where(p => !Path.GetFileName(p).Equals("LiveDevBridgeSecurity.cs", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        Assert.NotEmpty(bridgeFiles);

        var dispatchedRoutes = new HashSet<string>(StringComparer.Ordinal);
        foreach (string file in bridgeFiles)
        {
            string source = File.ReadAllText(file);
            foreach (Match match in BridgeCaseRouteRegex.Matches(source))
                dispatchedRoutes.Add(LiveDevBridgeSecurity.NormalizeRoutePath(match.Groups[1].Value));
        }
        Assert.NotEmpty(dispatchedRoutes);

        var expectedAllRoutes = getOnlyRoutes
            .Concat(dualGetAndPostRoutes)
            .Concat(mutatingOnlyRoutes)
            .ToHashSet(StringComparer.Ordinal);

        var missingFromSecurity = dispatchedRoutes
            .Where(route => !LiveDevBridgeSecurity.IsReadOnlyRoute(route, null)
                         && !LiveDevBridgeSecurity.IsKnownMutatingRoute(route))
            .OrderBy(r => r)
            .ToList();
        Assert.True(missingFromSecurity.Count == 0,
            "Routes dispatched in LiveDevBridge*.cs without a LiveDevBridgeSecurity rule: "
            + string.Join(", ", missingFromSecurity));

        var unlistedDispatched = dispatchedRoutes.Except(expectedAllRoutes).OrderBy(r => r).ToList();
        Assert.True(unlistedDispatched.Count == 0,
            "Routes dispatched in LiveDevBridge*.cs not covered by contract table: "
            + string.Join(", ", unlistedDispatched));

        var staleExpected = expectedAllRoutes.Except(dispatchedRoutes).OrderBy(r => r).ToList();
        Assert.True(staleExpected.Count == 0,
            "Routes declared in LiveDevBridgeSecurity contract table not dispatched in LiveDevBridge*.cs: "
            + string.Join(", ", staleExpected));
    }

    [Fact]
    public void LiveDevBridgeSecurity_TryValidateSandboxedPath_AllowsNonExistentOutputFileAndRejectsJunctionAndAncestorLinkEscapes()
    {
        string tempBase = Path.Combine(Path.GetTempPath(), "MikeSurvival_BridgeSec_" + Guid.NewGuid().ToString("N"));
        string allowedDir = Path.Combine(tempBase, "allowed");
        string outsideDir = Path.Combine(tempBase, "outside");
        string outerLinkDir = Path.Combine(tempBase, "outer_link");
        string junctionPath = Path.Combine(allowedDir, "junc_escape");
        string chainedJunctionPath = Path.Combine(allowedDir, "chained_junc");
        string symlinkPath = Path.Combine(allowedDir, "sym_escape");

        Directory.CreateDirectory(allowedDir);
        Directory.CreateDirectory(outsideDir);
        try
        {
            string normalizedRoot = LiveDevBridgeSecurity.NormalizeAllowedRoot(allowedDir);
            IReadOnlyList<string> allowedRoots = new[] { normalizedRoot };
            IReadOnlyList<string> pngExt = new[] { ".png" };

            // Non-existent output filename directly in an allowed temp subdir must succeed.
            string directOut = Path.Combine(allowedDir, "capture.png");
            Assert.True(
                LiveDevBridgeSecurity.TryValidateSandboxedPath(directOut, allowedDir, allowedRoots, out string fullDirect, out string errDirect, pngExt),
                errDirect);
            Assert.Equal(Path.GetFullPath(directOut), fullDirect);

            // Non-existent output filename inside a non-existent nested subdir of allowedDir must succeed.
            string nestedOut = Path.Combine(allowedDir, "sub", "nested", "capture.png");
            Assert.True(
                LiveDevBridgeSecurity.TryValidateSandboxedPath(nestedOut, allowedDir, allowedRoots, out string fullNested, out string errNested, pngExt),
                errNested);
            Assert.Equal(Path.GetFullPath(nestedOut), fullNested);

            // Windows NTFS Alternate Data Stream (ADS) paths must be rejected even when .png is allowed.
            Assert.False(LiveDevBridgeSecurity.TryValidateSandboxedPath(
                "res://Main.cs:stream.png", allowedDir, allowedRoots, out _, out _, pngExt));
            Assert.False(LiveDevBridgeSecurity.TryValidateSandboxedPath(
                Path.Combine(allowedDir, "file.txt:hidden.png"), allowedDir, allowedRoots, out _, out _, pngExt));

            // Directory junction and chained ancestor junction pointing outside allowedDir must be rejected.
            if (OperatingSystem.IsWindows())
            {
                static void CreateJunction(string linkPath, string targetPath)
                {
                    using var proc = Process.Start(new ProcessStartInfo
                    {
                        FileName = "cmd.exe",
                        Arguments = $"/c mklink /J \"{linkPath}\" \"{targetPath}\"",
                        CreateNoWindow = true,
                        UseShellExecute = false,
                    });
                    Assert.NotNull(proc);
                    if (!proc!.WaitForExit(5000))
                    {
                        proc.Kill(entireProcessTree: true);
                        Assert.Fail("mklink timed out.");
                    }
                    Assert.Equal(0, proc.ExitCode);
                    Assert.True(Directory.Exists(linkPath), $"Expected directory junction at '{linkPath}' to exist.");
                }

                CreateJunction(junctionPath, outsideDir);
                Assert.False(LiveDevBridgeSecurity.TryValidateSandboxedPath(
                    Path.Combine(junctionPath, "escape.png"), allowedDir, allowedRoots, out _, out _, pngExt));
                Assert.False(LiveDevBridgeSecurity.TryValidateSandboxedPath(
                    Path.Combine(junctionPath, "nested", "escape.png"), allowedDir, allowedRoots, out _, out _, pngExt));

                // Ancestor junction inside resolved link target: chained_junc -> outer_link/sub where outer_link -> outside.
                CreateJunction(outerLinkDir, outsideDir);
                string targetViaAncestorLink = Path.Combine(outerLinkDir, "sub");
                Directory.CreateDirectory(targetViaAncestorLink);
                CreateJunction(chainedJunctionPath, targetViaAncestorLink);
                Assert.False(LiveDevBridgeSecurity.TryValidateSandboxedPath(
                    Path.Combine(chainedJunctionPath, "escape.png"), allowedDir, allowedRoots, out _, out _, pngExt));
            }

            // Directory symlink pointing outside allowedDir must also be rejected when symlink creation is permitted.
            try
            {
                Directory.CreateSymbolicLink(symlinkPath, outsideDir);
                Assert.False(LiveDevBridgeSecurity.TryValidateSandboxedPath(
                    Path.Combine(symlinkPath, "escape.png"), allowedDir, allowedRoots, out _, out _, pngExt));
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                // Unprivileged Windows accounts without Developer Mode cannot create symlinks; junction checks above cover reparse escapes.
            }
        }
        finally
        {
            static void TryDeleteDir(string path, bool recursive)
            {
                try
                {
                    if (Directory.Exists(path))
                        Directory.Delete(path, recursive: recursive);
                }
                catch { /* Best-effort cleanup of individual link/temp directories. */ }
            }

            TryDeleteDir(chainedJunctionPath, recursive: false);
            TryDeleteDir(junctionPath, recursive: false);
            TryDeleteDir(outerLinkDir, recursive: false);
            TryDeleteDir(symlinkPath, recursive: false);
            TryDeleteDir(tempBase, recursive: true);
        }
    }
}
