using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace TrayHub;

sealed class UpdatesWindow : Form
{
    readonly UpdateCenter _c;
    readonly Settings _s;
    readonly Label _header = new() { AutoSize = true, Font = new Font("Segoe UI Semibold", 12f), Padding = new Padding(0, 2, 0, 6) };
    readonly Label _sub = new() { AutoSize = true, ForeColor = SystemColors.GrayText, Padding = new Padding(0, 0, 0, 6) };
    readonly ListView _list = new()
    {
        Dock = DockStyle.Fill, View = View.Details, CheckBoxes = true, FullRowSelect = true,
        GridLines = false, HideSelection = false, ShowItemToolTips = true,
    };
    readonly TextBox _log = new()
    {
        Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
        Font = new Font("Cascadia Mono", 8.5f), WordWrap = false, BackColor = SystemColors.Window,
    };
    readonly Button _check = Btn("Check now"), _updSel = Btn("Update selected"), _updAll = Btn("Update all"),
        _ignore = Btn("Ignore selected"), _cancel = Btn("Stop");
    readonly CheckBox _all = new() { Text = "Select all", AutoSize = true, Checked = true, Margin = new Padding(3, 9, 12, 3) };
    readonly HashSet<string> _unchecked = new();
    bool _filling;

    static Button Btn(string t) => new() { Text = t, AutoSize = true, Padding = new Padding(8, 2, 8, 2), Margin = new Padding(0, 3, 8, 3) };

