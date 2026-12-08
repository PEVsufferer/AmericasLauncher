// SPDX-License-Identifier: GPL-2.0-only
using System.IO;
using AmericasLauncher.Services;
using Xunit;

namespace AmericasLauncher.Tests;

public sealed class CliLaunchServiceTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "al-cli-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    [Fact]
    public void TryParse_Handles_Valid_Flags_And_RoundTrips_With_BuildArguments()
    {
        var ok = CliLaunchService.TryParse(
            ["--launch", "sandbar", "--rt", "off", "--console=series-x", "--portwatch-bench", "--silent"],
            out var req,
            out var err);

        Assert.True(ok);
        Assert.Null(err);
        Assert.NotNull(req);
        Assert.Equal("sandbar", req!.RunnerId);
        Assert.Equal("off", req.RayTracingMode);
        Assert.Equal("x", req.ConsoleMode);
        Assert.True(req.PortWatchBench);
        Assert.True(req.Silent);

        var built = CliLaunchService.BuildArguments(req);
        var reparsedOk = CliLaunchService.TryParse(built.Split(' '), out var reparsed, out var err2);
        Assert.True(reparsedOk);
        Assert.Null(err2);
        Assert.Equal(req, reparsed);
    }

    [Fact]
    public void TryParse_Ignores_Normal_Startup_Args_And_Rejects_Invalid_Flags()
    {
        Assert.False(CliLaunchService.TryParse(["--wait-pid", "1234"], out _, out _));

        Assert.True(CliLaunchService.TryParse(["--launch"], out _, out var missingIdErr));
        Assert.NotNull(missingIdErr);

        Assert.True(CliLaunchService.TryParse(["--launch", "sandbar", "--rt", "ultra"], out _, out var badRtErr));
        Assert.NotNull(badRtErr);
    }

    [Fact]
    public void ShortcutService_Creates_Lnk_File_And_Sanitizes_Name()
    {
        Assert.Equal("Play GTA VI", ShortcutService.SanitizeShortcutFileName("Play: GTA/VI?"));

        Directory.CreateDirectory(_tempDir);
        var lnkPath = ShortcutService.CreateDesktopShortcut(
            "Test: SandBar*",
            @"C:\Windows\System32\notepad.exe",
            "--launch sandbar --rt off --silent",
            @"C:\Windows\System32",
            "Test shortcut",
            destinationFolder: _tempDir);

        Assert.True(File.Exists(lnkPath));
        Assert.True(new FileInfo(lnkPath).Length > 0);
        Assert.EndsWith(".lnk", lnkPath, StringComparison.OrdinalIgnoreCase);
    }
}
