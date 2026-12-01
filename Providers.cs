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
    public abstract string? Exe { get; }
    public bool IsInstalled => Exe != null;
    public abstract Task<List<PendingUpdate>> CheckAsync(CancellationToken ct);
    protected abstract Task<string?> UpgradeOneAsync(PendingUpdate u, Action<string> log, CancellationToken ct);

    /// Returns null on success, else an error message. Override to batch.
    public virtual async Task UpgradeAsync(IList<PendingUpdate> items, Action<PendingUpdate> changed, Action<string> log, CancellationToken ct)
    {
        foreach (var u in items)
        {
            ct.ThrowIfCancellationRequested();
            if (!Shell.IsSafeId(u.Id)) { u.Status = "Skipped (odd id)"; changed(u); continue; }
            u.Status = "Updating…"; changed(u);
            log($"── {Name}: {u.Name} {u.Current} → {u.Available}");
            string? err;
            try { err = await UpgradeOneAsync(u, log, ct); }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { err = ex.Message; }
            u.Status = err == null ? "Updated" : "Failed: " + err;
            log(err == null ? "   ✓ done" : "   ✗ " + err);
            changed(u);
        }
    }

    public static List<Provider> All() => new() { new WingetProvider(), new ScoopProvider(), new ChocoProvider(), new NpmProvider() };
}

sealed class WingetProvider : Provider
{
    public override string Name => "winget";
    public override string? Exe { get; } = Shell.FindOnPath("winget.exe") ?? Existing(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\WindowsApps\winget.exe"));

    static string? Existing(string p) => File.Exists(p) ? p : null;

    public override async Task<List<PendingUpdate>> CheckAsync(CancellationToken ct)
    {
        var (_, output, _) = await Shell.RunAsync(Exe!, "upgrade --accept-source-agreements --disable-interactivity", ct, timeoutMs: 5 * 60 * 1000);
        return Parse(output);
    }

    protected override async Task<string?> UpgradeOneAsync(PendingUpdate u, Action<string> log, CancellationToken ct)
    {
        var (code, _, _) = await Shell.RunAsync(Exe!,
            $"upgrade --id \"{u.Id}\" --exact --silent --accept-package-agreements --accept-source-agreements --disable-interactivity",
            ct, log);
        return code == 0 ? null : $"winget exit 0x{code:X8}";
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
    public override string? Exe { get; } = Shell.FindOnPath("scoop.cmd", "scoop.ps1") ?? Existing(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), @"scoop\shims\scoop.ps1"));

    static string? Existing(string p) => File.Exists(p) ? p : null;

    static Task<(int, string, string)> Ps(string command, CancellationToken ct, Action<string>? log = null) =>
        Shell.RunAsync("powershell.exe", $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"{command}\"", ct, log);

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

    protected override async Task<string?> UpgradeOneAsync(PendingUpdate u, Action<string> log, CancellationToken ct)
    {
        var (code, _, _) = await Ps($"scoop update '{u.Id}'", ct, log);
        return code == 0 ? null : $"scoop exit {code}";
    }
}

sealed class ChocoProvider : Provider
{
    public override string Name => "Chocolatey";
    public override string? Exe { get; } = Shell.FindOnPath("choco.exe") ?? Existing(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"chocolatey\bin\choco.exe"));

    static string? Existing(string p) => File.Exists(p) ? p : null;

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

    protected override Task<string?> UpgradeOneAsync(PendingUpdate u, Action<string> log, CancellationToken ct) =>
        throw new NotSupportedException();

    /// Chocolatey needs admin, so upgrade all selected packages behind a single UAC prompt.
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
            result = p.ExitCode == 0 ? "Updated" : $"Failed: choco exit {p.ExitCode}";
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { result = "Cancelled (UAC declined)"; }
        log("   " + result);
        foreach (var u in ok) { u.Status = result; changed(u); }
    }
}

sealed class NpmProvider : Provider
{
    public override string Name => "npm";
    public override string? Exe { get; } = Shell.FindOnPath("npm.cmd");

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

    protected override async Task<string?> UpgradeOneAsync(PendingUpdate u, Action<string> log, CancellationToken ct)
    {
        var (code, _, _) = await Shell.RunAsync("cmd.exe", $"/d /c npm install -g {u.Id}@latest", ct, log);
        return code == 0 ? null : $"npm exit {code}";
    }
}
