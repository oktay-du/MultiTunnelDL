using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace MultiTunnelDL.Core;

internal static class ManagedHelperProcess
{
    private const int ExtendedLimits = 9;
    private const uint KillOnJobClose = 0x2000;
    private static readonly Lazy<SafeFileHandle> Job = new(CreateJob);

    internal static Process Start(ProcessStartInfo info, string failure)
    {
        OfflineTestGuard.RequireLive();
        return Start(info, failure, Job.Value);
    }

    internal static Process Start(ProcessStartInfo info, string failure, SafeFileHandle job)
    {
        // Open the non-inheritable job handle before starting any owned helpers.
        OfflineTestGuard.RequireLive();
        foreach (var key in info.Environment.Keys.Where(key => key.EndsWith("_PROXY", StringComparison.OrdinalIgnoreCase)).ToArray())
            info.Environment.Remove(key);
        OfflineTestGuard.RequireLive();
        var process = Process.Start(info) ?? throw new IOException(failure);
        try
        {
            if (!AssignProcessToJobObject(job, process.SafeHandle))
            {
                var error = new Win32Exception(Marshal.GetLastWin32Error());
                if (!process.HasExited)
                    throw new IOException(I18n.Diagnostic("The utility program could not be tied to the lifetime of MultiTunnelDL.", "01633578408a"), error);
            }
            return process;
        }
        catch
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            finally { process.Dispose(); }
            throw;
        }
    }

    internal static SafeFileHandle CreateJob()
    {
        var job = CreateJobObject(IntPtr.Zero, null);
        if (job.IsInvalid)
        {
            var error = new Win32Exception(Marshal.GetLastWin32Error());
            job.Dispose();
            throw new IOException(I18n.Diagnostic("Windows Process Protection could not be set up.", "560445bf8ab9"), error);
        }
        var limits = new ExtendedLimitInformation { Basic = new BasicLimitInformation { Flags = KillOnJobClose } };
        if (SetInformationJobObject(job, ExtendedLimits, ref limits, (uint)Marshal.SizeOf<ExtendedLimitInformation>()))
            return job;
        var failure = new Win32Exception(Marshal.GetLastWin32Error());
        job.Dispose();
        throw new IOException(I18n.Diagnostic("Windows Process Protection could not be activated.", "2c336e5d3e31"), failure);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicLimitInformation
    {
        public long PerProcessUserTime, PerJobUserTime;
        public uint Flags;
        public nuint MinimumWorkingSet, MaximumWorkingSet;
        public uint ActiveProcessLimit;
        public nuint Affinity;
        public uint PriorityClass, SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedLimitInformation
    {
        public BasicLimitInformation Basic;
        public ulong ReadOperations, WriteOperations, OtherOperations, ReadBytes, WriteBytes, OtherBytes;
        public nuint ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateJobObject(IntPtr attributes, string? name);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetInformationJobObject(SafeFileHandle job, int type, ref ExtendedLimitInformation info, uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AssignProcessToJobObject(SafeFileHandle job, SafeProcessHandle process);
}
