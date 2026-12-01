using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace TrayHub;

sealed class PendingUpdate
{
    public string Manager { get; init; } = "";
    public string Name { get; init; } = "";
    public string Id { get; init; } = "";
    public string Current { get; init; } = "";
    public string Available { get; init; } = "";
    /// winget lists some packages only for explicit upgrade (they are skipped by "upgrade --all").
    public bool ExplicitOnly { get; init; }
    public string Status { get; set; } = "";
    public string Key => Manager + ":" + Id;
}

abstract class Provider
{
    public abstract string Name { get; }
    /// Re-resolved on each use so a manager installed while TrayHub runs is picked up.
    public string? Exe => Locate();
    protected abstract string? Locate();
    public bool IsInstalled => Exe != null;
    /// How to install this manager (and what it needs) when missing.
    public abstract (string Label, Action Run) Installer { get; }
    public abstract Task<List<PendingUpdate>> CheckAsync(CancellationToken ct);
    /// null = updated; a message starting "Updated"/"Already" = success with a note; anything else = error.
    protected abstract Task<string?> UpgradeOneAsync(PendingUpdate u, Action<string> log, Action<string> progress, CancellationToken ct);

    /// A package that prints nothing at all for this long is treated as hung.
    protected const int StallMs = 15 * 60 * 1000;

    public virtual async Task UpgradeAsync(IList<PendingUpdate> items, Action<PendingUpdate> changed, Action<string> log, CancellationToken ct)
    {
        foreach (var u in items)
        {
            ct.ThrowIfCancellationRequested();
            if (!Shell.IsSafeId(u.Id)) { u.Status = "Skipped (odd id)"; changed(u); continue; }
            log($"── {Name}: {u.Name} {u.Current} → {u.Available}");
            // Live status: phase (from the tool's output) + detail (progress text or MB downloaded) + elapsed.
            // Tools often print nothing while downloading when not attached to a console, so this ticks
            // every second on its own.
            var started = DateTime.Now;
            string phase = "starting", detail = "";
            void Show()
            {
                var el = DateTime.Now - started;
                u.Status = $"Updating… {phase}{(detail.Length > 0 ? " " + detail : "")} · {(int)el.TotalMinutes}:{el.Seconds:00}";
                changed(u);
            }
            void Line(string l)
            {
                log(l);
                var t = l.TrimStart();
                if (t.StartsWith("Downloading", StringComparison.OrdinalIgnoreCase)) { phase = "downloading"; detail = ""; }
                else if (t.StartsWith("Starting package install", StringComparison.OrdinalIgnoreCase) || t.StartsWith("Installing", StringComparison.OrdinalIgnoreCase)) { phase = "installing"; detail = ""; }
                else if (t.StartsWith("Successfully verified", StringComparison.OrdinalIgnoreCase)) { phase = "verified"; detail = ""; }
            }
            void Progress(string p) { if (p.Length > 0) detail = p; }
            Show();
            string? res;
            using (var ticker = new Timer(_ =>
            {
                if (phase == "downloading")
                {
                    long b = DownloadedBytes(u, started);
                    if (b > 0) detail = $"{b / 1048576.0:F0} MB";
                }
                Show();
            }, null, 1000, 1000))
            {
                try { res = await UpgradeOneAsync(u, Line, Progress, ct); }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { res = ex.Message; }
            }
            bool ok = res == null || res.StartsWith("Updated") || res.StartsWith("Already");
            u.Status = res == null ? "Updated" : ok ? res : "Failed: " + res;
            log(ok ? "   ✓ " + u.Status : "   ✗ " + res);
            changed(u);
        }
    }

    /// Bytes downloaded so far for this update, or -1 if the manager doesn't expose it.
    protected virtual long DownloadedBytes(PendingUpdate u, DateTime since) => -1;

    protected static string? Existing(string p) => File.Exists(p) ? p : null;

