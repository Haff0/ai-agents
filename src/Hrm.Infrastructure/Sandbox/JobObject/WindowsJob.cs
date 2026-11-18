using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace Hrm.Infrastructure.Sandbox.JobObject;

/// <summary>Số liệu đọc từ Job Object sau/ trong khi chạy.</summary>
public sealed record WindowsJobStats(
    int ActiveProcesses,
    int TotalProcesses,
    int TerminatedProcesses,
    long PeakJobMemoryBytes
);

/// <summary>
/// Bọc Windows Job Object: giới hạn RAM (commit) toàn job, số process hoạt động, CPU (hard cap),
/// chặn UI, và <c>KILL_ON_JOB_CLOSE</c> — đóng handle (kể cả khi Worker sập) diệt cả cây process.
/// Child process không thể "thoát" job vì không đặt cờ BREAKAWAY.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsJob : IDisposable
{
    private const uint JobObjectLimitActiveProcess = 0x00000008;
    private const uint JobObjectLimitDieOnUnhandledException = 0x00000400;
    private const uint JobObjectLimitJobMemory = 0x00000200;
    private const uint JobObjectLimitKillOnJobClose = 0x00002000;

    private const int JobObjectBasicAccountingInformation = 1;
    private const int JobObjectBasicUiRestrictions = 4;
    private const int JobObjectBasicProcessIdList = 3;
    private const int JobObjectExtendedLimitInformation = 9;
    private const int JobObjectCpuRateControlInformation = 15;

    private const uint CpuRateControlEnable = 0x1;
    private const uint CpuRateControlHardCap = 0x4;

    private const uint UiLimitAll = 0xFF;

    private readonly SafeJobHandle _handle;
    private bool _disposed;

    public WindowsJob()
    {
        _handle = CreateJobObject(IntPtr.Zero, null);
        if (_handle.IsInvalid)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateJobObject failed");
        }
    }

    /// <summary>Số process hoạt động tối đa đã cấu hình (0 nếu chưa).</summary>
    public int ActiveProcessLimit { get; private set; }

    public long JobMemoryLimitBytes { get; private set; }

    public void Configure(int memoryMb, int maxProcesses, double cpu)
    {
        var extended = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
        extended.BasicLimitInformation.LimitFlags =
            JobObjectLimitActiveProcess
            | JobObjectLimitKillOnJobClose
            | JobObjectLimitDieOnUnhandledException;
        extended.BasicLimitInformation.ActiveProcessLimit = (uint)Math.Max(1, maxProcesses);
        ActiveProcessLimit = Math.Max(1, maxProcesses);

        if (memoryMb > 0)
        {
            extended.BasicLimitInformation.LimitFlags |= JobObjectLimitJobMemory;
            JobMemoryLimitBytes = memoryMb * 1024L * 1024L;
            extended.JobMemoryLimit = (UIntPtr)(ulong)JobMemoryLimitBytes;
        }

        SetInfo(JobObjectExtendedLimitInformation, extended, "giới hạn RAM/process");

        var ui = new JOBOBJECT_BASIC_UI_RESTRICTIONS { UIRestrictionsClass = UiLimitAll };
        SetInfo(JobObjectBasicUiRestrictions, ui, "giới hạn UI");

        var logical = Environment.ProcessorCount;
        if (cpu > 0 && cpu < logical)
        {
            var rate = (uint)Math.Clamp(Math.Round(cpu / logical * 10000), 1, 10000);
            var cpuInfo = new JOBOBJECT_CPU_RATE_CONTROL_INFORMATION
            {
                ControlFlags = CpuRateControlEnable | CpuRateControlHardCap,
                CpuRate = rate,
            };
            SetInfo(JobObjectCpuRateControlInformation, cpuInfo, "giới hạn CPU");
        }
    }

    /// <summary>Đưa process vào job. Thất bại ⇒ Win32Exception (ví dụ đã vượt ActiveProcessLimit).</summary>
    public void Assign(Process process)
    {
        ArgumentNullException.ThrowIfNull(process);
        if (!AssignProcessToJobObject(_handle, process.Handle))
        {
            throw new Win32Exception(
                Marshal.GetLastWin32Error(),
                $"AssignProcessToJobObject failed for pid {process.Id}"
            );
        }
    }

    /// <summary>Diệt mọi process còn trong job ngay lập tức.</summary>
    public void Terminate(uint exitCode = 1)
    {
        if (!_disposed)
        {
            TerminateJobObject(_handle, exitCode);
        }
    }

    public WindowsJobStats Stats()
    {
        var accounting = new JOBOBJECT_BASIC_ACCOUNTING_INFORMATION();
        Query(JobObjectBasicAccountingInformation, ref accounting);

        var extended = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
        Query(JobObjectExtendedLimitInformation, ref extended);

        return new WindowsJobStats(
            (int)accounting.ActiveProcesses,
            (int)accounting.TotalProcesses,
            (int)accounting.TotalTerminatedProcesses,
            (long)(ulong)extended.PeakJobMemoryUsed
        );
    }

    /// <summary>PID của mọi process đang ở trong job (kể cả cháu).</summary>
    public IReadOnlyList<int> ProcessIds()
    {
        const int capacity = 1024;
        var size = 8 + IntPtr.Size * capacity;
        var buffer = Marshal.AllocHGlobal(size);
        try
        {
            if (
                !QueryInformationJobObject(
                    _handle,
                    JobObjectBasicProcessIdList,
                    buffer,
                    (uint)size,
                    out _
                )
            )
            {
                throw new Win32Exception(
                    Marshal.GetLastWin32Error(),
                    "QueryInformationJobObject(process list) failed"
                );
            }

            var inList = Marshal.ReadInt32(buffer, 4);
            var ids = new List<int>(inList);
            for (var i = 0; i < inList; i++)
            {
                ids.Add((int)Marshal.ReadIntPtr(buffer, 8 + (i * IntPtr.Size)));
            }

            return ids;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _handle.Dispose(); // KILL_ON_JOB_CLOSE: diệt mọi process còn lại
    }

    private void SetInfo<T>(int infoClass, T value, string what)
        where T : struct
    {
        var size = Marshal.SizeOf<T>();
        var buffer = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(value, buffer, fDeleteOld: false);
            if (!SetInformationJobObject(_handle, infoClass, buffer, (uint)size))
            {
                throw new Win32Exception(
                    Marshal.GetLastWin32Error(),
                    $"SetInformationJobObject({what}) failed"
                );
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private void Query<T>(int infoClass, ref T value)
        where T : struct
    {
        var size = Marshal.SizeOf<T>();
        var buffer = Marshal.AllocHGlobal(size);
        try
        {
            if (!QueryInformationJobObject(_handle, infoClass, buffer, (uint)size, out _))
            {
                throw new Win32Exception(
                    Marshal.GetLastWin32Error(),
                    "QueryInformationJobObject failed"
                );
            }

            value = Marshal.PtrToStructure<T>(buffer);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private sealed class SafeJobHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public SafeJobHandle()
            : base(ownsHandle: true) { }

        protected override bool ReleaseHandle() => CloseHandle(handle);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize;
        public UIntPtr MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IO_COUNTERS
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
        public IO_COUNTERS IoInfo;
        public UIntPtr ProcessMemoryLimit;
        public UIntPtr JobMemoryLimit;
        public UIntPtr PeakProcessMemoryUsed;
        public UIntPtr PeakJobMemoryUsed;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_BASIC_UI_RESTRICTIONS
    {
        public uint UIRestrictionsClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_CPU_RATE_CONTROL_INFORMATION
    {
        public uint ControlFlags;
        public uint CpuRate;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_BASIC_ACCOUNTING_INFORMATION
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

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeJobHandle CreateJobObject(IntPtr attributes, string? name);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetInformationJobObject(
        SafeJobHandle job,
        int infoClass,
        IntPtr info,
        uint size
    );

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryInformationJobObject(
        SafeJobHandle job,
        int infoClass,
        IntPtr info,
        uint size,
        out uint returned
    );

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AssignProcessToJobObject(SafeJobHandle job, IntPtr process);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TerminateJobObject(SafeJobHandle job, uint exitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);
}
