using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace TrayHub;

sealed class TrayApp : ApplicationContext
{
    [DllImport("kernel32.dll")] static extern uint SetThreadExecutionState(uint flags);
    const uint ES_CONTINUOUS = 0x80000000, ES_SYSTEM_REQUIRED = 0x1, ES_DISPLAY_REQUIRED = 0x2;
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run", RunName = "TrayHub";

    readonly Settings _s;
    readonly UpdateCenter _c;
    readonly NotifyIcon _tray = new();
    readonly ContextMenuStrip _menu = new();
    // First look 3 min after login, then every 15 min (cheap: only compares timestamps).
    readonly System.Windows.Forms.Timer _timer = new() { Interval = 3 * 60_000 };
    readonly Control _invoker = new();
    UpdatesWindow? _window;
    Icon? _icon;
    bool _awake;
    HashSet<string> _notified = new();

    public TrayApp(Settings s, bool showWindow)
    {
        _s = s;
        _ = _invoker.Handle; // force handle creation so BeginInvoke works from the wait thread
        _c = new UpdateCenter(s, SynchronizationContext.Current);
        _c.Changed += Refresh;

        _menu.Opening += (_, _) => BuildMenu();
        _menu.Closed += (_, _) => _invoker.BeginInvoke(() =>
        {
            // Menu is rebuilt on every open; drop it (and the Start-menu app cache) while idle.
            var old = new List<ToolStripItem>(_menu.Items.Cast<ToolStripItem>());
            _menu.Items.Clear();
            foreach (var i in old) i.Dispose();
            Tools.InvalidateCache();
            Power.Trim();
        });
        _tray.ContextMenuStrip = _menu;
        _tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) ShowWindow(); };
        _tray.BalloonTipClicked += (_, _) => ShowWindow();
        _tray.Visible = true;
        Refresh();

        _timer.Tick += async (_, _) =>
        {
            _timer.Interval = 15 * 60_000;
            if (_c.Busy) return;
            var age = _s.LastCheck is DateTime d ? DateTime.Now - d : TimeSpan.MaxValue;
            var every = TimeSpan.FromHours(Math.Max(1, _s.CheckEveryHours));
            // On battery, wait until plugged in unless the last check is over a day old.
            bool due = age >= every && (!Power.OnBattery || age >= TimeSpan.FromHours(24) + every);
            if (due) { await _c.CheckAsync(); MaybeNotify(); Power.Trim(); }
        };
        _timer.Start();
        if (showWindow) ShowWindow();
    }

    /// Called (via the named event) when a second copy is launched.
    public void BringToFront() => _invoker.BeginInvoke(ShowWindow);

    void ShowWindow()
    {
        if (_window == null || _window.IsDisposed)
        {
            _window = new UpdatesWindow(_c, _s, _icon!);
            _window.FormClosed += (_, _) => { _window?.Dispose(); _window = null; _invoker.BeginInvoke(Power.Trim); };
        }
        _window.ShowAndFocus();
        if (_s.LastCheck == null && !_c.Busy) _ = _c.CheckAsync();
    }

    void Refresh()
    {
        var old = _icon;
        _icon = Art.Make(_c.Count, _c.Busy, _awake, SystemInformation.SmallIconSize.Width >= 24 ? 32 : 16);
        _tray.Icon = _icon;
        if (_window != null && !_window.IsDisposed) _window.Icon = _icon;
        old?.Dispose();

        int n = _c.Count;
        string tip = _c.Busy ? _c.BusyText : n == 0 ? "TrayHub – up to date" : $"TrayHub – {n} update{(n == 1 ? "" : "s")} available";
        if (_awake) tip += " · keeping awake";
        _tray.Text = tip.Length > 63 ? tip[..63] : tip;
    }

    void MaybeNotify()
    {
        if (!_s.NotifyOnUpdates) return;
        var now = _c.Visible.Select(u => u.Key + "@" + u.Available).ToHashSet();
        var fresh = now.Except(_notified).ToList();
        _notified = now;
        if (fresh.Count == 0) return;
        var names = _c.Visible.Where(u => fresh.Contains(u.Key + "@" + u.Available)).Select(u => u.Name).Take(4).ToList();
        _tray.ShowBalloonTip(8000, $"{_c.Count} update{(_c.Count == 1 ? "" : "s")} available",
            string.Join(", ", names) + (fresh.Count > names.Count ? "…" : "") + "\nClick to review.", ToolTipIcon.Info);
    }

    // ---------------------------------------------------------------- menu

    void BuildMenu()
    {
        _menu.Items.Clear();
        int n = _c.Count;

        var head = new ToolStripMenuItem(_c.Busy ? _c.BusyText : n == 0 ? "Everything is up to date" : $"{n} update{(n == 1 ? "" : "s")} available…")
        { Font = new Font(_menu.Font, FontStyle.Bold) };
        head.Click += (_, _) => ShowWindow();
        _menu.Items.Add(head);
        var winget = _c.Providers[0];
        if (!winget.IsInstalled)
        {
            var fix = new ToolStripMenuItem("⚠ winget is missing – " + winget.Installer.Label) { ForeColor = Color.Firebrick };
            fix.Click += (_, _) => Safe(winget.Installer.Run);
            _menu.Items.Add(fix);
        }
        if (_c.Busy) Add(_menu.Items, "Stop", _c.Cancel);
        Add(_menu.Items, "Check for updates now", async () => { await _c.CheckAsync(); MaybeNotify(); }, !_c.Busy);
        Add(_menu.Items, "Update all", async () => { ShowWindow(); await _c.UpgradeAsync(_c.Visible.ToList()); }, !_c.Busy && n > 0);
        _menu.Items.Add(new ToolStripSeparator());

        // Utilities
        // Installed tools launch directly; missing ones live under "Install" in normal (clickable-looking) text.
        var tools = new ToolStripMenuItem("Utilities");
        var missing = new List<Tool>();
        foreach (var t in Tools.All)
        {
            var target = Tools.Resolve(t);
            if (target != null)
            {
                var item = new ToolStripMenuItem(t.Title) { ToolTipText = t.What };
                item.Click += (_, _) => Safe(() => Tools.Launch(target));
                tools.DropDownItems.Add(item);
            }
            else if (t.WingetId != null) missing.Add(t);
        }
        if (missing.Count > 0)
        {
            if (tools.DropDownItems.Count > 0) tools.DropDownItems.Add(new ToolStripSeparator());
            var install = new ToolStripMenuItem($"Install ({missing.Count} not installed)");
            foreach (var t in missing)
            {
                var item = new ToolStripMenuItem($"{t.Title}  –  {t.What}") { ToolTipText = $"Installs {t.WingetId} with winget (plus any dependencies)" };
                item.Click += (_, _) => Safe(() => Tools.Install(t));
                install.DropDownItems.Add(item);
            }
            if (missing.Count > 1)
            {
                install.DropDownItems.Add(new ToolStripSeparator());
                var all = new ToolStripMenuItem($"Install all {missing.Count}") { Font = new Font(_menu.Font, FontStyle.Bold) };
                all.Click += (_, _) => Safe(() => Tools.InstallMany(missing));
                install.DropDownItems.Add(all);
            }
            tools.DropDownItems.Add(install);
        }
        _menu.Items.Add(tools);

        var win = new ToolStripMenuItem("Windows");
        foreach (var (title, target) in Tools.WindowsLinks)
            Add(win.DropDownItems, title, () => Tools.Launch(target));
        _menu.Items.Add(win);

        var awake = new ToolStripMenuItem("Keep awake") { Checked = _awake, ToolTipText = "Stop the PC and screen from sleeping until you turn this off" };
        awake.Click += (_, _) => SetAwake(!_awake);
        _menu.Items.Add(awake);
        _menu.Items.Add(new ToolStripSeparator());

        // Settings
        var set = new ToolStripMenuItem("Settings");
        var startup = new ToolStripMenuItem("Start with Windows") { Checked = IsAutostart() };
        startup.Click += (_, _) => Safe(() => SetAutostart(!IsAutostart()));
        set.DropDownItems.Add(startup);
        var notify = new ToolStripMenuItem("Notify when updates are found") { Checked = _s.NotifyOnUpdates };
        notify.Click += (_, _) => { _s.NotifyOnUpdates = !_s.NotifyOnUpdates; SettingsStore.Save(_s); };
        set.DropDownItems.Add(notify);

        var every = new ToolStripMenuItem("Check every");
        foreach (var h in new[] { 1, 3, 6, 12, 24 })
        {
            var it = new ToolStripMenuItem(h == 1 ? "1 hour" : $"{h} hours") { Checked = _s.CheckEveryHours == h };
            it.Click += (_, _) => { _s.CheckEveryHours = h; SettingsStore.Save(_s); };
            every.DropDownItems.Add(it);
        }
        set.DropDownItems.Add(every);

        var mgrs = new ToolStripMenuItem("Package managers");
        foreach (var p in _c.Providers)
        {
            if (p.IsInstalled)
            {
                var it = new ToolStripMenuItem(p.Name) { Checked = _s.IsEnabled(p.Name), ToolTipText = "Include in update checks" };
                it.Click += (_, _) => { _s.Managers[p.Name] = !_s.IsEnabled(p.Name); SettingsStore.Save(_s); };
                mgrs.DropDownItems.Add(it);
            }
            else
            {
                var (label, run) = p.Installer;
                Add(mgrs.DropDownItems, label, run);
            }
        }
        if (_c.Providers[0].IsInstalled)
        {
            mgrs.DropDownItems.Add(new ToolStripSeparator());
            Add(mgrs.DropDownItems, _c.Providers[0].Installer.Label, _c.Providers[0].Installer.Run);
        }
        set.DropDownItems.Add(mgrs);

        Add(set.DropDownItems, $"Clear ignored list ({_s.Ignored.Count})", () => { _s.Ignored.Clear(); SettingsStore.Save(_s); Refresh(); }, _s.Ignored.Count > 0);
        Add(set.DropDownItems, "Open settings folder", () => Tools.Launch(SettingsStore.Dir));
        _menu.Items.Add(set);

        Add(_menu.Items, "Exit", ExitApp);
    }

    static void Add(ToolStripItemCollection items, string text, Action onClick, bool enabled = true)
    {
        var it = new ToolStripMenuItem(text) { Enabled = enabled };
        it.Click += (_, _) => Safe(onClick);
        items.Add(it);
    }

    static void Safe(Action a)
    {
        try { a(); }
        catch (Exception ex) { MessageBox.Show(ex.Message, "TrayHub", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
    }

    // ---------------------------------------------------------------- toggles

    void SetAwake(bool on)
    {
        _awake = on;
        SetThreadExecutionState(on ? ES_CONTINUOUS | ES_SYSTEM_REQUIRED | ES_DISPLAY_REQUIRED : ES_CONTINUOUS);
        Refresh();
    }

    static bool IsAutostart()
    {
        using var k = Registry.CurrentUser.OpenSubKey(RunKey);
        return k?.GetValue(RunName) is string v && v.Contains(Environment.ProcessPath!, StringComparison.OrdinalIgnoreCase);
    }

    static void SetAutostart(bool on)
    {
        using var k = Registry.CurrentUser.CreateSubKey(RunKey);
        if (on) k.SetValue(RunName, $"\"{Environment.ProcessPath}\"");
        else k.DeleteValue(RunName, false);
    }

    void ExitApp()
    {
        _c.Cancel();
        SetThreadExecutionState(ES_CONTINUOUS);
        _timer.Stop();
        _tray.Visible = false;
        _tray.Dispose();
        _window?.Dispose();
        ExitThread();
    }
}