    /// Last meaningful line of a tool's output, for error messages.
    protected static string LastLine(string output)
    {
        var lines = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (lines.Length == 0) return "";
        var l = lines[^1];
        return l.Length > 140 ? l[..140] + "…" : l;
    }

    public static List<Provider> All() => new() { new WingetProvider(), new ScoopProvider(), new ChocoProvider(), new NpmProvider() };
}

sealed class WingetProvider : Provider
{
    public const string AppInstallerId = "Microsoft.AppInstaller";
    public override string Name => "winget";

    protected override string? Locate() => Shell.FindOnPath("winget.exe") ?? Existing(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\WindowsApps\winget.exe"));

    /// Microsoft's supported repair route: re-registers App Installer, or installs it together with its
    /// framework dependencies (VCLibs, UI.Xaml) through the Microsoft.WinGet.Client module.
    public const string Bootstrap =
        "if (-not (Get-Command winget -ErrorAction SilentlyContinue)) { " +
        "Write-Host 'winget not found: installing it and its dependencies...'; " +
        "try { Add-AppxPackage -RegisterByFamilyName -MainPackage Microsoft.DesktopAppInstaller_8wekyb3d8bbwe -ErrorAction Stop } catch { } }; " +
        "if (-not (Get-Command winget -ErrorAction SilentlyContinue)) { " +
        "Install-PackageProvider -Name NuGet -MinimumVersion 2.8.5.201 -Force -Scope CurrentUser | Out-Null; " +
        "Install-Module Microsoft.WinGet.Client -Scope CurrentUser -Force -AllowClobber -Repository PSGallery; " +
        "Repair-WinGetPackageManager -Latest -Force }";

    public override (string, Action) Installer => ("Install / repair winget…", () => Shell.RunVisiblePowerShell("Installing winget",
        Bootstrap + "; if (Get-Command winget -ErrorAction SilentlyContinue) { winget --version } else { " +
        "Install-Module Microsoft.WinGet.Client -Scope CurrentUser -Force -AllowClobber -Repository PSGallery; Repair-WinGetPackageManager -Latest -Force; winget --version }"));

    public override async Task<List<PendingUpdate>> CheckAsync(CancellationToken ct)
    {
        // Right after App Installer updates, the winget alias can't be launched for a few seconds while
        // Windows re-registers it, so retry for up to a minute.
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                var (_, output, _) = await Shell.RunAsync(Exe!, "upgrade --accept-source-agreements --disable-interactivity", ct, timeoutMs: 5 * 60 * 1000);
                return Parse(output);
            }
            catch (Win32Exception) when (attempt < 12)
            {
                await Task.Delay(5000, ct);
            }
        }
    }

    /// winget installs the dependencies a package declares (VC++ runtimes, .NET, MSIX frameworks,
    /// Windows features) before the package itself, so nothing extra is needed here.
    protected override async Task<string?> UpgradeOneAsync(PendingUpdate u, Action<string> log, Action<string> progress, CancellationToken ct)
    {
        int code; string output;
        try
        {
            (code, output, _) = await Shell.RunAsync(Exe!,
                $"upgrade --id \"{u.Id}\" --exact --silent --accept-package-agreements --accept-source-agreements --disable-interactivity",
                ct, log, onProgress: progress, stallMs: StallMs);
        }
        catch (Exception) when (IsAppInstaller(u) && !ct.IsCancellationRequested)
        {
            // Updating App Installer replaces winget.exe itself, which can cut the client off.
            return await VerifyAsync(u, ct);
        }
        bool Has(string s) => output.Contains(s, StringComparison.OrdinalIgnoreCase);
        if (code == 0 || Has("Successfully installed"))
            return Has("restart") ? "Updated (restart to finish)" : null;
        if (Has("No applicable") || Has("No available upgrade") || Has("No newer package")) return "Already up to date";
        if (IsAppInstaller(u)) return await VerifyAsync(u, ct);
        var why = LastLine(output);
        return why.Length > 0 ? $"{why} (0x{code:X8})" : $"winget exit 0x{code:X8}";
    }

    /// winget downloads installers into %TEMP%\WinGet\<id>.<version>\; size the files written since we started.
    protected override long DownloadedBytes(PendingUpdate u, DateTime since)
    {
        try
        {
            var dir = Path.Combine(Path.GetTempPath(), "WinGet");
            if (!Directory.Exists(dir)) return -1;
            long total = 0;
            foreach (var f in new DirectoryInfo(dir).EnumerateFiles("*", SearchOption.AllDirectories))
                if (f.LastWriteTime >= since.AddSeconds(-5)) total += f.Length;
            return total;
        }
        catch { return -1; }
    }

    static bool IsAppInstaller(PendingUpdate u) => u.Id.Equals(AppInstallerId, StringComparison.OrdinalIgnoreCase);

    async Task<string?> VerifyAsync(PendingUpdate u, CancellationToken ct)
    {
        for (int attempt = 1; attempt <= 12; attempt++)
        {
            await Task.Delay(5000, ct);
            try
            {
                var (_, output, _) = await Shell.RunAsync(Exe!, $"list --id \"{u.Id}\" --exact --accept-source-agreements --disable-interactivity", ct, timeoutMs: 120_000);
                return output.Contains(u.Available) && Parse(output).Count == 0 ? null : "App Installer did not finish updating";
            }
            catch (Win32Exception) { /* winget being re-registered; try again */ }
        }
        return "App Installer did not finish updating";
    }

    /// Parses winget's fixed-width tables. Columns come from the header line, so names with
    /// spaces work. Handles the second "require explicit targeting" table and skips pinned ones.
    public static List<PendingUpdate> Parse(string text)
    {
        var list = new List<PendingUpdate>();
        var lines = text.Split('\n', '\r');
        bool inTable = false, explicitOnly = false, skipTable = false;
        int nameCol = 0, idCol = 0, verCol = 0, availCol = 0, srcCol = -1;

        for (int i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (!inTable)
            {
                if (line.Contains("explicit targeting", StringComparison.OrdinalIgnoreCase)) explicitOnly = true;
                if (line.Contains("pinned", StringComparison.OrdinalIgnoreCase)) skipTable = true;
                int n = line.IndexOf("Name", StringComparison.Ordinal);
                int next = i + 1;
                while (next < lines.Length && lines[next].Length == 0) next++; // "\r\n" splits leave empties
                if (n >= 0 && next < lines.Length && lines[next].TrimStart().StartsWith("---"))
                {
                    idCol = line.IndexOf(" Id ", n, StringComparison.Ordinal) + 1;
                    verCol = line.IndexOf(" Version ", n, StringComparison.Ordinal) + 1;
                    availCol = line.IndexOf(" Available", n, StringComparison.Ordinal) + 1;
                    int s = line.IndexOf(" Source", n, StringComparison.Ordinal);
                    srcCol = s >= 0 ? s + 1 : -1;
                    nameCol = n;
                    if (idCol > 0 && verCol > idCol && availCol > verCol) { inTable = true; i = next; }
                }
                continue;
            }

            if (line.Length == 0 && i + 1 < lines.Length && lines[i + 1].Length > 0) continue; // \r\n gap
            var row = TryRow(line, nameCol, idCol, verCol, availCol, srcCol);
            if (row == null) { inTable = false; skipTable = false; continue; }
            if (!skipTable)
                list.Add(new PendingUpdate { Manager = "winget", Name = row.Value.name, Id = row.Value.id, Current = row.Value.cur, Available = row.Value.avail, ExplicitOnly = explicitOnly });
        }
        return list;
    }

    static (string name, string id, string cur, string avail)? TryRow(string line, int nameCol, int idCol, int verCol, int availCol, int srcCol)
    {
        if (line.Length <= availCol) return null;
        if (line[idCol - 1] != ' ' || line[verCol - 1] != ' ' || line[availCol - 1] != ' ') return null;
        string name = line[nameCol..idCol].Trim();
        string id = line[idCol..verCol].Trim();
        string cur = line[verCol..availCol].Trim();
        string avail = (srcCol > availCol && line.Length > srcCol ? line[availCol..srcCol] : line[availCol..]).Trim();
        if (srcCol > availCol && line.Length > srcCol && line[srcCol - 1] != ' ') return null;
        if (name.Length == 0 || id.Length == 0 || cur.Length == 0 || avail.Length == 0) return null;
        if (id.Contains(' ') || cur.Contains(' ') || avail.Contains(' ')) return null;
        return (name, id, cur, avail);
    }
}

