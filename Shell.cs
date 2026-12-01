using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace TrayHub;

static class Shell
{
    /// Package ids are passed on command lines, so only allow characters real ids use.
    static readonly Regex SafeId = new(@"^[A-Za-z0-9@._+\-/]+$", RegexOptions.Compiled);
    public static bool IsSafeId(string id) => id.Length is > 0 and < 200 && SafeId.IsMatch(id);

    public static string? FindOnPath(params string[] names)
    {
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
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

    public static async Task<(int Code, string Output, string Stdout)> RunAsync(string file, string args, CancellationToken ct,
        Action<string>? onLine = null, int timeoutMs = 30 * 60 * 1000)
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
        using var p = new Process { StartInfo = psi };
        var sb = new StringBuilder();
        var so = new StringBuilder();
        var gate = new object();
        void Got(string? line, bool isOut)
        {
            if (line == null) return;
            lock (gate) { sb.AppendLine(line); if (isOut) so.AppendLine(line); }
            if (onLine != null && IsWorthLogging(line)) onLine(line);
        }
        p.OutputDataReceived += (_, e) => Got(e.Data, true);
        p.ErrorDataReceived += (_, e) => Got(e.Data, false);
        p.Start();
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeoutMs);
        try { await p.WaitForExitAsync(cts.Token); }
        catch (OperationCanceledException)
        {
            try { p.Kill(true); } catch { }
            throw;
        }
        p.WaitForExit(); // flush async readers
        lock (gate) return (p.ExitCode, sb.ToString(), so.ToString());
    }

    /// Drops spinner frames and progress bars that winget/npm draw.
    static bool IsWorthLogging(string line)
    {
        var t = line.Trim();
        if (t.Length <= 1) return false;
        if (t.IndexOfAny(new[] { '█', '▒', '░' }) >= 0) return false;
        return true;
    }
}
