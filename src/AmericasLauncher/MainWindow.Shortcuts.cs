// SPDX-License-Identifier: GPL-2.0-only
using System.IO;
using System.Windows;
using System.Windows.Controls;
using AmericasLauncher.Services;

namespace AmericasLauncher;

public partial class MainWindow
{
    private void UpdateCreateShortcutButtonState()
    {
        if (CreateShortcutButton == null) return;
        CreateShortcutButton.Visibility = _config.EnableCliShortcuts ? Visibility.Visible : Visibility.Collapsed;
        CreateShortcutButton.IsEnabled = _config.EnableCliShortcuts && Selected != null;
    }

    private void CreateRunnerShortcut_Click(object sender, RoutedEventArgs e)
    {
        if (!_config.EnableCliShortcuts || Selected is not { } profile) return;

        var comboStyle = TryFindResource("ModernComboBox") as Style;
        var nameBox = new TextBox
        {
            Text = $"Play GTA VI ({profile.Name})",
            Background = Hex("#131823"), Foreground = Hex("#F8FAFC"), CaretBrush = Hex("#F8FAFC"),
            BorderBrush = Hex("#2E3A52"), Padding = new Thickness(10, 8, 10, 8), FontSize = 13, MaxLength = 80,
            Margin = new Thickness(0, 0, 0, 10)
        };

        var rtBox = new ComboBox { Width = 360, Margin = new Thickness(0, 0, 0, 10) };
        if (comboStyle != null) rtBox.Style = comboStyle;
        rtBox.Items.Add(new ComboBoxItem { Tag = "", Content = Localizer.T("Default (keep profile)") });
        rtBox.Items.Add(new ComboBoxItem { Tag = "off", Content = Localizer.T("Ray Tracing: Off") });
        rtBox.Items.Add(new ComboBoxItem { Tag = "on", Content = Localizer.T("Ray Tracing: On") });
        rtBox.SelectedIndex = 0;

        var consoleBox = new ComboBox { Width = 360, Margin = new Thickness(0, 0, 0, 10) };
        if (comboStyle != null) consoleBox.Style = comboStyle;
        consoleBox.Items.Add(new ComboBoxItem { Tag = "series-x", Content = "Xbox Series X" });
        consoleBox.Items.Add(new ComboBoxItem { Tag = "series-s", Content = "Xbox Series S" });
        consoleBox.Items.Add(new ComboBoxItem { Tag = "off", Content = "Console: OFF" });
        consoleBox.SelectedIndex = SelectedConsoleMode == "s" ? 1 : SelectedConsoleMode == "off" ? 2 : 0;

        var silentCheck = new CheckBox
        {
            Content = Localizer.T("Launch silently (no launcher window)"),
            IsChecked = true,
            Foreground = Hex("#CBD5E1"),
            Margin = new Thickness(0, 2, 0, 0)
        };

        var win = NewDialog($"{profile.Name} — {Localizer.T("Create Desktop Shortcut")}", 460, 380);
        var create = new Button { Content = Localizer.T("Create Shortcut"), Style = (Style)FindResource("PatriotBlueButton"), Padding = new Thickness(18, 8, 18, 8), IsDefault = true, Margin = new Thickness(0, 0, 8, 0) };
        var cancel = new Button { Content = Localizer.T("Cancel"), Style = (Style)FindResource("SecondaryButton"), Padding = new Thickness(18, 8, 18, 8), IsCancel = true };

        create.Click += (_, _) =>
        {
            try
            {
                var rt = NvSelectedTag(rtBox);
                var con = NvSelectedTag(consoleBox);
                var req = new CliLaunchRequest(
                    profile.Id,
                    string.IsNullOrEmpty(rt) ? null : rt,
                    string.IsNullOrEmpty(con) ? null : con,
                    PortWatchBench: false,
                    Silent: silentCheck.IsChecked == true);
                var args = CliLaunchService.BuildArguments(req);
                var exePath = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "AmericasLauncher.exe");
                var lnk = ShortcutService.CreateDesktopShortcut(
                    nameBox.Text,
                    exePath,
                    args,
                    Path.GetDirectoryName(exePath)!,
                    $"Launch {profile.Name} via Americas Launcher",
                    exePath);
                Log($"[ok] Created desktop shortcut: {lnk}");
                win.Close();
            }
            catch (Exception ex)
            {
                LocBox.Show(win, "Could not create shortcut: " + ex.Message, Localizer.T("Create Desktop Shortcut"), MessageBoxButton.OK, MessageBoxImage.Error);
            }
        };
        cancel.Click += (_, _) => win.Close();

        win.Content = DialogLayout(new UIElement[]
        {
            Txt(Localizer.T("Shortcut name:")), nameBox,
            Txt(Localizer.T("Ray Tracing override:")), rtBox,
            Txt(Localizer.T("Console target:")), consoleBox,
            silentCheck
        }, create, cancel);
        win.ShowDialog();
    }
}
