using System.Diagnostics;
using System.Runtime.InteropServices;

namespace SearchBrowser.Helpers;

public sealed record ProcessMetricsSnapshot(
    int Pid,
    long PrivateBytes,
    long PrivateWorkingSetBytes,
    long WorkingSetBytes,
    int HandleCount,
    int ThreadCount,
    double CpuMs);

/// <summary>
/// Samples accurate Windows private working set, commit bytes, handles, threads, and CPU time per PID.
/// </summary>
public static class ProcessMetricsHelper
{
    private const uint ProcessQueryInformation = 0x0400;
    private const uint ProcessVmRead = 0x0010;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint desiredAccess, bool inheritHandle, int processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("psapi.dll", SetLastError = true)]
    private static extern bool QueryWorkingSet(IntPtr hProcess, IntPtr pv, uint cb);

    public static long GetPrivateWorkingSetBytes(int pid)
    {
        IntPtr handle = OpenProcess(ProcessQueryInformation | ProcessVmRead, false, pid);
        if (handle == IntPtr.Zero)
            return 0;

        try
        {
            uint capacity = 4096;
            int ptrSize = IntPtr.Size;
            for (int attempt = 0; attempt < 6; attempt++)
            {
                uint bufferBytes = (uint)(ptrSize + capacity * ptrSize);
                IntPtr buffer = Marshal.AllocHGlobal((int)bufferBytes);
                try
                {
                    if (QueryWorkingSet(handle, buffer, bufferBytes))
                    {
                        long entryCount = Marshal.ReadIntPtr(buffer, 0).ToInt64();
                        long privatePages = 0;
                        // Bit 8 (0x100) in PSAPI_WORKING_SET_BLOCK marks Shared pages.
                        for (long i = 0; i < entryCount; i++)
                        {
                            long block = Marshal.ReadIntPtr(buffer, ptrSize + (int)(i * ptrSize)).ToInt64();
                            if ((block & 0x100L) == 0)
                                privatePages++;
                        }
                        return privatePages * Environment.SystemPageSize;
                    }

                    int err = Marshal.GetLastWin32Error();
                    if (err == 24 || err == 122)
                    {
                        long needed = Marshal.ReadIntPtr(buffer, 0).ToInt64();
                        capacity = (uint)Math.Max(capacity * 2, needed + 1024);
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

    public static ProcessMetricsSnapshot? SampleProcess(int pid)
    {
        try
        {
            using var proc = Process.GetProcessById(pid);
            if (proc.HasExited)
                return null;

            long privBytes = proc.PrivateMemorySize64;
            long privWs = GetPrivateWorkingSetBytes(pid);
            return new ProcessMetricsSnapshot(
                pid,
                privBytes,
                privWs > 0 ? privWs : privBytes,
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
