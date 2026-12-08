// SPDX-License-Identifier: GPL-2.0-only
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;

namespace AmericasLauncher.Services;

/// <summary>
/// Creates standard Windows .lnk desktop shortcuts using pure COM IShellLinkW + IPersistFile
/// (no PowerShell or WScript dependency).
/// </summary>
public static class ShortcutService
{
    public static string SanitizeShortcutFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder();
        var lastSpace = false;
        foreach (var c in (name ?? "").Trim())
        {
            var mapped = c is '/' or '\\' ? ' ' : c;
            if (invalid.Contains(mapped)) continue;
            if (char.IsWhiteSpace(mapped))
            {
                if (!lastSpace) sb.Append(' ');
                lastSpace = true;
            }
            else
            {
                sb.Append(mapped);
                lastSpace = false;
            }
        }
        var clean = sb.ToString().Trim();
        return clean.Length == 0 ? "AmericasLauncher" : clean;
    }

    public static string CreateDesktopShortcut(
        string shortcutName,
        string targetExePath,
        string arguments,
        string workingDirectory,
        string? description = null,
        string? iconPath = null,
        string? destinationFolder = null)
    {
        if (string.IsNullOrWhiteSpace(targetExePath))
            throw new ArgumentException("Target executable path is required.", nameof(targetExePath));

        var folder = string.IsNullOrWhiteSpace(destinationFolder)
            ? Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)
            : destinationFolder;
        Directory.CreateDirectory(folder);

        var fileName = SanitizeShortcutFileName(shortcutName);
        if (!fileName.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
            fileName += ".lnk";
        var lnkPath = Path.Combine(folder, fileName);

        RunOnSta(() =>
        {
            var shellLinkType = Type.GetTypeFromCLSID(new Guid("00021401-0000-0000-C000-000000000046"), throwOnError: true)!;
            var link = (IShellLinkW)Activator.CreateInstance(shellLinkType)!;
            try
            {
                link.SetPath(targetExePath);
                link.SetArguments(arguments ?? "");
                if (!string.IsNullOrWhiteSpace(workingDirectory))
                    link.SetWorkingDirectory(workingDirectory);
                if (!string.IsNullOrWhiteSpace(description))
                    link.SetDescription(description);
                if (!string.IsNullOrWhiteSpace(iconPath))
                    link.SetIconLocation(iconPath, 0);

                var persist = (IPersistFile)link;
                persist.Save(lnkPath, fRemember: true);
            }
            finally
            {
                if (Marshal.IsComObject(link)) Marshal.ReleaseComObject(link);
            }
        });

        return lnkPath;
    }

    private static void RunOnSta(Action action)
    {
        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
        {
            action();
            return;
        }

        Exception? captured = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception ex) { captured = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (captured != null) throw new InvalidOperationException("Failed to create shortcut.", captured);
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cchMaxPath, IntPtr pfd, int fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cchMaxName);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cchMaxPath);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cchMaxPath);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out short pwHotkey);
        void SetHotkey(short wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cchIconPath, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, int dwReserved);
        void Resolve(IntPtr hwnd, int fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }
}
