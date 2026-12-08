// SPDX-License-Identifier: GPL-2.0-only
using System.IO;
using System.IO.Compression;
using AmericasLauncher.Services;
using Xunit;

namespace AmericasLauncher.Tests;

public sealed class DiagnosticsBundleServiceTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "al-diag-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    [Fact]
    public void BuildMarkdownSummary_Reads_Locked_Logs_And_Redacts_Paths_And_Tokens()
    {
        var runnerDir = Path.Combine(_tempDir, "runner");
        var titleDir = Path.Combine(runnerDir, "data", "TITLE1");
        Directory.CreateDirectory(titleDir);
        File.WriteAllText(Path.Combine(runnerDir, "options.ini"), "[memory]\nstream_budget = 4096\n");

        var playLog = Path.Combine(runnerDir, "play.log");
        File.WriteAllText(playLog, "Loaded from C:\\Users\\alice\\Games\\GTA6\ntoken=ghp_1234567890abcdef\nframe=1\n");

        // Keep play.log open with FileShare.ReadWrite while reading summary.
        using var lockStream = new FileStream(playLog, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);

        var req = new DiagnosticsRequest(
            RunnerId: "sandbar",
            RunnerName: "SandBar",
            RunnerRepoUrl: "https://github.com/SandBar-developer/VIctory-SandBar",
            RunnerVersion: "abc1234",
            ConsoleTarget: "x",
            RunnerDir: runnerDir,
            GameFolder: @"C:\Users\alice\Games\GTA6",
            TitleDataDir: titleDir,
            LaunchOptionsPath: null,
            GameLogPath: null,
            CrashLogPath: null,
            UpdateLogPath: null,
            DarnerSettingsPath: null,
            CustomUserProfilePath: @"C:\Users\alice");

        var md = DiagnosticsBundleService.BuildMarkdownSummary(req);

        Assert.Contains("SandBar", md);
        Assert.Contains("abc1234", md);
        Assert.Contains("stream_budget = 4096", md);
        Assert.DoesNotContain(@"C:\Users\alice", md);
        Assert.DoesNotContain("ghp_1234567890abcdef", md);
        Assert.Contains("<redacted-github-token>", md);
    }

    [Fact]
    public async Task ExportBundleZipAsync_Packages_Summary_And_Redacted_Configs()
    {
        var runnerDir = Path.Combine(_tempDir, "runner2");
        Directory.CreateDirectory(runnerDir);
        File.WriteAllText(Path.Combine(runnerDir, "options.ini"), "[gpu]\nwave_lanes = 64\n");
        File.WriteAllText(Path.Combine(runnerDir, "play.log"), "Authorization: Bearer github_pat_secret999\n");

        var req = new DiagnosticsRequest(
            RunnerId: "sandbar",
            RunnerName: "SandBar",
            RunnerRepoUrl: "https://github.com/SandBar-developer/VIctory-SandBar",
            RunnerVersion: "abc1234",
            ConsoleTarget: "x",
            RunnerDir: runnerDir,
            GameFolder: null,
            TitleDataDir: null,
            LaunchOptionsPath: null,
            GameLogPath: null,
            CrashLogPath: null,
            UpdateLogPath: null,
            DarnerSettingsPath: null);

        var zipPath = Path.Combine(_tempDir, "out", "diag.zip");
        await DiagnosticsBundleService.ExportBundleZipAsync(req, zipPath);

        Assert.True(File.Exists(zipPath));
        using var arc = ZipFile.OpenRead(zipPath);
        Assert.NotNull(arc.GetEntry("summary.md"));
        Assert.NotNull(arc.GetEntry("configs/options.ini"));
        var logEntry = arc.GetEntry("logs/play.log");
        Assert.NotNull(logEntry);
        using var r = new StreamReader(logEntry!.Open());
        var text = await r.ReadToEndAsync();
        Assert.DoesNotContain("github_pat_secret999", text);
    }
}
