using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace TrayHub;

sealed class StalledException : Exception
{
    public StalledException(int minutes) : base($"no progress for {minutes} min, stopped") { }
}

static class Shell
{
    /// Package ids are passed on command lines, so only allow characters real ids use.
    static readonly Regex SafeId = new(@"^[A-Za-z0-9@._+\-/]+$", RegexOptions.Compiled);
    public static bool IsSafeId(string id) => id.Length is > 0 and < 200 && SafeId.IsMatch(id);

    static readonly Regex SizeProgress = new(@"(\d+(?:[.,]\d+)?\s*[KMG]B)\s*/\s*(\d+(?:[.,]\d+)?\s*[KMG]B)", RegexOptions.Compiled);
    static readonly Regex PctProgress = new(@"(\d{1,3})\s*%", RegexOptions.Compiled);

    /// PATH as it is now in the registry, so tools installed after TrayHub started are found.
    static string CurrentPath()
    {
        string Read(RegistryKey root, string key)
        {
            try { using var k = root.OpenSubKey(key); return k?.GetValue("Path") as string ?? ""; } catch { return ""; }
        }
        var machine = Read(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\Session Manager\Environment");
        var user = Read(Registry.CurrentUser, "Environment");
        return Environment.ExpandEnvironmentVariables(machine + ";" + user + ";" + (Environment.GetEnvironmentVariable("PATH") ?? ""));
    }

    public static string? FindOnPath(params string[] names)
    {
        foreach (var dir in CurrentPath().Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            foreach (var n in names)
            {
                try
                {
                    var full = Path.Combine(dir.Trim().Trim('"'), n);
                    if (File.Exists(full)) return full;
                }
                catch { /* bad PATH entry */ }
            }
        return null;
    }

    /// Runs a console tool hidden. Progress bars/spinners go to onProgress as short text
    /// ("45 MB / 210 MB", "60%"); other lines go to onLine. If stallMs > 0 and the tool prints
    /// nothing for that long it is killed and StalledException is thrown.
    public static async Task<(int Code, string Output, string Stdout)> RunAsync(string file, string args, CancellationToken ct,
        Action<string>? onLine = null, int timeoutMs = 60 * 60 * 1000, Action<string>? onProgress = null, int stallMs = 0)
    {
        var psi = new ProcessStartInfo(file, args)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        psi.Environment["PATH"] = CurrentPath();
        using var p = new Process { StartInfo = psi };
        var sb = new StringBuilder();
        var so = new StringBuilder();
        var gate = new object();
        long lastActivity = Environment.TickCount64;
        void Got(string? line, bool isOut)
        {
            if (line == null) return;
            Interlocked.Exchange(ref lastActivity, Environment.TickCount64);
            var prog = ProgressOf(line);
            if (prog != null) { onProgress?.Invoke(prog); return; }
            lock (gate) { sb.AppendLine(line); if (isOut) so.AppendLine(line); }
            if (!IsNoise(line)) onLine?.Invoke(line); // keep "{" etc. in output (JSON), just not in the log
        }
        p.OutputDataReceived += (_, e) => Got(e.Data, true);
        p.ErrorDataReceived += (_, e) => Got(e.Data, false);
        p.Start();
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeoutMs);
        var exit = p.WaitForExitAsync(cts.Token);
        try
        {
            while (true)
            {
                var done = await Task.WhenAny(exit, Task.Delay(5000, cts.Token).ContinueWith(_ => { }));
                if (done == exit) { await exit; break; }
                cts.Token.ThrowIfCancellationRequested();
                if (stallMs > 0 && Environment.TickCount64 - Interlocked.Read(ref lastActivity) > stallMs)
                {
                    try { p.Kill(true); } catch { }
                    throw new StalledException(stallMs / 60000);
                }
            }
        }
        catch (OperationCanceledException)
        {
            try { p.Kill(true); } catch { }
            throw;
        }
        p.WaitForExit(); // flush async readers
        lock (gate) return (p.ExitCode, sb.ToString(), so.ToString());
    }

    static string? ProgressOf(string line)
    {
        var t = line.Trim();
        bool bar = t.IndexOfAny(new[] { '█', '▒', '░' }) >= 0;
        var m = SizeProgress.Match(t);
        if (m.Success && (bar || t.Length < 60)) return $"{m.Groups[1].Value} / {m.Groups[2].Value}";
        var pm = PctProgress.Match(t);
        if (pm.Success && (bar || t.Length < 12)) return pm.Groups[1].Value + "%";
        return bar ? "" : null;
    }

    /// Spinner frames and blank lines (kept out of the activity log only).
    static bool IsNoise(string line)
    {
        var t = line.Trim();
        return t.Length == 0 || (t.Length == 1 && "-\\|/".Contains(t[0]));
    }

    /// Opens a visible PowerShell window to run a setup script (so the user sees progress/UAC).
    public static Process? RunVisiblePowerShell(string title, string script)
    {
        var full = $"$Host.UI.RawUI.WindowTitle = '{title}'; {script}; Write-Host ''; Write-Host 'Done. You can close this window.' -ForegroundColor Green; Read-Host 'Press Enter to close' | Out-Null";
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(full));
        return Process.Start(new ProcessStartInfo("powershell.exe", $"-NoProfile -ExecutionPolicy Bypass -EncodedCommand {encoded}") { UseShellExecute = true });
    }
}
