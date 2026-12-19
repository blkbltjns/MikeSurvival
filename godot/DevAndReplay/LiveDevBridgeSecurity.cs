#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MikeSurvival.Godot;

/// <summary>Pure HTTP header, auth-token, and sandboxed filesystem path validation helpers for LiveDevBridge.</summary>
public static class LiveDevBridgeSecurity
{
    private const int MaxLinkResolutionHops = 16;

    public static bool TryValidateLoopbackHost(string? hostHeader)
    {
        if (string.IsNullOrWhiteSpace(hostHeader))
            return false;
        string h = hostHeader.Trim();
        if (h.StartsWith('['))
        {
            int close = h.IndexOf(']');
            if (close <= 1)
                return false;
            string bracketHost = h[..(close + 1)];
            if (close + 1 < h.Length)
            {
                string rest = h[(close + 1)..];
                if (!rest.StartsWith(':') || rest.Length == 1 || !ushort.TryParse(rest[1..], out _))
                    return false;
            }
            return bracketHost.Equals("[::1]", StringComparison.OrdinalIgnoreCase);
        }

        int colon = h.IndexOf(':');
        if (colon >= 0)
        {
            if (h.IndexOf(':', colon + 1) >= 0)
                return false;
            string portPart = h[(colon + 1)..];
            if (portPart.Length == 0 || !ushort.TryParse(portPart, out _))
                return false;
            h = h[..colon];
        }

        return h.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase)
            || h.Equals("localhost", StringComparison.OrdinalIgnoreCase);
    }

    public static bool TryValidateLoopbackOrigin(string? originHeader)
    {
        if (string.IsNullOrWhiteSpace(originHeader))
            return false;
        if (!Uri.TryCreate(originHeader.Trim(), UriKind.Absolute, out Uri? originUri))
            return false;
        string originHost = originUri.DnsSafeHost;
        if (originHost.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase)
            || originHost.Equals("localhost", StringComparison.OrdinalIgnoreCase))
            return true;
        return IPAddress.TryParse(originHost, out IPAddress? ip) && ip.Equals(IPAddress.IPv6Loopback);
    }

    public static bool TryValidateAuthToken(
        string? expectedToken,
        string? xTokenHeader,
        string? authorizationHeader)
    {
        if (string.IsNullOrEmpty(expectedToken))
            return true;

        string? candidate = null;
        if (!string.IsNullOrEmpty(xTokenHeader))
        {
            candidate = xTokenHeader;
        }
        else if (!string.IsNullOrEmpty(authorizationHeader)
            && authorizationHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            candidate = authorizationHeader[7..].Trim();
        }

        if (string.IsNullOrEmpty(candidate))
            return false;

        byte[] expectedBytes = Encoding.UTF8.GetBytes(expectedToken);
        byte[] candidateBytes = Encoding.UTF8.GetBytes(candidate);
        return CryptographicOperations.FixedTimeEquals(candidateBytes, expectedBytes);
    }

    public static string ResolveRealPathWithLinks(string fullPath)
        => ResolveRealPathWithLinksCore(fullPath, MaxLinkResolutionHops);

    private static string ResolveRealPathWithLinksCore(string fullPath, int remainingHops)
    {
        if (string.IsNullOrWhiteSpace(fullPath))
            return "";
        string normalized = Path.GetFullPath(fullPath);
        if (normalized.StartsWith(@"\\", StringComparison.Ordinal) || normalized.StartsWith("//", StringComparison.Ordinal))
            return normalized;

        string? root = Path.GetPathRoot(normalized);
        if (string.IsNullOrEmpty(root))
            return normalized;

        string remainder = normalized[root.Length..];
        string[] parts = remainder.Split(
            new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar },
            StringSplitOptions.RemoveEmptyEntries);

        string current = root;
        for (int i = 0; i < parts.Length; i++)
        {
            current = Path.Combine(current, parts[i]);
            FileSystemInfo? target = TryResolveSingleLinkTarget(current, out bool existsOrIsLink);
            if (target != null)
            {
                if (remainingHops <= 0)
                    throw new IOException($"Symbolic link resolution exceeded {MaxLinkResolutionHops} hops.");

                string resolvedTarget = Path.GetFullPath(target.FullName);
                for (int j = i + 1; j < parts.Length; j++)
                    resolvedTarget = Path.Combine(resolvedTarget, parts[j]);

                // Recursively resolve ancestor symlinks/junctions inside the resolved link target.
                return ResolveRealPathWithLinksCore(resolvedTarget, remainingHops - 1);
            }

            if (!existsOrIsLink)
            {
                for (int j = i + 1; j < parts.Length; j++)
                    current = Path.Combine(current, parts[j]);
                break;
            }
        }

        return current;
    }

    private static FileSystemInfo? TryResolveSingleLinkTarget(string path, out bool existsOrIsLink)
    {
        if (Directory.Exists(path))
        {
            existsOrIsLink = true;
            return Directory.ResolveLinkTarget(path, returnFinalTarget: false);
        }
        if (File.Exists(path))
        {
            existsOrIsLink = true;
            return File.ResolveLinkTarget(path, returnFinalTarget: false);
        }

        var dirInfo = new DirectoryInfo(path);
        if (dirInfo.LinkTarget != null)
        {
            existsOrIsLink = true;
            return Directory.ResolveLinkTarget(path, returnFinalTarget: false)
                ?? ResolveManualLinkTarget(path, dirInfo.LinkTarget, isDirectory: true);
        }

        var fileInfo = new FileInfo(path);
        if (fileInfo.LinkTarget != null)
        {
            existsOrIsLink = true;
            return File.ResolveLinkTarget(path, returnFinalTarget: false)
                ?? ResolveManualLinkTarget(path, fileInfo.LinkTarget, isDirectory: false);
        }

        existsOrIsLink = false;
        return null;
    }

    private static FileSystemInfo ResolveManualLinkTarget(string linkPath, string linkTarget, bool isDirectory)
    {
        string targetPath = Path.IsPathFullyQualified(linkTarget)
            ? linkTarget
            : Path.GetFullPath(Path.Combine(Path.GetDirectoryName(linkPath) ?? "", linkTarget));
        return isDirectory ? new DirectoryInfo(targetPath) : new FileInfo(targetPath);
    }

    public static bool IsBroadSystemOrUserRoot(string? dirPath)
    {
        if (string.IsNullOrWhiteSpace(dirPath))
            return true;

        try
        {
            string rawTrim = dirPath.Trim();
            if (rawTrim.StartsWith('/') && !rawTrim.StartsWith("//", StringComparison.Ordinal))
            {
                string unixNorm = rawTrim.TrimEnd('/');
                if (unixNorm.Length == 0
                    || unixNorm.Equals("/home", StringComparison.OrdinalIgnoreCase)
                    || unixNorm.Equals("/Users", StringComparison.OrdinalIgnoreCase)
                    || unixNorm.Equals("/tmp", StringComparison.OrdinalIgnoreCase)
                    || unixNorm.Equals("/var", StringComparison.OrdinalIgnoreCase)
                    || unixNorm.Equals("/etc", StringComparison.OrdinalIgnoreCase)
                    || unixNorm.Equals("/usr", StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            StringComparison cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            string full = Path.GetFullPath(rawTrim).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string resolved = ResolveRealPathWithLinks(full)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string? pathRoot = Path.GetPathRoot(resolved)?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (!string.IsNullOrEmpty(pathRoot) && (string.Equals(full, pathRoot, cmp) || string.Equals(resolved, pathRoot, cmp)))
                return true;

            static bool MatchesCandidate(string a, string b, string? candidate, StringComparison comparison)
            {
                if (string.IsNullOrWhiteSpace(candidate))
                    return false;
                try
                {
                    string cFull = Path.GetFullPath(candidate).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                    string cRes = ResolveRealPathWithLinks(cFull)
                        .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                    return string.Equals(a, cFull, comparison)
                        || string.Equals(b, cFull, comparison)
                        || string.Equals(a, cRes, comparison)
                        || string.Equals(b, cRes, comparison);
                }
                catch
                {
                    return false;
                }
            }

            string? userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string? userProfileParent = !string.IsNullOrWhiteSpace(userProfile) ? Path.GetDirectoryName(userProfile) : null;
            string? systemDrive = Environment.GetEnvironmentVariable("SystemDrive");
            string? systemDriveRoot = !string.IsNullOrWhiteSpace(systemDrive) ? systemDrive.TrimEnd('\\', '/') + @"\" : null;

            string?[] broadDirs =
            {
                userProfile,
                userProfileParent,
                Environment.GetEnvironmentVariable("USERPROFILE"),
                Environment.GetEnvironmentVariable("HOME"),
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                Environment.GetEnvironmentVariable("LOCALAPPDATA"),
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                Environment.GetEnvironmentVariable("APPDATA"),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                Environment.GetEnvironmentVariable("ProgramData"),
                Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                Environment.GetEnvironmentVariable("SystemRoot"),
                Environment.GetEnvironmentVariable("WINDIR"),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                Environment.GetEnvironmentVariable("ProgramFiles"),
                Environment.GetEnvironmentVariable("ProgramFiles(x86)"),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFilesX86),
                systemDriveRoot != null ? Path.Combine(systemDriveRoot, "Users") : null,
                systemDriveRoot != null ? Path.Combine(systemDriveRoot, "ProgramData") : null,
                systemDriveRoot != null ? Path.Combine(systemDriveRoot, "Windows") : null,
                OperatingSystem.IsWindows() ? null : "/home",
                OperatingSystem.IsWindows() ? null : "/Users",
                OperatingSystem.IsWindows() ? null : "/tmp",
                OperatingSystem.IsWindows() ? null : "/var",
                OperatingSystem.IsWindows() ? null : "/etc",
                OperatingSystem.IsWindows() ? null : "/usr",
            };

            for (int i = 0; i < broadDirs.Length; i++)
            {
                if (MatchesCandidate(full, resolved, broadDirs[i], cmp))
                    return true;
            }
            return false;
        }
        catch
        {
            return true;
        }
    }

    public static string NormalizeAllowedRoot(string dirPath)
    {
        if (string.IsNullOrWhiteSpace(dirPath))
            return "";
        string trimmed = dirPath.Trim();
        if (trimmed.StartsWith(@"\\", StringComparison.Ordinal) || trimmed.StartsWith("//", StringComparison.Ordinal))
            return "";
        try
        {
            string resolved = ResolveRealPathWithLinks(Path.GetFullPath(trimmed));
            if (resolved.Length == 0 || resolved.StartsWith(@"\\", StringComparison.Ordinal) || resolved.StartsWith("//", StringComparison.Ordinal))
                return "";
            string? root = Path.GetPathRoot(resolved);
            StringComparison cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            string resolvedTrim = resolved.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string rootTrim = string.IsNullOrEmpty(root)
                ? ""
                : root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (!string.IsNullOrEmpty(root) && string.Equals(resolvedTrim, rootTrim, cmp))
                return "";
            return resolvedTrim + Path.DirectorySeparatorChar;
        }
        catch
        {
            return "";
        }
    }

    public static bool TryValidateSandboxedPath(
        string? rawPath,
        string projectRootDir,
        IReadOnlyList<string> allowedRoots,
        out string fullPath,
        out string error,
        IReadOnlyList<string>? allowedExtensions = null)
    {
        fullPath = "";
        error = "";
        if (string.IsNullOrWhiteSpace(rawPath) || rawPath.IndexOf('\0') >= 0)
        {
            error = "Path is empty or contains invalid characters.";
            return false;
        }

        string p = rawPath.Trim();
        if (p.StartsWith(@"\\", StringComparison.Ordinal) || p.StartsWith("//", StringComparison.Ordinal))
        {
            error = "UNC paths are not allowed.";
            return false;
        }

        if (p.StartsWith("res://", StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(projectRootDir)
                || projectRootDir.TrimStart().StartsWith("res://", StringComparison.OrdinalIgnoreCase))
            {
                error = "Could not resolve res:// path.";
                return false;
            }
            string rel = p["res://".Length..].TrimStart('/', '\\');
            if (rel.IndexOf(':') >= 0)
            {
                error = $"Path '{rawPath}' contains an invalid colon or alternate data stream specifier.";
                return false;
            }
            p = rel.Length == 0 ? projectRootDir : Path.Combine(projectRootDir, rel);
        }
        else if (p.Contains("://", StringComparison.Ordinal))
        {
            error = "Unsupported URI scheme in path.";
            return false;
        }
        else if (Path.IsPathFullyQualified(p))
        {
            if (p.IndexOf(':') == 0 || p.LastIndexOf(':') >= 2)
            {
                error = $"Path '{rawPath}' contains an invalid alternate data stream specifier.";
                return false;
            }
        }
        else
        {
            if (p.IndexOf(':') >= 0)
            {
                error = $"Path '{rawPath}' contains an invalid drive-relative or alternate data stream specifier.";
                return false;
            }
            if (Path.IsPathRooted(p))
            {
                error = $"Path '{rawPath}' must be fully qualified or relative to the project root.";
                return false;
            }
            if (string.IsNullOrWhiteSpace(projectRootDir))
            {
                error = "Relative path requires a project root directory.";
                return false;
            }
            p = Path.Combine(projectRootDir, p);
        }

        string resolved;
        try
        {
            resolved = ResolveRealPathWithLinks(Path.GetFullPath(p));
        }
        catch (Exception ex)
        {
            error = $"Invalid path: {ex.Message}";
            return false;
        }

        if (resolved.StartsWith(@"\\", StringComparison.Ordinal) || resolved.StartsWith("//", StringComparison.Ordinal))
        {
            error = "UNC paths are not allowed.";
            return false;
        }

        if (resolved.IndexOf(':') == 0 || resolved.LastIndexOf(':') >= 2)
        {
            error = $"Path '{rawPath}' contains an invalid alternate data stream specifier.";
            return false;
        }

        string[] segments = resolved.Split(
            new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar },
            StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < segments.Length; i++)
        {
            if (segments[i].Equals("secrets", StringComparison.OrdinalIgnoreCase)
                || segments[i].Equals(".git", StringComparison.OrdinalIgnoreCase))
            {
                error = $"Path '{rawPath}' accesses a restricted directory.";
                return false;
            }
        }

        bool inAllowedRoot = false;
        if (allowedRoots != null)
        {
            StringComparison cmp = OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal;
            for (int i = 0; i < allowedRoots.Count; i++)
            {
                string root = NormalizeAllowedRoot(allowedRoots[i]);
                if (root.Length > 0 && resolved.StartsWith(root, cmp))
                {
                    inAllowedRoot = true;
                    break;
                }
            }
        }

        if (!inAllowedRoot)
        {
            error = $"Path '{rawPath}' is outside allowed directories.";
            return false;
        }

        if (allowedExtensions != null)
        {
            string ext = Path.GetExtension(resolved);
            bool extOk = false;
            for (int i = 0; i < allowedExtensions.Count; i++)
            {
                if (ext.Equals(allowedExtensions[i], StringComparison.OrdinalIgnoreCase))
                {
                    extOk = true;
                    break;
                }
            }
            if (!extOk)
            {
                error = $"File extension '{ext}' is not allowed for this endpoint.";
                return false;
            }
        }

        fullPath = resolved;
        return true;
    }

    public static string NormalizeRoutePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return "/";
        string trimmed = path.Trim().TrimEnd('/');
        if (trimmed.Length == 0)
            return "/";
        string lower = trimmed.ToLowerInvariant();
        return lower.StartsWith('/') ? lower : "/" + lower;
    }

    public static string ReadQueryParam(string? query, string key)
    {
        if (string.IsNullOrEmpty(query) || string.IsNullOrEmpty(key))
            return "";
        string trimmed = query.TrimStart('?');
        foreach (string part in trimmed.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = part.IndexOf('=');
            if (eq <= 0) continue;
            string k = Uri.UnescapeDataString(part[..eq]);
            if (k.Equals(key, StringComparison.OrdinalIgnoreCase))
                return Uri.UnescapeDataString(part[(eq + 1)..]);
        }
        return "";
    }

    public static bool IsReadOnlyRoute(string path, string? query)
    {
        string p = NormalizeRoutePath(path);
        return p is "/" or "/status" or "/prop/list" or "/tuning" or "/env/sliders"
            or "/shader/code" or "/snow_tracks/tune" or "/bench/env";
    }

    public static bool IsKnownMutatingRoute(string path)
    {
        string p = NormalizeRoutePath(path);
        return p is "/quit" or "/teleport" or "/prop/spawn" or "/prop/move" or "/prop/clear"
            or "/rebuild_cells" or "/lightning" or "/input/mouse_drag" or "/input/mouse_lock"
            or "/shader/set" or "/shader/code" or "/screenshot" or "/asset/swap"
            or "/asset/material" or "/terrain/texture" or "/tuning" or "/tuning/set"
            or "/snow_tracks/tune" or "/bench/env" or "/bench/routing-gap"
            or "/bench/render" or "/bench/mesh-lod" or "/bench/restamp"
            or "/visual/session" or "/visual/pose" or "/visual/state" or "/visual/mesh";
    }

    public static bool TryGetDouble(JsonElement el, string name, out double value)
    {
        value = 0.0;
        if (el.ValueKind == JsonValueKind.Object
            && el.TryGetProperty(name, out JsonElement prop)
            && prop.ValueKind == JsonValueKind.Number
            && prop.TryGetDouble(out double parsed)
            && double.IsFinite(parsed))
        {
            value = parsed;
            return true;
        }
        return false;
    }
}
