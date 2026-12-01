// TrayHub – one tray icon for app/package updates (winget, Scoop, Chocolatey, npm)
// and quick access to Windows utilities. A Windows take on the Vorssaint idea. MIT licence.
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace TrayHub;

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        // Headless test mode: TrayHub.exe --dump <file>  → runs every check and writes the results.
        if (args.Length >= 2 && args[0] == "--dump") return Dump(args[1]);
        // Renders the updates window after a real check to a PNG (layout testing).
        if (args.Length >= 2 && args[0] == "--snapshot") return Snapshot(args[1]);

        using var mutex = new Mutex(true, @"Local\TrayHub.Single", out bool first);
        using var showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\TrayHub.Show");
        if (!first) { showEvent.Set(); return 0; }

        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());

        Power.SetEfficient(true);
        var app = new TrayApp(SettingsStore.Load(), args.Contains("--show"));
        ThreadPool.RegisterWaitForSingleObject(showEvent, (_, _) => app.BringToFront(), null, Timeout.Infinite, false);
        // Give back start-up memory once the tray icon is up.
        var trim = new System.Windows.Forms.Timer { Interval = 5000 };
        trim.Tick += (_, _) => { trim.Dispose(); Power.Trim(); };
        trim.Start();
        Application.Run(app);
        return 0;
    }

    static int Snapshot(string png)
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
        var s = new Settings();
        var c = new UpdateCenter(s, SynchronizationContext.Current);
        var w = new UpdatesWindow(c, s, Art.Make(3, false, false)) { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new System.Drawing.Point(-4000, 0) };
        w.Shown += async (_, _) =>
        {
            await c.CheckAsync();
            await Task.Delay(300);
            using var bmp = new System.Drawing.Bitmap(w.Width, w.Height);
            w.DrawToBitmap(bmp, new System.Drawing.Rectangle(0, 0, w.Width, w.Height));
            bmp.Save(png);
            using var icon = Art.Make(6, false, false, 64).ToBitmap();
            icon.Save(Path.ChangeExtension(png, ".icon.png"));
            Application.ExitThread();
        };
        Application.Run(w);
        return 0;
    }

    static int Dump(string file)
    {
        var sb = new StringBuilder();
        var c = new UpdateCenter(new Settings(), null);
        c.Log += l => sb.AppendLine("log: " + l);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        Task.Run(c.CheckAsync).GetAwaiter().GetResult();
        sb.AppendLine($"elapsed: {sw.Elapsed.TotalSeconds:F1}s");
        foreach (var p in c.Providers) sb.AppendLine($"provider {p.Name}: {(p.IsInstalled ? p.Exe : "not installed")}");
        foreach (var u in c.Items) sb.AppendLine($"{u.Manager,-10} {u.Id,-40} {u.Current,-14} -> {u.Available,-14} {(u.ExplicitOnly ? "(explicit)" : "")}  [{u.Name}]");
        foreach (var t in Tools.All) sb.AppendLine($"tool {t.Title}: {Tools.Resolve(t) ?? "(not found)"}");
        File.WriteAllText(file, sb.ToString());
        return 0;
    }
}
