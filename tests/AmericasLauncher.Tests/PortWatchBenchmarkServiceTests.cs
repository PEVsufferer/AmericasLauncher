// SPDX-License-Identifier: GPL-2.0-only
using System.IO;
using AmericasLauncher.Services;
using Xunit;

namespace AmericasLauncher.Tests;

public sealed class PortWatchBenchmarkServiceTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "al-pw-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    [Fact]
    public void BeginSession_Applies_Rt_Preset_And_Dispose_Restores_Original_Ini_Files()
    {
        var runnerDir = Path.Combine(_tempDir, "runner");
        var titleDir = Path.Combine(runnerDir, "data", "TITLE1");
        Directory.CreateDirectory(titleDir);
        var optionsPath = Path.Combine(runnerDir, "options.ini");
        File.WriteAllText(optionsPath, "[graphics]\nray_tracing = software\n[custom]\nkeep = 42\n");
        var settingsPath = Path.Combine(titleDir, "settings.ini");

        using (var session = PortWatchBenchmarkService.BeginSession(runnerDir, titleDir, PortWatchRtMode.Off, _tempDir))
        {
            var opt = IniDocument.Load(optionsPath);
            Assert.Equal("off", opt.Get("graphics", "ray_tracing"));
            Assert.Equal("series-x", opt.Get("console", "target"));

            var set = IniDocument.Load(settingsPath);
            Assert.Equal("off", set.Get("untested", "rt_dynamic_shadows"));
        }

        // options.ini restored verbatim; settings.ini (didn't exist before) removed.
        var restored = IniDocument.Load(optionsPath);
        Assert.Equal("software", restored.Get("graphics", "ray_tracing"));
        Assert.Equal("42", restored.Get("custom", "keep"));
        Assert.False(File.Exists(settingsPath));
    }

    [Fact]
    public void ParseFrameViewCsv_And_PackageSubmission_Computes_Metrics_And_Writes_Folder()
    {
        var fvDir = Path.Combine(_tempDir, "frameview");
        Directory.CreateDirectory(fvDir);
        var oldCsv = Path.Combine(fvDir, "old.csv");
        File.WriteAllText(oldCsv, "MsBetweenPresents\n16.666\n");
        File.SetLastWriteTimeUtc(oldCsv, DateTime.UtcNow.AddHours(-2));

        var since = DateTimeOffset.UtcNow;
        var newCsv = Path.Combine(fvDir, "FrameView_GTA6.csv");
        var rows = new List<string> { "Application,MsBetweenPresents" };
        for (var i = 0; i < 100; i++)
            rows.Add($"game.exe,{(i == 99 ? "25.0" : "10.0")}");
        File.WriteAllLines(newCsv, rows);

        var found = PortWatchBenchmarkService.FindNewFrameViewCsv(fvDir, since);
        Assert.Equal(newCsv, found);

        var metrics = PortWatchBenchmarkService.ParseFrameViewCsv(found!);
        Assert.Equal(100, metrics.SampleRows);
        Assert.InRange(metrics.AvgFps!.Value, 95, 102);
        Assert.Equal(40.0, metrics.OnePercentLowFps);

        var optPath = Path.Combine(_tempDir, "options.ini");
        File.WriteAllText(optPath, "[graphics]\nray_tracing = hardware\n");

        var outRoot = Path.Combine(_tempDir, "out");
        var pkg = PortWatchBenchmarkService.PackageSubmission(
            outRoot, "sandbar", "SandBar", "abc1234", PortWatchRtMode.On, optPath, null, metrics);

        Assert.True(Directory.Exists(pkg.OutputFolder));
        Assert.True(File.Exists(pkg.SummaryPath));
        Assert.True(File.Exists(Path.Combine(pkg.OutputFolder, "applied-options.ini")));
        Assert.True(File.Exists(Path.Combine(pkg.OutputFolder, "FrameView_GTA6.csv")));
        Assert.Contains("RT-On", File.ReadAllText(pkg.SummaryPath));
        Assert.Contains("1% Low FPS", File.ReadAllText(pkg.SummaryPath));
    }
}
