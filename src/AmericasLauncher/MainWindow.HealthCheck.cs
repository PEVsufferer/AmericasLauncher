// SPDX-License-Identifier: GPL-2.0-only
using AmericasLauncher.Services;
using AmericasLauncher.Views;

namespace AmericasLauncher;

public partial class MainWindow
{
    private bool RunPreLaunchHealthCheck(PreLaunchContext ctx)
    {
        if (!_config.EnablePreLaunchHealthCheck) return true;
        var report = PreLaunchCheckService.RunChecks(ctx);
        if (report.AllPassed) return true;

        var dlg = new PreLaunchDialog(ctx.RunnerName, report, ctx.GameFolder) { Owner = this };
        dlg.ShowDialog();
        return dlg.ShouldLaunch;
    }
}
