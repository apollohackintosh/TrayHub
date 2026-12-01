using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace TrayHub;

/// Holds the current list of pending updates and runs checks/upgrades.
/// Call its methods from the UI thread; events are raised on the UI thread.
sealed class UpdateCenter
{
    readonly Settings _s;
    readonly SynchronizationContext? _ui;
    CancellationTokenSource? _cts;

    public IReadOnlyList<Provider> Providers { get; } = Provider.All();
    public List<PendingUpdate> Items { get; private set; } = new();
    public List<string> Errors { get; } = new();
    public bool Busy { get; private set; }
    public string BusyText { get; private set; } = "";

    /// Recent activity lines, so the window can be disposed on close and rebuilt later.
    public List<string> History { get; } = new();
    public event Action? Changed;
    public event Action<string>? Log;

    public UpdateCenter(Settings s, SynchronizationContext? ui) { _s = s; _ui = ui; }

    public IEnumerable<PendingUpdate> Visible => Items.Where(i => !_s.Ignored.Contains(i.Key));
    public int Count => Visible.Count();

    void Post(Action a) { if (_ui == null) a(); else _ui.Post(_ => a(), null); }
    void Emit(string line) => Post(() =>
    {
        var l = $"[{DateTime.Now:HH:mm:ss}] {line}";
        History.Add(l);
        if (History.Count > 300) History.RemoveRange(0, 100);
        Log?.Invoke(l);
    });
    void Raise() => Changed?.Invoke();

    public void Cancel() => _cts?.Cancel();

    public async Task CheckAsync()
    {
        if (Busy) return;
        Busy = true; BusyText = "Checking for updates…"; Raise();
        _cts = new CancellationTokenSource();
        try { await CheckCoreAsync(_cts.Token); }
        finally { Busy = false; BusyText = ""; Raise(); }
    }

    async Task CheckCoreAsync(CancellationToken ct)
    {
        var active = Providers.Where(p => p.IsInstalled && _s.IsEnabled(p.Name)).ToList();
        var errors = new List<string>();
        var results = await Task.WhenAll(active.Select(async p =>
        {
            try { return await p.CheckAsync(ct); }
            catch (OperationCanceledException) { return new List<PendingUpdate>(); }
            catch (Exception ex) { lock (errors) errors.Add($"{p.Name}: {ex.Message}"); return new List<PendingUpdate>(); }
        }));
        Errors.Clear(); Errors.AddRange(errors);
        foreach (var e in errors) Emit("Check error – " + e);
        Items = results.SelectMany(r => r).OrderBy(u => u.Manager).ThenBy(u => u.Name, StringComparer.OrdinalIgnoreCase).ToList();
        _s.LastCheck = DateTime.Now;
        SettingsStore.Save(_s);
        Emit($"Checked {string.Join(", ", active.Select(p => p.Name))}: {Count} update(s) available.");
    }

    public async Task UpgradeAsync(IList<PendingUpdate> selected)
    {
        if (Busy || selected.Count == 0) return;
        Busy = true; Raise();
        Power.SetEfficient(false); // installers inherit our priority; don't slow them down
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        int done = 0;
        try
        {
            foreach (var group in selected.GroupBy(u => u.Manager))
            {
                var provider = Providers.First(p => p.Name == group.Key);
                await provider.UpgradeAsync(group.ToList(),
                    u => Post(() => { if (u.Status.StartsWith("Updating")) BusyText = $"Updating {u.Name} ({++done}/{selected.Count})…"; Raise(); }),
                    Emit, ct);
            }
            var failed = selected.Where(u => !u.Status.StartsWith("Updated")).ToList();
            Emit($"Finished: {selected.Count - failed.Count} updated, {failed.Count} not updated.");
            BusyText = "Re-checking…"; Raise();
            var kept = selected.ToDictionary(u => u.Key, u => u.Status);
            await CheckCoreAsync(ct);
            foreach (var u in Items) if (kept.TryGetValue(u.Key, out var st) && !st.StartsWith("Updated")) u.Status = st;
        }
        catch (OperationCanceledException) { Emit("Cancelled."); }
        finally { Busy = false; BusyText = ""; Power.SetEfficient(true); Raise(); }
    }
}
