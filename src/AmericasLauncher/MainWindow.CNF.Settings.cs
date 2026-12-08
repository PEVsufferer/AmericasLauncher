// SPDX-License-Identifier: GPL-2.0-only
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AmericasLauncher.Models;
using AmericasLauncher.Services;

namespace AmericasLauncher;

/// <summary>
/// CNF's "3. Game settings": the options of the game's F10 menu. Picture is shown directly, Untested under Other settings.
/// Each change is written into the game's settings.ini (data\TITLE_ID\settings.ini) at once, like the game's own menu does.
/// </summary>
public partial class MainWindow
{
    private const string CnfPictureSection = "picture";
    private const string CnfUntestedSection = "untested";

    private readonly Dictionary<string, (ComboBox Box, string Section)> _cnfCombos = new();
    private bool _cnfLoading;

    /// <summary>The title's data folder (data\TITLE_ID), where settings.ini, options.ini and saves are. Null until the game has made it.</summary>
    private string? CnfTitleFolder()
    {
        var dataDir = Path.Combine(CnfFolderPath, "data");
        try
        {
            if (Directory.Exists(dataDir))
            {
                var found = Directory.EnumerateDirectories(dataDir)
                    .Select(d => new
                    {
                        Dir = d,
                        HasIni = File.Exists(Path.Combine(d, "settings.ini")) || File.Exists(Path.Combine(d, "options.ini")),
                        HasSaves = Directory.Exists(Path.Combine(d, "saves")) && HasFiles(Path.Combine(d, "saves")),
                        LastWrite = Directory.GetLastWriteTimeUtc(d)
                    })
                    .Where(x => x.HasIni || x.HasSaves || Directory.Exists(Path.Combine(x.Dir, "saves")))
                    .OrderByDescending(x => x.HasIni)
                    .ThenByDescending(x => x.HasSaves)
                    .ThenByDescending(x => x.LastWrite)
                    .FirstOrDefault();
                if (found != null) return found.Dir;
            }
        }
        catch { /* fall back to saves lookup */ }

        var saves = FindSavesFolderIn(dataDir);
        return saves == null ? null : Path.GetDirectoryName(saves);
    }

    private void BuildCnfSettings()
    {
        foreach (var s in CnfSettings.Picture) CnfPicturePanel.Children.Add(BuildCnfRow(s, CnfPictureSection));
        foreach (var s in CnfSettings.Untested) CnfOtherPanel.Children.Add(BuildCnfRow(s, CnfUntestedSection));
    }

