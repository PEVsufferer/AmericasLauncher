// SPDX-License-Identifier: GPL-2.0-only
using System.IO;

namespace AmericasLauncher.Services;

public enum HealthCheckSeverity
{
    Pass,
    Warning,
    Error
}

public sealed record HealthCheckItem(
    string Id,
    string Title,
    HealthCheckSeverity Severity,
    string Detail,
    string? FixAction = null,
    string? FixTarget = null);

public sealed record HealthCheckReport(IReadOnlyList<HealthCheckItem> Items)
{
    public bool HasErrors => Items.Any(i => i.Severity == HealthCheckSeverity.Error);
    public bool HasWarnings => Items.Any(i => i.Severity == HealthCheckSeverity.Warning);
    public bool AllPassed => !HasErrors && !HasWarnings;
}

public sealed record PreLaunchContext(
    string RunnerId,
    string RunnerName,
    string? RunnerExePath,
    string? RunnerDir,
    string? GameFolder,
    string? GameExePath,
    string? CacheDir,
    IReadOnlyList<string>? RequiredGameFiles = null,
    IReadOnlyList<string>? AdvisoryGameFiles = null,
    IReadOnlyList<string>? RequiredRunnerFiles = null,
    bool CheckGameDirTxt = false,
    bool CheckWindows10Agility = false);

