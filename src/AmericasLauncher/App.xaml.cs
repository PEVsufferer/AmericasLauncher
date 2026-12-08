// SPDX-License-Identifier: GPL-2.0-only
using System.IO;
using System.Windows;

namespace AmericasLauncher;

public partial class App : Application
{
    public App()
    {
        DispatcherUnhandledException += (_, e) =>
        {
            ReportCrash(e.Exception);
            e.Handled = true;
            Shutdown(1);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) => ReportCrash(e.ExceptionObject as Exception);
    }

    protected override async void OnStartup(StartupEventArgs e)
    {
        // Started by the self-updater: wait for the old version to exit, then delete the files it left behind.
        Services.LauncherUpdateService.FinishUpdate(e.Args);

        if (Services.CliLaunchService.TryParse(e.Args, out var cliReq, out var cliErr))
        {
            var config = new Services.ConfigService().Load();
            if (config.EnableCliShortcuts)
            {
                StartupUri = null;
                ShutdownMode = ShutdownMode.OnExplicitShutdown;

                if (cliErr != null || cliReq == null)
                {
                    if (cliErr != null)
                        Services.LocBox.Show(cliErr, "Americas Launcher CLI", MessageBoxButton.OK, MessageBoxImage.Error);
                    Shutdown(2);
                    return;
                }

                try
                {
                    var code = await Services.CliLaunchService.ExecuteAsync(cliReq, config, _ => { });
                    Shutdown(code);
                }
                catch (Exception ex)
                {
                    if (!cliReq.Silent)
                        Services.LocBox.Show(ex.Message, "Americas Launcher CLI", MessageBoxButton.OK, MessageBoxImage.Error);
                    Shutdown(1);
                }
                return;
            }
        }

        base.OnStartup(e);
    }

    private static void ReportCrash(Exception? ex)
    {
        var text = ex?.ToString() ?? "Unknown error";
        try
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AmericasLauncher");
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "crash.log"), DateTime.Now + Environment.NewLine + text);
        }
        catch { /* logging must never crash the app */ }

        Services.LocBox.Show(text, "Americas Launcher crashed", MessageBoxButton.OK, MessageBoxImage.Error);
    }
}
