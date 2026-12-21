using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace MoonVeil.Core.Verify;

public static class Runlim
{
    private const int JobObjectExtendedLimitInformation = 9;
    private const uint JobObjectLimitJobMemory = 0x00000200;
    private const uint JobObjectLimitKillOnJobClose = 0x00002000;

    [StructLayout(LayoutKind.Sequential)]
    private struct IoCounters
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobBasicLimit
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public nuint MinimumWorkingSetSize;
        public nuint MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public nuint Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobExtendedLimit
    {
        public JobBasicLimit Basic;
        public IoCounters Io;
        public nuint ProcessMemoryLimit;
        public nuint JobMemoryLimit;
        public nuint PeakProcessMemoryUsed;
        public nuint PeakJobMemoryUsed;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobAccounting
    {
        public long TotalUserTime;
        public long TotalKernelTime;
        public long ThisPeriodTotalUserTime;
        public long ThisPeriodTotalKernelTime;
        public uint TotalPageFaultCount;
        public uint TotalProcesses;
        public uint ActiveProcesses;
        public uint TotalTerminatedProcesses;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateJobObjectW", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateJobObject(IntPtr attributes, string? name);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(IntPtr job, int infoClass, ref JobExtendedLimit info, uint length);

    [DllImport("kernel32.dll", EntryPoint = "QueryInformationJobObject", SetLastError = true)]
    private static extern bool QueryExtended(IntPtr job, int infoClass, out JobExtendedLimit info, int length, IntPtr bytesReturned);

    [DllImport("kernel32.dll", EntryPoint = "QueryInformationJobObject", SetLastError = true)]
    private static extern bool QueryAccounting(IntPtr job, int infoClass, out JobAccounting info, int length, IntPtr bytesReturned);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool TerminateJobObject(IntPtr job, uint exitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    public static int Run(string[] args, TextWriter? stdout = null)
    {
        stdout ??= Console.Out;
        var rest = new List<string>(args);
        int memMb = 1024;
        double timeout = 3600;
        while (rest.Count != 0 && rest[0] != "--")
        {
            if (rest[0] == "--mem" && rest.Count >= 2)
            {
                int.TryParse(rest[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out memMb);
                rest.RemoveRange(0, 2);
            }
            else if (rest[0] == "--timeout" && rest.Count >= 2)
            {
                double.TryParse(rest[1], NumberStyles.Float, CultureInfo.InvariantCulture, out timeout);
                rest.RemoveRange(0, 2);
            }
            else
            {
                Console.Error.WriteLine("usage: --mem MB --timeout S -- cmd ...");
                return 1;
            }
        }
        if (rest.Count < 2)
        {
            Console.Error.WriteLine("no command");
            return 1;
        }
        IntPtr job = CreateJobObject(IntPtr.Zero, null);
        if (job == IntPtr.Zero) throw new Exception("CreateJobObject failed: " + Marshal.GetLastWin32Error());
        var info = new JobExtendedLimit
        {
            Basic = new JobBasicLimit { LimitFlags = JobObjectLimitJobMemory | JobObjectLimitKillOnJobClose },
            JobMemoryLimit = (nuint)(memMb * 1024L * 1024L)
        };
        if (!SetInformationJobObject(job, JobObjectExtendedLimitInformation, ref info, (uint)Marshal.SizeOf<JobExtendedLimit>()))
            throw new Exception("SetInformationJobObject failed: " + Marshal.GetLastWin32Error());
        if (!AssignProcessToJobObject(job, GetCurrentProcess()))
            throw new Exception("AssignProcessToJobObject failed: " + Marshal.GetLastWin32Error());
        var psi = new ProcessStartInfo(rest[1]) { UseShellExecute = false };
        for (int i = 2; i < rest.Count; i++) psi.ArgumentList.Add(rest[i]);
        using var p = new Process { StartInfo = psi };
        var sw = Stopwatch.StartNew();
        p.Start();
        bool timedOut = !p.WaitForExit((int)Math.Ceiling(timeout * 1000));
        if (timedOut)
        {
            stdout.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "[runlim] timeout after {0:0}s: process tree terminated", sw.Elapsed.TotalSeconds));
            stdout.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "[runlim] peak memory {0:0} MB (limit {1} MB)", Peak(job) / 1048576.0, memMb));
            stdout.Flush();
            TerminateJobObject(job, 124);
            p.WaitForExit(2000);
            CloseHandle(job);
            return 124;
        }
        int rc = p.ExitCode;
        stdout.WriteLine(string.Format(CultureInfo.InvariantCulture,
            "[runlim] exit {0} in {1:0}s (cpu {2:0.0}s), peak memory {3:0} MB (limit {4} MB)",
            rc, sw.Elapsed.TotalSeconds, CpuSeconds(job), Peak(job) / 1048576.0, memMb));
        stdout.Flush();
        CloseHandle(job);
        return rc;
    }

    private static double CpuSeconds(IntPtr job)
    {
        QueryAccounting(job, 1, out JobAccounting info, Marshal.SizeOf<JobAccounting>(), IntPtr.Zero);
        return (info.TotalUserTime + info.TotalKernelTime) / 1e7;
    }

    private static nuint Peak(IntPtr job)
    {
        QueryExtended(job, JobObjectExtendedLimitInformation, out JobExtendedLimit info,
            Marshal.SizeOf<JobExtendedLimit>(), IntPtr.Zero);
        return info.PeakJobMemoryUsed;
    }
}
