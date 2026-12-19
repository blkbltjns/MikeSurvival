#nullable enable
using System;
using System.Globalization;
using Godot;

namespace MikeSurvival.Godot;

public partial class Main
{
    private void ParseArgs()
    {
        _args.Clear();
        _liveBridgeToken = null;
        _liveBridgeAllowDirs.Clear();
        string[] raw = OS.GetCmdlineUserArgs();
        for (int i = 0; i < raw.Length; i++)
        {
            string arg = raw[i];
            if (!arg.StartsWith("--", StringComparison.Ordinal))
                continue;

            string key;
            string? value = null;
            int eq = arg.IndexOf('=');
            if (eq > 0)
            {
                key = arg[..eq];
                value = arg[(eq + 1)..];
            }
            else if (i + 1 < raw.Length && !raw[i + 1].StartsWith("--", StringComparison.Ordinal))
            {
                key = arg;
                value = raw[++i];
            }
            else
            {
                key = arg;
            }

            if (key.Equals("--live-bridge-allow-dir", StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(value))
                _liveBridgeAllowDirs.Add(value);
            else if (key.Equals("--live-bridge-token", StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(value))
                _liveBridgeToken = value;

            // Store null for valueless flags so downstream callers never confuse a flag with a real path/value.
            _args[key] = value;
        }
    }

    internal bool TryGetArgValue(string key, out string value)
    {
        if (_args.TryGetValue(key, out string? raw) && !string.IsNullOrWhiteSpace(raw))
        {
            value = raw;
            return true;
        }
        value = "";
        return false;
    }

    private bool TryGetArgDouble(string key, out double value)
    {
        value = 0.0;
        if (!_args.TryGetValue(key, out string? raw) || raw == null)
            return false;
        if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed) || !double.IsFinite(parsed))
            throw new ArgumentException($"{key} requires a finite number, got '{raw}'.");
        value = parsed;
        return true;
    }

    private bool TryGetArgFloat(string key, out float value)
    {
        if (TryGetArgDouble(key, out double parsed))
        {
            float f = (float)parsed;
            if (!float.IsFinite(f))
                throw new ArgumentException($"{key} value '{parsed}' overflows single-precision range.");
            value = f;
            return true;
        }
        value = 0.0f;
        return false;
    }

    private bool TryGetArgInt(string key, out int value)
    {
        value = 0;
        if (!_args.TryGetValue(key, out string? raw) || raw == null)
            return false;
        if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
            throw new ArgumentException($"{key} requires an integer, got '{raw}'.");
        value = parsed;
        return true;
    }

    private void ParseShotArgs()
    {
        if (TryGetArgValue("--shot", out string shotPath))
        {
            _shotPath = shotPath;
            if (TryGetArgInt("--shot-frames", out int frames))
                _shotFrames = Math.Max(1, frames);
        }
    }

    private bool TryHandleCliOrBenchMode()
    {
        if (_args.TryGetValue("--bake-play-assets", out string? bakeOutDirArg))
        {
            string outDir = string.IsNullOrWhiteSpace(bakeOutDirArg)
                ? WildernessAssets.DefaultPlayAssetsDir
                : bakeOutDirArg;
            int exitCode = WildernessAssets.BakePlayAssets(outDir);
            QuitAfterCliExit(exitCode);
            return true;
        }
        if (_args.ContainsKey("--verify-gpu-watershed"))
        {
            QuitAfterCliExit(GpuCliVerifier.RunVerifyGpuWatershed());
            return true;
        }
        if (_args.ContainsKey("--verify-gpu-stageb"))
        {
            QuitAfterCliExit(GpuCliVerifier.RunVerifyGpuStageB());
            return true;
        }
        if (_args.ContainsKey("--snow-bench"))
        {
            _isSnowBench = true;
            _snowBench = new SnowBenchMode();
            _snowBench.Initialize(this, _args);
            ParseShotArgs();
            TryStartLiveBridge();
            _perfTracker.MarkProcessEnd();
            return true;
        }
        return false;
    }

    private void QuitAfterCliExit(int exitCode)
    {
        _quitting = true;
        SetProcess(false);
        SetPhysicsProcess(false);
        SetProcessInput(false);
        SetProcessUnhandledInput(false);
        GetTree().Quit(exitCode);
    }
}
