// SPDX-License-Identifier: GPL-2.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using AmericasLauncher.Models;
using AmericasLauncher.Services;

namespace AmericasLauncher;

// Yellow "update available" dots: next to the Launch and CNF pages in the sidebar, and next to each CNF runner card.
public partial class MainWindow
{
    private readonly Dictionary<CnfRunner, string?> _cnfLatestByRunner = new();

    private static string CnfFolderFor(CnfRunner runner) => runner switch
    {
        CnfRunner.Community => CnfCommunityFolder,
        CnfRunner.Amd => CnfAmdFolder,
        _ => string.IsNullOrWhiteSpace(CnfFolderOverride) ? CnfDefaultFolder : CnfFolderOverride,
    };

    private string CnfTagFor(CnfRunner runner) => runner switch
    {
        CnfRunner.Community => _config.CnfCommunityTag,
        CnfRunner.Amd => _config.CnfAmdTag,
        _ => _config.CnfTag,
    };

    private static bool CnfFilesPresentIn(string folder) => Directory.Exists(folder)
        && File.Exists(Path.Combine(folder, "bin", "larp.exe"))
        && (File.Exists(Path.Combine(folder, "series-s.cmd")) || File.Exists(Path.Combine(folder, "series-x.cmd")));

    private bool CnfHasUpdate(CnfRunner runner)
    {
        var latest = _cnfLatestByRunner.GetValueOrDefault(runner);
        var installed = CnfTagFor(runner);
        return latest != null && !string.IsNullOrEmpty(installed)
            && !string.Equals(installed, latest, StringComparison.OrdinalIgnoreCase)
            && CnfFilesPresentIn(CnfFolderFor(runner));
    }

    /// <summary>
    /// Queries the newest release tag of each installed CNF runner (Original, Larpcity, Larp-AMD)
    /// via <see cref="ReleaseApiService"/> without mutating <see cref="CnfActive"/> or locking UI controls.
    /// </summary>
    private async Task CheckCnfUpdatesAsync()
    {
        foreach (var runner in new[] { CnfRunner.Original, CnfRunner.Community, CnfRunner.Amd })
        {
            if (!CnfFilesPresentIn(CnfFolderFor(runner)))
            {
                _cnfLatestByRunner[runner] = null;
                continue;
            }

            try
            {
                _cnfLatestByRunner[runner] = await FetchLatestTagForCnfRunnerAsync(runner);
            }
            catch
            {
                _cnfLatestByRunner[runner] = null;
            }
        }

        RefreshUpdateDots();
    }

    private static async Task<string?> FetchLatestTagForCnfRunnerAsync(CnfRunner runner)
    {
        if (runner == CnfRunner.Original)
        {
            var rel = await ReleaseApiService.Shared.GetLatestReleaseAsync(ReleaseProvider.Gitea, CnfSite, CnfRepo);
            return rel != null && CnfAssetUrlFromRelease(rel).Length > 0 ? rel.TagName : null;
        }

        var repo = runner == CnfRunner.Amd ? "iceboerg00/larp-amd" : "gamingwithhomie/larp";
        var releases = await ReleaseApiService.Shared.GetReleasesAsync(ReleaseProvider.GitHub, "https://api.github.com", repo, limit: 30);
        foreach (var rel in releases)
        {
            var hasAsset = runner == CnfRunner.Amd
                ? ReleaseApiService.MatchAsset(rel, ["*.zip"], ["*update*"]) != null
                : ReleaseApiService.MatchAsset(rel, ["*-windows-nvidia-FULL.zip", "*-windows-FULL.zip"]) != null;
            if (hasAsset && !string.IsNullOrWhiteSpace(rel.TagName))
                return rel.TagName;
        }
        return null;
    }

    private static string CnfAssetUrlFromRelease(ReleaseInfo rel)
    {
        var exact = ReleaseApiService.MatchAsset(rel, [CnfZipName]);
        if (exact != null) return exact.DownloadUrl;
        return ReleaseApiService.MatchAsset(rel, ["*.zip"])?.DownloadUrl ?? "";
    }

    /// <summary>Shows or hides the yellow dots from the current update state.</summary>
    private void RefreshUpdateDots()
    {
        if (CnfCardOriginalDot == null || LaunchNavDot == null || CnfNavDot == null) return;
        static Visibility Show(bool on) => on ? Visibility.Visible : Visibility.Collapsed;

        var original = CnfHasUpdate(CnfRunner.Original);
        var community = CnfHasUpdate(CnfRunner.Community);
        var amd = CnfHasUpdate(CnfRunner.Amd);
        CnfCardOriginalDot.Visibility = Show(original);
        CnfCardCommunityDot.Visibility = Show(community);
        CnfCardAmdDot.Visibility = Show(amd);
        CnfNavDot.Visibility = Show(original || community || amd);
        LaunchNavDot.Visibility = Show(_launchProfiles.Any(p => p.HealthState == RunnerHealthState.UpdateAvailable));
    }
}
