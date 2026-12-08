// SPDX-License-Identifier: GPL-2.0-only
using System.Diagnostics;
using System.IO;
using AmericasLauncher.Models;

namespace AmericasLauncher.Services;

public sealed class LaunchService
{
    /// <summary>
    /// Starts the game with the runner's recommended settings for <paramref name="gpu"/> ("amd" or "nvidia"), under the
    /// user's own launch options (which win over the recommended ones).
    /// <paramref name="onExited"/> is called (possibly from a background thread) when the game process exits.
    /// </summary>
    public async Task<Process> Launch(
        RunnerProfile p, string gameFolder, string gameExe, Action<string> log,
        Action? onExited = null, CancellationToken ct = default,
        RunnerLaunchOptions? options = null, string consoleMode = "x", string gpu = "amd", bool useRecommended = true,
        RunnerLaunchProfile? launchProfile = null, bool syncProfileIni = true, bool isolateShaderCache = false)
    {
        var exe = RunnerService.ExePath(p);
        if (!File.Exists(exe)) throw new FileNotFoundException($"{p.Name} is not installed yet.", exe);
        if (!Directory.Exists(gameFolder)) throw new DirectoryNotFoundException("Game folder not found: " + gameFolder);
        if (!File.Exists(gameExe)) throw new FileNotFoundException("Game exe not found.", gameExe);

        var workDir = Path.GetDirectoryName(exe)!;

        if (syncProfileIni && launchProfile != null)
        {
            RunnerProfileSyncService.ApplyBeforeLaunch(p, launchProfile, RunnerService.SourceDir(p), null, log);
        }

        // Windows 10: the runner needs the D3D12 Agility SDK (AgilityService).
        if (AgilityService.Needed)
        {
            if (AgilityService.HasExports(exe))
                await AgilityService.EnsureRuntimeAsync(exe, log, ct);
            else
                log("WARNING: Windows 10 and this runner was built without the D3D12 Agility SDK: it will likely fail " +
                    "with \"the device supports SM 0x65 only\". Press Install / Update (or Build) to build it again.");
        }

        // The runner's recommended settings for the chosen graphics card, with the user's own launch options on top.
        // Disabled when GPU is "off" or for Darner (manages its own settings).
        var applyRecommended = useRecommended && gpu != "off" && !string.Equals(p.Id, "nvidia", StringComparison.OrdinalIgnoreCase);
        var preset = applyRecommended ? p.PresetFor(gpu) : null;
        var userOptions = options;
        var merged = new RunnerLaunchOptions();
        if (preset != null)
        {
            foreach (var e in preset.Env) merged.Env[e.Name] = e.Value;
            merged.ExtraArgs = preset.Args ?? "";
        }
        if (options != null)
        {
            foreach (var (name, value) in options.Env) merged.Env[name] = value;
            if (!string.IsNullOrWhiteSpace(options.ExtraArgs))
                merged.ExtraArgs = (merged.ExtraArgs + " " + options.ExtraArgs).Trim();
        }
        options = merged;

        var env = LaunchOptionsService.ResolveEnv(options, RunnerService.SourceDir(p), gameFolder, gameExe, log);
        if (!env.ContainsKey("VICTORY_NO_WATCHDOG"))
            env["VICTORY_NO_WATCHDOG"] = "1";
        var cacheEnvVar = string.IsNullOrWhiteSpace(p.Isolation?.CacheEnvVar) ? "VICTORY_CACHE_DIR" : p.Isolation!.CacheEnvVar;
        if (isolateShaderCache && !env.ContainsKey(cacheEnvVar))
        {
            var isoCache = IsolationService.GetIsolatedCacheDir(p.Id);
            Directory.CreateDirectory(isoCache);
            env[cacheEnvVar] = isoCache;
            log($"Isolated shader cache: {isoCache}");
        }
        else if (!string.IsNullOrWhiteSpace(RunnerService.CustomCacheRoot) && !env.ContainsKey(cacheEnvVar))
        {
            env[cacheEnvVar] = RunnerService.CustomCacheRoot;
        }
        if (preset != null)
            log($"Recommended settings: {p.Name} / {(gpu == "nvidia" ? "Nvidia" : "AMD")} ({preset.Env.Count} variable(s)" +
                (string.IsNullOrWhiteSpace(preset.Args) ? "" : $", arguments: {preset.Args}") + ")");
        else if (!useRecommended)
            log("Recommended settings are turned off (Settings).");
        if (userOptions is { IsEmpty: false })
            log($"Your launch options for {p.Name}: {userOptions.Env.Count} environment variable(s)" +
                (string.IsNullOrWhiteSpace(userOptions.ExtraArgs) ? "" : $", extra arguments: {userOptions.ExtraArgs.Trim()}"));

        // Start the game directly (no cmd.exe shell wrapper, so '&', '%', parentheses and spaces in paths
        // never trigger cmd metacharacter expansion). Stdout and stderr are drained into an unbounded async channel
        // that writes to GameLogPath and forwards to the UI log, so slow UI rendering never blocks victory.exe.
        ct.ThrowIfCancellationRequested();
        var args = ProcessLaunchHelper.FormatLaunchArguments(p.LaunchArgs, gameFolder, gameExe, options.ExtraArgs);
        var envConsole = (p.UsesConsoleEnv && consoleMode != "off")
            ? (consoleMode == "s" ? "lockhart" : "anaconda")
            : null;
        if (p.SupportsConsole && !p.UsesConsoleEnv && consoleMode != "off")
            args += consoleMode == "s" ? " --console series-s" : " --console series-x";
        if (p.SupportsConsole)
            log($"Console: {(consoleMode == "off" ? "OFF" : consoleMode == "s" ? "Xbox Series S" : "Xbox Series X")}");
        log($"> {args}");

        Directory.CreateDirectory(Path.GetDirectoryName(GameLogPath)!);
        try { File.WriteAllText(GameLogPath, ""); } catch { /* the old log is still locked: append to it */ }

        var psi = new ProcessStartInfo
        {
            FileName = exe,
            Arguments = args,
            WorkingDirectory = workDir,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,   // the Launch log's input box writes to the game
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        LaunchOptionsService.Apply(psi.Environment, env);
        if (envConsole != null) psi.Environment["XCL_DEVICE_TYPE"] = envConsole;

        var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        var channel = System.Threading.Channels.Channel.CreateUnbounded<string>();
        var writerTask = Task.Run(() => DrainLogChannelAsync(channel.Reader, GameLogPath, log));
        process.OutputDataReceived += (_, e) => { if (e.Data != null) channel.Writer.TryWrite(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data != null) channel.Writer.TryWrite(e.Data); };

        process.Exited += (_, _) =>
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    channel.Writer.TryComplete();
                    await Task.WhenAny(writerTask, Task.Delay(2000));
                    log($"Process exited with code {process.ExitCode}.");
                }
                catch { /* ignore if window already closed */ }

                try { onExited?.Invoke(); }
                catch { /* ignore if window already closed */ }
            });
        };

        if (!process.Start())
        {
            channel.Writer.TryComplete();
            process.Dispose();
            throw new InvalidOperationException("Failed to start the process.");
        }

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return process;
    }

    public static string GameLogPath => Path.Combine(Paths.Root, "logs", "game.log");

    private static async Task DrainLogChannelAsync(
        System.Threading.Channels.ChannelReader<string> reader,
        string logPath,
        Action<string> log)
    {
        StreamWriter? writer = null;
        try
        {
            var fs = new FileStream(logPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
            writer = new StreamWriter(fs) { AutoFlush = true };
        }
        catch { /* log file convenience only */ }

        try
        {
            await foreach (var line in reader.ReadAllAsync())
            {
                if (writer != null)
                {
                    try { await writer.WriteLineAsync(line); } catch { /* ignore file write error */ }
                }
                log(line);
            }
        }
        catch { /* never affect the game */ }
        finally
        {
            if (writer != null) await writer.DisposeAsync();
        }
    }
}
