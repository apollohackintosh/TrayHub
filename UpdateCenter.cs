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

    /// One package operation at a time across every TrayHub process (tray app, test modes),
    /// so two winget runs never fight over the same installer.
    static readonly Semaphore Ops = new(1, 1, @"Local\TrayHub.PackageOps");

    async Task<IDisposable> LockAsync(CancellationToken ct)
    {
        if (!Ops.WaitOne(0))
        {
            BusyText = "Waiting for another TrayHub update to finish…"; Raise();
            while (!await Task.Run(() => Ops.WaitOne(1000))) ct.ThrowIfCancellationRequested();
        }
        return new Releaser();
    }

    sealed class Releaser : IDisposable { public void Dispose() => Ops.Release(); }

    public async Task CheckAsync()
    {
        if (Busy) return;
        Busy = true; BusyText = "Checking for updates…"; Raise();
        _cts = new CancellationTokenSource();
        try
        {
            using (await LockAsync(_cts.Token))
            {
                BusyText = "Checking for updates…"; Raise();
                await CheckCoreAsync(_cts.Token);
            }
        }
        catch (OperationCanceledException) { Emit("Check cancelled."); }
        finally { Busy = false; BusyText = ""; Raise(); }
    }

    async Task CheckCoreAsync(CancellationToken ct)
    {
        var active = Providers.Where(p => p.IsInstalled && _s.IsEnabled(p.Name)).ToList();
        var errors = new List<string>();
        var previous = Items;
        // A failed check keeps that manager's last known list instead of reporting "no updates".
        List<PendingUpdate> Keep(Provider p) => previous.Where(u => u.Manager == p.Name).ToList();
        var results = await Task.WhenAll(active.Select(async p =>
        {
            try { return await p.CheckAsync(ct); }
            catch (OperationCanceledException) { return Keep(p); }
            catch (Exception ex) { lock (errors) errors.Add($"{p.Name}: {ex.Message}"); return Keep(p); }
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
        // App Installer replaces winget itself, so it always goes last.
        var ordered = selected.OrderBy(u => u.Id.Equals(WingetProvider.AppInstallerId, StringComparison.OrdinalIgnoreCase)).ToList();
        var index = ordered.Select((u, i) => (u.Key, i)).ToDictionary(x => x.Key, x => x.i + 1);
        try
        {
            using var _ = await LockAsync(ct);
            foreach (var u in ordered) u.Status = "Queued";
            Raise();
            foreach (var group in ordered.GroupBy(u => u.Manager))
            {
                var provider = Providers.First(p => p.Name == group.Key);
                await provider.UpgradeAsync(group.ToList(),
                    u => Post(() =>
                    {
                        if (u.Status.StartsWith("Updating"))
                            BusyText = $"{u.Name} ({index[u.Key]}/{ordered.Count}): {u.Status.Replace("Updating… ", "").Replace("Updating…", "")}".TrimEnd(' ', ':');
                        Raise();
                    }),
                    Emit, ct);
            }
            static bool Ok(PendingUpdate u) => u.Status.StartsWith("Updated") || u.Status.StartsWith("Already");
            int good = ordered.Count(Ok);
            Emit($"Finished: {good} updated, {ordered.Count - good} not updated.");
            BusyText = "Re-checking…"; Raise();
            var kept = ordered.ToDictionary(u => u.Key, u => u.Status);
            await CheckCoreAsync(ct);
            foreach (var u in Items) if (kept.TryGetValue(u.Key, out var st)) u.Status = st;
        }
        catch (OperationCanceledException)
        {
            foreach (var u in ordered) if (u.Status is "Queued" || u.Status.StartsWith("Updating")) u.Status = "Stopped";
            Emit("Stopped.");
        }
        finally { Busy = false; BusyText = ""; Power.SetEfficient(true); Raise(); }
    }
}
