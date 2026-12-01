using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace TrayHub;

/// A companion utility. Found by exe path or by its Start menu name (shell:AppsFolder covers
/// both classic and Store/MSIX apps); if it isn't installed the menu offers a winget install.
sealed record Tool(string Title, string What, string[] StartNames, string? WingetId, string? ExePath = null);

static class Tools
{
    static readonly string LocalPrograms = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs");

    public static readonly Tool[] All =
    {
        new("PowerToys", "Command Palette, Awake, FancyZones, Peek…", new[] { "PowerToys" }, "Microsoft.PowerToys"),
        new("Command Palette", "Launcher / command bar (Win+Alt+Space)", new[] { "Command Palette" }, null),
        new("EarTrumpet", "Per-app volume mixer", new[] { "EarTrumpet" }, "File-New-Project.EarTrumpet"),
        new("Ditto", "Clipboard history", new[] { "Ditto" }, "Ditto.Ditto"),
        new("Espanso", "Text snippets / expander", new[] { "Espanso" }, "Espanso.Espanso"),
        new("DropPoint", "Drag-and-drop file shelf", new[] { "DropPoint" }, "GameGodS3.DropPoint"),
        new("Bulk Crap Uninstaller", "Clean app uninstaller", new[] { "BCUninstaller", "Bulk Crap Uninstaller" }, "Klocman.BulkCrapUninstaller"),
        new("UniGetUI", "Advanced package manager GUI", new[] { "UniGetUI" }, "Devolutions.UniGetUI"),
        new("WinPulse", "System monitor widget", Array.Empty<string>(), null, Path.Combine(LocalPrograms, @"WinPulse\WinPulse.exe")),
    };

    public static readonly (string Title, string Target)[] WindowsLinks =
    {
        ("Windows Update", "ms-settings:windowsupdate"),
        ("Installed apps", "ms-settings:appsfeatures"),
        ("Startup apps", "ms-settings:startupapps"),
        ("Volume mixer", "ms-settings:apps-volume"),
        ("Storage cleanup", "ms-settings:storagesense"),
        ("Power & battery", "ms-settings:powersleep"),
        ("Task Manager", "taskmgr.exe"),
    };

    static Dictionary<string, string>? _apps;
    static DateTime _appsAt;

    /// Start-menu name → launch path (AUMID or file path), cached for two minutes.
    static Dictionary<string, string> StartApps()
    {
        if (_apps != null && DateTime.Now - _appsAt < TimeSpan.FromMinutes(2)) return _apps;
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        object? shell = null;
        try
        {
            var t = Type.GetTypeFromProgID("Shell.Application");
            if (t != null)
            {
                shell = Activator.CreateInstance(t);
                dynamic folder = ((dynamic)shell!).NameSpace("shell:AppsFolder");
                foreach (dynamic item in folder.Items())
                {
                    string name = item.Name, path = item.Path;
                    if (!string.IsNullOrEmpty(name) && !string.IsNullOrEmpty(path)) map.TryAdd(name, path);
                }
            }
        }
        catch { /* shell unavailable: tools just show as not found */ }
        finally { if (shell != null) Marshal.FinalReleaseComObject(shell); }
        _appsAt = DateTime.Now;
        return _apps = map;
    }

    public static void InvalidateCache() => _apps = null;

    public static string? Resolve(Tool t)
    {
        if (t.ExePath != null && File.Exists(t.ExePath)) return t.ExePath;
        if (t.StartNames.Length == 0) return null;
        var apps = StartApps();
        foreach (var n in t.StartNames)
            if (apps.TryGetValue(n, out var p)) return Launchable(p);
        foreach (var n in t.StartNames)
            foreach (var kv in apps)
                if (kv.Key.StartsWith(n + " ", StringComparison.OrdinalIgnoreCase)) return Launchable(kv.Value);
        return null;
    }

    static string Launchable(string appsPath) =>
        File.Exists(appsPath) ? appsPath : @"shell:AppsFolder\" + appsPath;

    public static void Launch(string target)
    {
        if (target.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
            Process.Start(new ProcessStartInfo("explorer.exe", "\"" + target + "\"") { UseShellExecute = true });
        else
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
    }

    /// Opens a window that installs the tool with winget (bootstrapping winget first if it is
    /// missing). winget pulls in the tool's declared dependencies, e.g. runtimes.
    public static void Install(Tool t) => InstallMany(new[] { t });

    /// Installs several tools one after another in a single window.
    public static void InstallMany(IReadOnlyList<Tool> tools)
    {
        var ok = tools.Where(t => t.WingetId != null && Shell.IsSafeId(t.WingetId)).ToList();
        if (ok.Count == 0) return;
        var steps = string.Join("; ", ok.Select(t =>
            $"Write-Host ''; Write-Host '== {t.Title} ==' -ForegroundColor Cyan; " +
            $"winget install --id {t.WingetId} --exact --accept-package-agreements --accept-source-agreements"));
        Shell.RunVisiblePowerShell(ok.Count == 1 ? $"Installing {ok[0].Title}" : $"Installing {ok.Count} utilities",
            WingetProvider.Bootstrap + "; " + steps);
        InvalidateCache();
    }
}
