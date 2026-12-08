// SPDX-License-Identifier: GPL-2.0-only
using System.IO;
using System.Text;
using AmericasLauncher.Models;

namespace AmericasLauncher.Services;

public sealed record CliLaunchRequest(
    string RunnerId,
    string? RayTracingMode,
    string? ConsoleMode,
    bool PortWatchBench,
    bool Silent);

/// <summary>
/// Parses headless/shortcut launch flags (--launch &lt;runnerId&gt; --rt off|on --console series-x|series-s --portwatch-bench --silent)
/// and executes the target runner directly without requiring UI navigation.
/// </summary>
public static class CliLaunchService
{
    public static bool TryParse(string[] args, out CliLaunchRequest? request, out string? error)
    {
        request = null;
        error = null;
        if (args == null || args.Length == 0) return false;

        string? runnerId = null;
        string? rt = null;
        string? console = null;
        var bench = false;
        var silent = false;
        var sawLaunchFlag = false;

        for (var i = 0; i < args.Length; i++)
        {
            var token = args[i];
            if (string.IsNullOrWhiteSpace(token)) continue;

            string key;
            string? inlineVal = null;
            var eq = token.IndexOf('=');
            if (eq > 0 && token.StartsWith("--", StringComparison.Ordinal))
            {
                key = token[..eq].ToLowerInvariant();
                inlineVal = token[(eq + 1)..];
            }
            else
            {
                key = token.ToLowerInvariant();
            }

            string? TakeValue()
            {
                if (inlineVal != null) return inlineVal;
                if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
                    return args[++i];
                return null;
            }

            switch (key)
            {
                case "--launch":
                    sawLaunchFlag = true;
                    runnerId = TakeValue();
                    break;
                case "--rt":
                    rt = TakeValue()?.Trim().ToLowerInvariant();
                    break;
                case "--console":
                    console = TakeValue()?.Trim().ToLowerInvariant();
                    break;
                case "--portwatch-bench":
                    bench = true;
                    break;
                case "--silent":
                    silent = true;
                    break;
            }
        }

        if (!sawLaunchFlag) return false;

        if (string.IsNullOrWhiteSpace(runnerId))
        {
            error = "Missing runner id after --launch.";
            return true;
        }

        if (rt != null && rt is not ("off" or "on" or "hardware" or "software"))
        {
            error = $"Invalid --rt value '{rt}'. Expected off, on, hardware, or software.";
            return true;
        }

        if (console != null && console is not ("series-x" or "series-s" or "x" or "s" or "off"))
        {
            error = $"Invalid --console value '{console}'. Expected series-x, series-s, or off.";
            return true;
        }

        var normalizedConsole = console switch
        {
            "series-x" => "x",
            "series-s" => "s",
            _ => console
        };

        request = new CliLaunchRequest(runnerId.Trim(), rt, normalizedConsole, bench, silent);
        return true;
    }

    public static string BuildArguments(CliLaunchRequest req)
    {
        var sb = new StringBuilder();
        sb.Append("--launch ").Append(QuoteIfNeeded(req.RunnerId));
        if (!string.IsNullOrWhiteSpace(req.RayTracingMode))
            sb.Append(" --rt ").Append(req.RayTracingMode.Trim().ToLowerInvariant());
        if (!string.IsNullOrWhiteSpace(req.ConsoleMode))
        {
            var c = req.ConsoleMode.Trim().ToLowerInvariant() switch
            {
                "x" => "series-x",
                "s" => "series-s",
                var other => other
            };
            sb.Append(" --console ").Append(c);
        }
        if (req.PortWatchBench) sb.Append(" --portwatch-bench");
        if (req.Silent) sb.Append(" --silent");
        return sb.ToString();
    }

    public static async Task<int> ExecuteAsync(
        CliLaunchRequest req,
        AppConfig config,
        Action<string> log,
        CancellationToken ct = default)
    {
        RunnerService.CustomRunnersRoot = config.CustomRunnersDir;
        RunnerService.CustomCacheRoot = config.CustomCacheDir;

        var profiles = ConfigService.LoadProfiles(config.EnableUserRunnerRegistry);
        var profile = profiles.FirstOrDefault(p => string.Equals(p.Id, req.RunnerId, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException($"Runner '{req.RunnerId}' was not found.");

        if (string.IsNullOrWhiteSpace(config.GameFolder) || string.IsNullOrWhiteSpace(config.GameExe))
            throw new InvalidOperationException("Game Folder and Game Exe must be configured in Settings first.");

        var store = LaunchOptionsStore.Load();
        var options = store.Get(profile.Id);
        var gpu = config.RunnerGpu.TryGetValue(profile.Id, out var g) ? g : "off";
        var consoleMode = req.ConsoleMode
                          ?? (config.ConsoleMode.TryGetValue(profile.Id, out var m) ? m : "x");

        RunnerLaunchProfile? launchProfile = config.RunnerProfiles.TryGetValue(profile.Id, out var savedProfile)
            ? savedProfile
            : null;

        if (!string.IsNullOrWhiteSpace(req.RayTracingMode))
        {
            launchProfile = new RunnerLaunchProfile
            {
                ConsoleTarget = launchProfile?.ConsoleTarget ?? "default",
                StreamBudgetMb = launchProfile?.StreamBudgetMb,
                WaveLanes = launchProfile?.WaveLanes ?? "",
                RayTracing = req.RayTracingMode == "on" ? "hardware" : req.RayTracingMode,
                SyncIniBeforeLaunch = true
            };
        }

        PortWatchBenchmarkService.PortWatchBenchmarkSession? benchSession = null;
        if (req.PortWatchBench)
        {
            var runnerDir = RunnerService.SourceDir(profile);
            var rt = string.Equals(req.RayTracingMode, "on", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(req.RayTracingMode, "hardware", StringComparison.OrdinalIgnoreCase)
                ? PortWatchRtMode.On
                : PortWatchRtMode.Off;
            benchSession = PortWatchBenchmarkService.BeginSession(runnerDir, null, rt);
        }

        try
        {
            var exited = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            var launcher = new LaunchService();
            using var proc = await launcher.Launch(
                profile,
                config.GameFolder,
                config.GameExe,
                log,
                onExited: null,
                ct: ct,
                options: options,
                consoleMode: consoleMode,
                gpu: gpu,
                useRecommended: config.UseRecommended,
                launchProfile: launchProfile,
                syncProfileIni: config.EnableLaunchProfileSync && !req.PortWatchBench,
                isolateShaderCache: config.IsolateShaderCachePerRunner);

            await proc.WaitForExitAsync(ct);
            return proc.ExitCode;
        }
        finally
        {
            benchSession?.Dispose();
        }
    }

    private static string QuoteIfNeeded(string value) =>
        value.Contains(' ') ? $"\"{value}\"" : value;
}