    public UpdatesWindow(UpdateCenter c, Settings s, Icon icon)
    {
        _c = c; _s = s;
        Text = "TrayHub – Updates";
        Icon = icon;
        Font = new Font("Segoe UI", 9f);
        AutoScaleDimensions = new SizeF(96f, 96f);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(880, 580);
        MinimumSize = new Size(600, 400);
        StartPosition = FormStartPosition.CenterScreen;

        _list.Columns.Add("Name", 260);
        _list.Columns.Add("Source", 80);
        _list.Columns.Add("Installed", 115);
        _list.Columns.Add("Available", 115);
        _list.Columns.Add("Status", 230);
        _list.ItemChecked += (_, e) =>
        {
            if (_filling || e.Item.Tag is not PendingUpdate u) return;
            if (e.Item.Checked) _unchecked.Remove(u.Key); else _unchecked.Add(u.Key);
            UpdateButtons();
        };
        _all.CheckedChanged += (_, _) =>
        {
            if (_filling) return;
            _filling = true;
            foreach (ListViewItem it in _list.Items)
            {
                it.Checked = _all.Checked;
                if (it.Tag is PendingUpdate u) { if (_all.Checked) _unchecked.Remove(u.Key); else _unchecked.Add(u.Key); }
            }
            _filling = false;
            UpdateButtons();
        };

        _check.Click += async (_, _) => await _c.CheckAsync();
        _updSel.Click += async (_, _) => await _c.UpgradeAsync(Selected());
        _updAll.Click += async (_, _) => await _c.UpgradeAsync(_c.Visible.ToList());
        _ignore.Click += (_, _) =>
        {
            var sel = _list.SelectedItems.Cast<ListViewItem>().Select(i => i.Tag).OfType<PendingUpdate>().ToList();
            if (sel.Count == 0) sel = Selected();
            if (sel.Count == 0) return;
            if (MessageBox.Show(this, $"Hide {sel.Count} update(s) from future checks?\n\n" + string.Join("\n", sel.Take(12).Select(u => "• " + u.Name)) +
                    "\n\nYou can undo this from the tray menu (Settings → Clear ignored list).",
                    "Ignore updates", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
            foreach (var u in sel) if (!_s.Ignored.Contains(u.Key)) _s.Ignored.Add(u.Key);
            SettingsStore.Save(_s);
            Fill();
        };
        _cancel.Click += (_, _) => _c.Cancel();

        var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true, Padding = new Padding(0, 4, 0, 4) };
        buttons.Controls.AddRange(new Control[] { _all, _check, _updSel, _updAll, _ignore, _cancel });

        var logLabel = new Label { Text = "Activity", AutoSize = true, ForeColor = SystemColors.GrayText, Padding = new Padding(0, 6, 0, 2) };
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, Padding = new Padding(12) };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 70));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 30));
        var top = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = new Padding(0) };
        top.Controls.Add(_header);
        top.Controls.Add(_sub);
        root.Controls.Add(top, 0, 0);
        root.Controls.Add(_list, 0, 1);
        root.Controls.Add(buttons, 0, 2);
        root.Controls.Add(logLabel, 0, 3);
        root.Controls.Add(_log, 0, 4);
        Controls.Add(root);

        _c.Changed += OnChanged;
        _c.Log += AppendLog;
        if (_c.History.Count > 0) _log.Text = string.Join(Environment.NewLine, _c.History) + Environment.NewLine;
        Fill();
    }

    List<PendingUpdate> Selected() =>
        _list.Items.Cast<ListViewItem>().Where(i => i.Checked).Select(i => i.Tag).OfType<PendingUpdate>().ToList();

    void OnChanged() { if (!IsDisposed) Fill(); }

    void AppendLog(string line)
    {
        if (IsDisposed) return;
        if (_log.TextLength > 200_000) _log.Text = _log.Text[^100_000..];
        _log.AppendText(line + Environment.NewLine);
    }

    void Fill()
    {
        _filling = true;
        _list.BeginUpdate();
        _list.Items.Clear();
        foreach (var u in _c.Visible)
        {
            var it = new ListViewItem(u.Name) { Tag = u, Checked = !_unchecked.Contains(u.Key), ToolTipText = u.Id };
            it.SubItems.Add(u.Manager);
            it.SubItems.Add(u.Current);
            it.SubItems.Add(u.Available);
            it.SubItems.Add(u.Status.Length > 0 ? u.Status : u.ExplicitOnly ? "Skipped by winget --all" : "");
            if (u.Status.StartsWith("Failed") || u.Status.StartsWith("Cancelled") || u.Status == "Stopped") it.ForeColor = Color.Firebrick;
            else if (u.Status.StartsWith("Updat")) it.ForeColor = Color.FromArgb(0, 102, 180);
            _list.Items.Add(it);
        }
        _list.EndUpdate();
        _filling = false;

        int n = _c.Count;
        var last = _s.LastCheck is DateTime d ? $"last checked {d:ddd HH:mm}" : "not checked yet";
        var managers = string.Join(" · ", _c.Providers.Select(p => p.Name + (p.IsInstalled ? (_s.IsEnabled(p.Name) ? "" : " (off)") : " (not installed)")));
        _header.Text = _c.Busy ? _c.BusyText
            : n == 0 ? $"Everything is up to date  —  {last}"
            : $"{n} update{(n == 1 ? "" : "s")} available  —  {last}";
        if (_c.Errors.Count > 0 && !_c.Busy) _header.Text += $"  ({_c.Errors.Count} check error{(_c.Errors.Count == 1 ? "" : "s")}, see Activity)";
        _sub.Text = "Sources: " + managers;
        UpdateButtons();
    }

    void UpdateButtons()
    {
        bool busy = _c.Busy;
        int sel = _list.CheckedItems.Count;
        _check.Enabled = !busy;
        _updSel.Enabled = !busy && sel > 0;
        _updSel.Text = sel > 0 ? $"Update selected ({sel})" : "Update selected";
        _updAll.Enabled = !busy && _list.Items.Count > 0;
        _ignore.Enabled = !busy && _list.Items.Count > 0;
        _all.Enabled = !busy;
        _cancel.Visible = busy;
        UseWaitCursor = false;
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        // ListView column widths are not auto-scaled.
        float k = DeviceDpi / 96f;
        foreach (ColumnHeader col in _list.Columns) col.Width = (int)(col.Width * k);
        if (ClientSize.Width < 880 * k * 0.9f)
        {
            MinimumSize = new Size((int)(600 * k), (int)(400 * k));
            ClientSize = new Size((int)(880 * k), (int)(580 * k));
            var wa = Screen.FromControl(this).WorkingArea;
            if (StartPosition == FormStartPosition.CenterScreen)
                Location = new Point(wa.Left + (wa.Width - Width) / 2, wa.Top + (wa.Height - Height) / 2);
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        // Closed windows are disposed (not hidden) so an idle TrayHub holds no window memory.
        _c.Changed -= OnChanged;
        _c.Log -= AppendLog;
        base.OnFormClosing(e);
    }

    public void ShowAndFocus()
    {
        if (!Visible) Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
        BringToFront();
    }
}