sealed class ScoopProvider : Provider
{
    public override string Name => "Scoop";
    protected override string? Locate() => Shell.FindOnPath("scoop.cmd", "scoop.ps1") ?? Existing(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), @"scoop\shims\scoop.ps1"));

    // Official per-user installer (no admin); Scoop needs git for its buckets, so add that too.
    public override (string, Action) Installer => ("Install Scoop…", () => Shell.RunVisiblePowerShell("Installing Scoop",
        "Set-ExecutionPolicy -ExecutionPolicy RemoteSigned -Scope CurrentUser -Force; " +
        "Invoke-RestMethod -Uri https://get.scoop.sh | Invoke-Expression; " +
        "$env:PATH = [Environment]::GetEnvironmentVariable('PATH','User') + ';' + $env:PATH; " +
        "scoop install git"));

    static Task<(int, string, string)> Ps(string command, CancellationToken ct, Action<string>? log = null, Action<string>? progress = null, int stallMs = 0) =>
        Shell.RunAsync("powershell.exe", $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"{command}\"", ct, log, onProgress: progress, stallMs: stallMs);

    public override async Task<List<PendingUpdate>> CheckAsync(CancellationToken ct)
    {
        var (_, _, output) = await Ps("scoop update *> $null; ConvertTo-Json -Compress -InputObject @(scoop status 6> $null)", ct);
        var list = new List<PendingUpdate>();
        int start = output.IndexOf('[');
        if (start < 0) return list;
        using var doc = JsonDocument.Parse(output[start..]);
        foreach (var e in doc.RootElement.EnumerateArray())
        {
            string Get(string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
            var name = Get("Name");
            var latest = Get("Latest Version");
            if (name.Length == 0 || latest.Length == 0) continue;
            list.Add(new PendingUpdate { Manager = Name, Name = name, Id = name, Current = Get("Installed Version"), Available = latest });
        }
        return list;
    }

    /// scoop update also installs any dependencies the new version declares.
    protected override async Task<string?> UpgradeOneAsync(PendingUpdate u, Action<string> log, Action<string> progress, CancellationToken ct)
    {
        var (code, output, _) = await Ps($"scoop update '{u.Id}'", ct, log, progress, StallMs);
        return code == 0 ? null : $"{LastLine(output)} (exit {code})";
    }
}

