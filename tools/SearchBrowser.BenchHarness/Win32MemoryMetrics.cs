using System.Diagnostics;
using System.Runtime.InteropServices;

namespace SearchBrowser.BenchHarness;

internal sealed record ProcessSample(
    int Pid,
    string Kind,
    long PrivateBytes,
    long PrivateWorkingSetBytes,
    long WorkingSetBytes,
    int HandleCount,
    int ThreadCount,
    double CpuMs);

internal sealed record MemorySnapshot(
    string Label,
    DateTimeOffset TimestampUtc,
    int OpenTabCount,
    int InitializedWebViewCount,
    int SleepingTabCount,
    long HostManagedHeapBytes,
    int ProcessCount,
    long TotalPrivateBytes,
    long TotalPrivateWorkingSetBytes,
    long TotalWorkingSetBytes,
    long GpuPrivateBytes,
    long GpuWorkingSetBytes,
    int TotalHandles,
    int TotalThreads,
    double TotalCpuMs,
    int LiveWeakTabs,
    int LiveWeakPanes,
    IReadOnlyList<ProcessSample> Processes);

internal static class Win32MemoryMetrics
{
    private const uint ProcessQueryInformation = 0x0400;
    private const uint ProcessVmRead = 0x0010;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint desiredAccess, bool inheritHandle, int processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("psapi.dll", SetLastError = true)]
    private static extern bool QueryWorkingSet(IntPtr hProcess, IntPtr pv, uint cb);

    public static unsafe long GetPrivateWorkingSetBytes(int pid)
    {
        IntPtr handle = OpenProcess(ProcessQueryInformation | ProcessVmRead, false, pid);
        if (handle == IntPtr.Zero)
            return 0;

        try
        {
            uint capacity = 4096;
            for (int attempt = 0; attempt < 6; attempt++)
            {
                uint bufferBytes = (uint)(sizeof(nuint) + capacity * sizeof(nuint));
                IntPtr buffer = Marshal.AllocHGlobal((int)bufferBytes);
                try
                {
                    if (QueryWorkingSet(handle, buffer, bufferBytes))
                    {
                        nuint entryCount = *(nuint*)buffer;
                        nuint* entries = (nuint*)((byte*)buffer + sizeof(nuint));
                        long privatePages = 0;
                        // Bit 8 (0x100) in PSAPI_WORKING_SET_BLOCK indicates Shared page.
                        for (nuint i = 0; i < entryCount; i++)
                        {
                            if ((entries[i] & 0x100u) == 0)
                                privatePages++;
                        }
                        return privatePages * Environment.SystemPageSize;
                    }

                    int err = Marshal.GetLastWin32Error();
                    if (err == 24 || err == 122) // ERROR_BAD_LENGTH / ERROR_INSUFFICIENT_BUFFER
                    {
                        nuint needed = *(nuint*)buffer;
                        capacity = (uint)Math.Max(capacity * 2, (long)needed + 1024);
                        continue;
                    }
                    return 0;
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                }
            }
            return 0;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    public static ProcessSample? SampleProcess(int pid, string kind)
    {
        try
        {
            using var proc = Process.GetProcessById(pid);
            if (proc.HasExited)
                return null;

            long privWs = GetPrivateWorkingSetBytes(pid);
            return new ProcessSample(
                pid,
                kind,
                proc.PrivateMemorySize64,
                privWs > 0 ? privWs : proc.PrivateMemorySize64,
                proc.WorkingSet64,
                proc.HandleCount,
                proc.Threads.Count,
                proc.TotalProcessorTime.TotalMilliseconds);
        }
        catch
        {
            return null;
        }
    }
}
