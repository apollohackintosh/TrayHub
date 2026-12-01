using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace TrayHub;

/// Keeps the idle tray process cheap: Windows "efficiency mode" (EcoQoS + below-normal priority)
/// and returning unused memory to the OS after any burst of work.
static class Power
{
    [StructLayout(LayoutKind.Sequential)]
    struct PowerThrottlingState { public uint Version, ControlMask, StateMask; }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetProcessInformation(IntPtr process, int infoClass, ref PowerThrottlingState info, uint size);
    [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
    [DllImport("psapi.dll")] static extern bool EmptyWorkingSet(IntPtr process);

    const int ProcessPowerThrottling = 4;
    const uint ExecutionSpeed = 0x1;

    /// On: EcoQoS (runs on efficiency cores at low clocks) and below-normal priority.
    /// Off during upgrades so installers spawned by us aren't throttled (children inherit below-normal).
    public static void SetEfficient(bool on)
    {
        try
        {
            var s = new PowerThrottlingState { Version = 1, ControlMask = ExecutionSpeed, StateMask = on ? ExecutionSpeed : 0 };
            SetProcessInformation(GetCurrentProcess(), ProcessPowerThrottling, ref s, (uint)Marshal.SizeOf<PowerThrottlingState>());
            using var me = Process.GetCurrentProcess();
            me.PriorityClass = on ? ProcessPriorityClass.BelowNormal : ProcessPriorityClass.Normal;
        }
        catch { /* older Windows: ignore */ }
    }

    /// Full GC, compact, then hand the working set back to Windows.
    public static void Trim()
    {
        try
        {
            System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, true, true);
            GC.WaitForPendingFinalizers();
            EmptyWorkingSet(GetCurrentProcess());
        }
        catch { }
    }

    public static bool OnBattery => System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Offline;
}