    private FrameworkElement BuildCnfRow(CnfSetting s, string section)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 0, 24, 12), Width = 270 };
        panel.Children.Add(new TextBlock
        {
            Text = s.Label.ToUpperInvariant(),
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Color.FromRgb(0x94, 0xA3, 0xB8)),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 4),
            ToolTip = s.Hint
        });
        var combo = new ComboBox { Width = 260, HorizontalAlignment = HorizontalAlignment.Left, ToolTip = s.Hint };
        if (TryFindResource("ModernComboBox") is Style style) combo.Style = style;
        foreach (var (value, text) in s.Values)
            combo.Items.Add(new ComboBoxItem { Tag = value, Content = text });
        combo.SelectedIndex = 0;
        combo.SelectionChanged += (_, _) =>
        {
            if (!_cnfLoading && IsLoaded && combo.SelectedItem is ComboBoxItem { Tag: string value })
                CnfWriteSetting(s.Key, section, value);
        };
        _cnfCombos[s.Key] = (combo, section);
        panel.Children.Add(combo);
        return panel;
    }

    /// <summary>Shows what settings.ini holds (the game's default for what it does not hold). Disabled until the title's folder exists.</summary>
    private void LoadCnfSettings()
    {
        if (CnfSettingsStatusText == null) return;
        var title = CnfTitleFolder();
        CnfPicturePanel.IsEnabled = title != null;
        CnfOtherExpander.IsEnabled = title != null;
        if (title == null)
        {
            CnfSettingsStatusText.Text = "Not found yet. Start CNF once, so its data\\TITLE_ID folder is made, then open this page again.";
            return;
        }

        var file = Path.Combine(title, "settings.ini");
        var doc = IniDocument.Load(file);
        _cnfLoading = true;
        try
        {
            foreach (var s in CnfSettings.Picture)
            {
                if (!_cnfCombos.TryGetValue(s.Key, out var entry)) continue;
                var value = doc.Get(CnfPictureSection, s.Key) ?? doc.Get(null, s.Key) ?? s.Default;
                var index = entry.Box.Items.Cast<ComboBoxItem>().ToList().FindIndex(i => (string?)i.Tag == value);
                entry.Box.SelectedIndex = index < 0 ? 0 : index;
            }
            foreach (var s in CnfSettings.Untested)
            {
                if (!_cnfCombos.TryGetValue(s.Key, out var entry)) continue;
                var value = doc.Get(CnfUntestedSection, s.Key) ?? doc.Get(null, s.Key) ?? s.Default;
                var index = entry.Box.Items.Cast<ComboBoxItem>().ToList().FindIndex(i => (string?)i.Tag == value);
                entry.Box.SelectedIndex = index < 0 ? 0 : index;
            }
        }
        finally { _cnfLoading = false; }
        CnfSettingsStatusText.Text = "Changes are written to " + file + " at once. Some take effect at the next start.";
    }

    private void CnfWriteSetting(string key, string section, string value)
    {
        var title = CnfTitleFolder();
        if (title == null) return;
        var file = Path.Combine(title, "settings.ini");
        try
        {
            var doc = IniDocument.Load(file);
            doc.Set(section, key, value);
            doc.SaveAtomic(file);
            CnfSettingsStatusText.Text = $"{key} = {value} written to settings.ini.";
        }
        catch (Exception ex)
        {
            CnfSettingsStatusText.Text = "Not written: " + ex.Message;
        }
    }

    /// <summary>True while a larp.exe from the runner's bin folder is running.</summary>
    private static bool CnfGameRunning(string folder)
    {
        var bin = Path.GetFullPath(Path.Combine(folder, "bin")).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        foreach (var process in System.Diagnostics.Process.GetProcessesByName("larp"))
        {
            try
            {
                if (process.HasExited) continue;
                if (process.MainModule?.FileName is string file &&
                    Path.GetFullPath(file).StartsWith(bin, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            catch (System.ComponentModel.Win32Exception)
            {
                // Unrelated elevated/protected process or 32/64 mismatch: cannot inspect, do not assume it is ours.
            }
            catch (InvalidOperationException)
            {
                // Process exited between enumeration and MainModule check.
            }
            finally
            {
                process.Dispose();
            }
        }
        return false;
    }

    /// <summary>
    /// Community CNF-Larp and Larp-AMD: watches the game process after Play. When the game that was seen running has closed,
    /// settings.ini is read again and the page shows what it holds. Stops when the token is cancelled.
    /// </summary>
    private void WatchCnfGameExit(string folder, CancellationToken token)
    {
        _ = Task.Run(async () =>
        {
            var seen = false;
            try
            {
                while (!token.IsCancellationRequested)
                {
                    await Task.Delay(2000, token);
                    if (CnfGameRunning(folder)) seen = true;
                    else if (seen)
                    {
                        await Dispatcher.InvokeAsync(LoadCnfSettings);
                        return;
                    }
                }
            }
            catch (OperationCanceledException) { }
        });
    }

    private static Dictionary<string, string> ParseIniValues(string text) =>
        IniDocument.Parse(text).GetSectionValues();

    private static string CnfSetIniValue(string text, string section, string key, string value)
    {
        var doc = IniDocument.Parse(text);
        doc.Set(section, key, value);
        return doc.ToString();
    }
}