sealed class ChocoProvider : Provider
{
    public override string Name => "Chocolatey";
    protected override string? Locate() => Shell.FindOnPath("choco.exe") ?? Existing(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"chocolatey\bin\choco.exe"));

    public override (string, Action) Installer => ("Install Chocolatey… (admin)", () => Shell.RunVisiblePowerShell("Installing Chocolatey",
        WingetProvider.Bootstrap + "; winget install --id Chocolatey.Chocolatey --exact --accept-package-agreements --accept-source-agreements"));

    public override async Task<List<PendingUpdate>> CheckAsync(CancellationToken ct)
    {
        var (_, _, output) = await Shell.RunAsync(Exe!, "outdated --limit-output --ignore-pinned", ct, timeoutMs: 5 * 60 * 1000);
        var list = new List<PendingUpdate>();
        foreach (var raw in output.Split('\n'))
        {
            var p = raw.Trim().Split('|');
            if (p.Length < 3 || p[0].Length == 0) continue;
            if (p.Length >= 4 && p[3].Equals("true", StringComparison.OrdinalIgnoreCase)) continue;
            list.Add(new PendingUpdate { Manager = Name, Name = p[0], Id = p[0], Current = p[1], Available = p[2] });
        }
        return list;
    }

    protected override Task<string?> UpgradeOneAsync(PendingUpdate u, Action<string> log, Action<string> progress, CancellationToken ct) =>
        throw new NotSupportedException();

    /// Chocolatey needs admin, so upgrade all selected packages (and their dependencies) behind one UAC prompt.
    public override async Task UpgradeAsync(IList<PendingUpdate> items, Action<PendingUpdate> changed, Action<string> log, CancellationToken ct)
    {
        var ok = items.Where(u => Shell.IsSafeId(u.Id)).ToList();
        foreach (var u in items.Except(ok)) { u.Status = "Skipped (odd id)"; changed(u); }
        if (ok.Count == 0) return;
        foreach (var u in ok) { u.Status = "Updating (admin window)…"; changed(u); }
        log($"── Chocolatey: {string.Join(", ", ok.Select(u => u.Id))} (needs admin: approve the UAC prompt)");

        string result;
        try
        {
            using var p = Process.Start(new ProcessStartInfo(Exe!, $"upgrade {string.Join(' ', ok.Select(u => u.Id))} -y --no-progress")
            {
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Normal,
            })!;
            await p.WaitForExitAsync(ct);
            result = p.ExitCode is 0 or 3010 ? (p.ExitCode == 3010 ? "Updated (restart to finish)" : "Updated") : $"Failed: choco exit {p.ExitCode}";
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { result = "Cancelled (UAC declined)"; }
        log("   " + result);
        foreach (var u in ok) { u.Status = result; changed(u); }
    }
}

