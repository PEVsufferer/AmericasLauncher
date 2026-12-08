// SPDX-License-Identifier: GPL-2.0-only
using System.IO;
using System.IO.Compression;
using AmericasLauncher.Services;
using Xunit;

namespace AmericasLauncher.Tests;

public sealed class ProcessLaunchHelperTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "al-proc-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    [Fact]
    public void FormatLaunchArguments_Preserves_Special_Chars_And_Paths()
    {
        var folder = @"D:\Games & Tests\GTA6 (100%)\Build\";
        var exe = @"D:\Games & Tests\GTA6 (100%)\Build\game_scarlett_master.exe";
        var formatted = ProcessLaunchHelper.FormatLaunchArguments("run \"{gameExe}\" --execute", folder, exe, "--rt");

        Assert.Equal("run \"D:\\Games & Tests\\GTA6 (100%)\\Build\\game_scarlett_master.exe\" --execute --rt", formatted);
    }

    [Fact]
    public void IsCnfScriptPauseLine_Ignores_Game_Prompts_And_Matches_Pause_Or_Exit()
    {
        Assert.True(ProcessLaunchHelper.IsCnfScriptPauseLine("exit 0"));
        Assert.True(ProcessLaunchHelper.IsCnfScriptPauseLine("EXIT -1"));
        Assert.True(ProcessLaunchHelper.IsCnfScriptPauseLine("Press any key to continue . . ."));
        Assert.False(ProcessLaunchHelper.IsCnfScriptPauseLine("[INFO] UI: Press any key to start game"));
    }

    [Fact]
    public void BuildSafeCmdInvocation_Uses_AutoRun_Guard_And_Double_Quotes()
    {
        var cmd = ProcessLaunchHelper.BuildSafeCmdInvocation(@"C:\Games & More\series-x.cmd");
        Assert.StartsWith("/d /c \"\"", cmd);
        Assert.Contains("series-x.cmd", cmd);
    }

    [Fact]
    public void CreateTempFilePath_Generates_Unique_Paths()
    {
        var a = ProcessLaunchHelper.CreateTempFilePath("al-test", ".cmd");
        var b = ProcessLaunchHelper.CreateTempFilePath("al-test", ".cmd");
        Assert.NotEqual(a, b);
        Assert.EndsWith(".cmd", a);
    }

    [Fact]
    public async Task ExtractZipSafeAsync_Respects_KeepFilter_And_Blocks_ZipSlip()
    {
        Directory.CreateDirectory(_tempDir);
        var okZip = Path.Combine(_tempDir, "ok.zip");
        using (var arc = ZipFile.Open(okZip, ZipArchiveMode.Create))
        {
            var e1 = arc.CreateEntry("bin/larp.exe");
            using (var w = new StreamWriter(e1.Open())) w.Write("new-exe");
            var e2 = arc.CreateEntry("data/save.dat");
            using (var w = new StreamWriter(e2.Open())) w.Write("new-save");
        }

        var dest = Path.Combine(_tempDir, "out");
        Directory.CreateDirectory(Path.Combine(dest, "data"));
        File.WriteAllText(Path.Combine(dest, "data", "save.dat"), "existing-save");

        var extracted = await ProcessLaunchHelper.ExtractZipSafeAsync(
            okZip, dest, skipIfExists: rel => rel.StartsWith("data/", StringComparison.OrdinalIgnoreCase));

        Assert.Equal(1, extracted);
        Assert.Equal("new-exe", File.ReadAllText(Path.Combine(dest, "bin", "larp.exe")));
        Assert.Equal("existing-save", File.ReadAllText(Path.Combine(dest, "data", "save.dat")));

        var evilZip = Path.Combine(_tempDir, "evil.zip");
        using (var arc = ZipFile.Open(evilZip, ZipArchiveMode.Create))
        {
            var evil = arc.CreateEntry("../../escape.txt");
            using var w = new StreamWriter(evil.Open());
            w.Write("pwn");
        }

        await Assert.ThrowsAsync<InvalidDataException>(
            () => ProcessLaunchHelper.ExtractZipSafeAsync(evilZip, Path.Combine(_tempDir, "dest2")));
    }
}