/// <summary>
/// Fast pre-launch integrity checks for game files, runner executables, game-dir.txt,
/// cache writability, and Windows 10 D3D12 Agility SDK runtime presence.
/// </summary>
public static class PreLaunchCheckService
{
    public static HealthCheckReport RunChecks(PreLaunchContext ctx)
    {
        var items = new List<HealthCheckItem>();

        var hasGameFolder = !string.IsNullOrWhiteSpace(ctx.GameFolder) && Directory.Exists(ctx.GameFolder);
        items.Add(hasGameFolder
            ? new HealthCheckItem("game-folder", "Game Folder", HealthCheckSeverity.Pass, ctx.GameFolder!)
            : new HealthCheckItem("game-folder", "Game Folder", HealthCheckSeverity.Error,
                "Game Folder is missing or not set in Settings.", "open-settings"));

        var gameExeOk = !string.IsNullOrWhiteSpace(ctx.GameExePath) && File.Exists(ctx.GameExePath);
        if (!gameExeOk && hasGameFolder)
        {
            var scarlett = Path.Combine(ctx.GameFolder!, "game_scarlett_master.exe");
            gameExeOk = File.Exists(scarlett);
        }
        items.Add(gameExeOk
            ? new HealthCheckItem("game-exe", "Game Executable", HealthCheckSeverity.Pass, ctx.GameExePath ?? "game_scarlett_master.exe found.")
            : new HealthCheckItem("game-exe", "Game Executable", HealthCheckSeverity.Error,
                "Game executable (game_scarlett_master.exe) was not found.", "open-game-folder", ctx.GameFolder));

        if (hasGameFolder && ctx.RequiredGameFiles != null)
        {
            foreach (var rel in ctx.RequiredGameFiles)
            {
                if (string.IsNullOrWhiteSpace(rel)) continue;
                var full = Path.Combine(ctx.GameFolder!, rel);
                items.Add(File.Exists(full)
                    ? new HealthCheckItem($"req-game:{rel}", $"Required: {rel}", HealthCheckSeverity.Pass, full)
                    : new HealthCheckItem($"req-game:{rel}", $"Required: {rel}", HealthCheckSeverity.Error,
                        $"Missing required game file '{rel}' in Game Folder.", "open-game-folder", ctx.GameFolder));
            }
        }

        if (hasGameFolder && ctx.AdvisoryGameFiles != null)
        {
            foreach (var rel in ctx.AdvisoryGameFiles)
            {
                if (string.IsNullOrWhiteSpace(rel)) continue;
                var full = Path.Combine(ctx.GameFolder!, rel);
                items.Add(File.Exists(full)
                    ? new HealthCheckItem($"adv-game:{rel}", $"Data File: {rel}", HealthCheckSeverity.Pass, full)
                    : new HealthCheckItem($"adv-game:{rel}", $"Data File: {rel}", HealthCheckSeverity.Warning,
                        $"Advisory game data file '{rel}' was not found at root (some dumps place assets in subfolders).",
                        "open-game-folder", ctx.GameFolder));
            }
        }

        if (!string.IsNullOrWhiteSpace(ctx.RunnerExePath))
        {
            items.Add(File.Exists(ctx.RunnerExePath)
                ? new HealthCheckItem("runner-exe", $"{ctx.RunnerName} Executable", HealthCheckSeverity.Pass, ctx.RunnerExePath)
                : new HealthCheckItem("runner-exe", $"{ctx.RunnerName} Executable", HealthCheckSeverity.Error,
                    $"Runner executable not found: {ctx.RunnerExePath}"));
        }

        if (!string.IsNullOrWhiteSpace(ctx.RunnerDir) && ctx.RequiredRunnerFiles != null)
        {
            foreach (var rel in ctx.RequiredRunnerFiles)
            {
                if (string.IsNullOrWhiteSpace(rel)) continue;
                var full = Path.Combine(ctx.RunnerDir, rel);
                items.Add(File.Exists(full)
                    ? new HealthCheckItem($"req-runner:{rel}", $"Runner File: {rel}", HealthCheckSeverity.Pass, full)
                    : new HealthCheckItem($"req-runner:{rel}", $"Runner File: {rel}", HealthCheckSeverity.Error,
                        $"Missing runner file '{rel}' in {ctx.RunnerDir}."));
            }
        }

        if (ctx.CheckGameDirTxt && !string.IsNullOrWhiteSpace(ctx.RunnerDir))
        {
            var gameDirTxt = Path.Combine(ctx.RunnerDir, "game-dir.txt");
            if (!File.Exists(gameDirTxt))
            {
                items.Add(new HealthCheckItem("game-dir-txt", "CNF game-dir.txt", HealthCheckSeverity.Warning,
                    "game-dir.txt was not found; run Configure if CNF fails to locate your game.", "open-runner-folder", ctx.RunnerDir));
            }
            else
            {
                var target = File.ReadAllText(gameDirTxt).Trim();
                items.Add(Directory.Exists(target)
                    ? new HealthCheckItem("game-dir-txt", "CNF game-dir.txt", HealthCheckSeverity.Pass, target)
                    : new HealthCheckItem("game-dir-txt", "CNF game-dir.txt", HealthCheckSeverity.Warning,
                        $"game-dir.txt points to a missing folder: {target}", "open-runner-folder", ctx.RunnerDir));
            }
        }

        if (!string.IsNullOrWhiteSpace(ctx.CacheDir))
        {
            items.Add(IsDirectoryWritable(ctx.CacheDir)
                ? new HealthCheckItem("cache-writable", "Shader Cache Directory", HealthCheckSeverity.Pass, ctx.CacheDir)
                : new HealthCheckItem("cache-writable", "Shader Cache Directory", HealthCheckSeverity.Warning,
                    $"Cache directory is not writable: {ctx.CacheDir}"));
        }

        if (ctx.CheckWindows10Agility && AgilityService.Needed && !string.IsNullOrWhiteSpace(ctx.RunnerExePath) && File.Exists(ctx.RunnerExePath))
        {
            var d3d12Core = Path.Combine(Path.GetDirectoryName(ctx.RunnerExePath)!, "D3D12", "D3D12Core.dll");
            items.Add(File.Exists(d3d12Core)
                ? new HealthCheckItem("win10-agility", "Windows 10 Agility SDK", HealthCheckSeverity.Pass, d3d12Core)
                : new HealthCheckItem("win10-agility", "Windows 10 Agility SDK", HealthCheckSeverity.Warning,
                    "D3D12\\D3D12Core.dll is not present yet; launcher will attempt to install it at launch."));
        }

        return new HealthCheckReport(items);
    }

    private static bool IsDirectoryWritable(string dir)
    {
        try
        {
            Directory.CreateDirectory(dir);
            var probe = Path.Combine(dir, $".al-write-probe-{Guid.NewGuid():N}");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