sealed class NpmProvider : Provider
{
    public override string Name => "npm";
    protected override string? Locate() => Shell.FindOnPath("npm.cmd") ?? Existing(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"nodejs\npm.cmd"));

    public override (string, Action) Installer => ("Install Node.js (npm)…", () => Shell.RunVisiblePowerShell("Installing Node.js",
        WingetProvider.Bootstrap + "; winget install --id OpenJS.NodeJS.LTS --exact --accept-package-agreements --accept-source-agreements"));

    public override async Task<List<PendingUpdate>> CheckAsync(CancellationToken ct)
    {
        var (_, _, output) = await Shell.RunAsync("cmd.exe", "/d /c npm outdated -g --json", ct, timeoutMs: 3 * 60 * 1000);
        var list = new List<PendingUpdate>();
        int start = output.IndexOf('{');
        if (start < 0) return list;
        using var doc = JsonDocument.Parse(output[start..]);
        if (doc.RootElement.TryGetProperty("error", out var err))
        {
            // No global prefix folder yet simply means no global packages.
            if (err.TryGetProperty("code", out var code) && code.GetString() == "ENOENT") return list;
            throw new Exception(err.TryGetProperty("summary", out var sum) ? sum.GetString() : "npm error");
        }
        foreach (var pkg in doc.RootElement.EnumerateObject())
        {
            string Get(string k) => pkg.Value.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
            var latest = Get("latest");
            var cur = Get("current");
            if (latest.Length == 0 || latest == cur) continue;
            list.Add(new PendingUpdate { Manager = Name, Name = pkg.Name, Id = pkg.Name, Current = cur, Available = latest });
        }
        return list;
    }

    /// npm installs the package's dependency tree as part of the install.
    protected override async Task<string?> UpgradeOneAsync(PendingUpdate u, Action<string> log, Action<string> progress, CancellationToken ct)
    {
        var (code, output, _) = await Shell.RunAsync("cmd.exe", $"/d /c npm install -g {u.Id}@latest", ct, log, onProgress: progress, stallMs: StallMs);
        return code == 0 ? null : $"{LastLine(output)} (exit {code})";
    }
}
