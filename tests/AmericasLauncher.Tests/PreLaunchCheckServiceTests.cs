// SPDX-License-Identifier: GPL-2.0-only
using System.IO;
using AmericasLauncher.Services;
using Xunit;

namespace AmericasLauncher.Tests;

public sealed class PreLaunchCheckServiceTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "al-hc-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    [Fact]
    public void RunChecks_Passes_When_All_Required_And_Advisory_Files_Exist()
    {
        var gameDir = Path.Combine(_tempDir, "game");
        var runnerDir = Path.Combine(_tempDir, "runner");
        var cacheDir = Path.Combine(_tempDir, "cache");
        Directory.CreateDirectory(gameDir);
        Directory.CreateDirectory(Path.Combine(runnerDir, "bin"));
        var gameExe = Path.Combine(gameDir, "game_scarlett_master.exe");
        var ttdb = Path.Combine(gameDir, "ttdb_graphics.ttpf");
        var runnerExe = Path.Combine(runnerDir, "bin", "larp.exe");
        File.WriteAllText(gameExe, "exe");
        File.WriteAllText(ttdb, "ttpf");
        File.WriteAllText(runnerExe, "larp");
        File.WriteAllText(Path.Combine(runnerDir, "game-dir.txt"), gameDir);

        var report = PreLaunchCheckService.RunChecks(new PreLaunchContext(
            "cnf-community", "Larpcity", runnerExe, runnerDir, gameDir, gameExe, cacheDir,
            RequiredGameFiles: ["game_scarlett_master.exe"],
            AdvisoryGameFiles: ["ttdb_graphics.ttpf"],
            RequiredRunnerFiles: [@"bin\larp.exe"],
            CheckGameDirTxt: true));

        Assert.True(report.AllPassed);
        Assert.False(report.HasErrors);
        Assert.False(report.HasWarnings);
    }

    [Fact]
    public void RunChecks_Flags_Missing_Required_Exe_As_Error_And_Missing_Ttpf_As_Warning()
    {
        var gameDir = Path.Combine(_tempDir, "game2");
        var runnerDir = Path.Combine(_tempDir, "runner2");
        Directory.CreateDirectory(gameDir);
        Directory.CreateDirectory(runnerDir);
        File.WriteAllText(Path.Combine(runnerDir, "game-dir.txt"), Path.Combine(_tempDir, "nonexistent"));

        var report = PreLaunchCheckService.RunChecks(new PreLaunchContext(
            "sandbar", "SandBar", Path.Combine(runnerDir, "victory.exe"), runnerDir, gameDir,
            Path.Combine(gameDir, "game_scarlett_master.exe"), Path.Combine(_tempDir, "cache"),
            RequiredGameFiles: ["game_scarlett_master.exe"],
            AdvisoryGameFiles: ["ttdb_graphics.ttpf"],
            CheckGameDirTxt: true));

        Assert.True(report.HasErrors);
        Assert.True(report.HasWarnings);
        Assert.Contains(report.Items, i => i.Id == "game-exe" && i.Severity == HealthCheckSeverity.Error);
        Assert.Contains(report.Items, i => i.Id == "adv-game:ttdb_graphics.ttpf" && i.Severity == HealthCheckSeverity.Warning);
        Assert.Contains(report.Items, i => i.Id == "game-dir-txt" && i.Severity == HealthCheckSeverity.Warning);
    }
}
