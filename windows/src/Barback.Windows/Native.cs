using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;
namespace Barback.Windows;

public sealed class KernelHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    public KernelHandle() : base(true) { }
    public KernelHandle(nint value, bool owns = true) : base(owns) => SetHandle(value);
    protected override bool ReleaseHandle() => Native.CloseHandle(handle);
}
public static class Native
{
    public const uint Suspended = 4, NewConsole = 0x10, NewGroup = 0x200, NoWindow = 0x08000000;
    private const uint ExtendedStartup = 0x80000, UnicodeEnvironment = 0x400;
    [StructLayout(LayoutKind.Sequential)] public struct SecurityAttributes { public int Length; public nint Descriptor; public int Inherit; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct StartupInfo
    {
        public int Size; public nint Reserved, Desktop, Title; public uint X, Y, XSize, YSize, XChars, YChars, Fill, Flags; public ushort Show, ReservedSize; public nint ReservedBytes, Input, Output, Error;
    }
    [StructLayout(LayoutKind.Sequential)] public struct StartupInfoEx { public StartupInfo Info; public nint Attributes; }
    [StructLayout(LayoutKind.Sequential)] public struct ProcessInfo { public nint Process, Thread; public uint Pid, Tid; }
    [StructLayout(LayoutKind.Sequential)] public struct BasicLimits { public long ProcessTime, JobTime; public uint Flags; public nuint MinWorkingSet, MaxWorkingSet; public uint ActiveLimit; public nuint Affinity; public uint Priority, Scheduling; }
    [StructLayout(LayoutKind.Sequential)] public struct IoCounters { public ulong ReadOperations, WriteOperations, OtherOperations, ReadBytes, WriteBytes, OtherBytes; }
    [StructLayout(LayoutKind.Sequential)] public struct ExtendedLimits { public BasicLimits Basic; public IoCounters Io; public nuint ProcessMemory, JobMemory, PeakProcessMemory, PeakJobMemory; }
    [StructLayout(LayoutKind.Sequential)] public struct Accounting { public long User, Kernel, PeriodUser, PeriodKernel; public uint Faults, TotalProcesses, ActiveProcesses, TerminatedProcesses; }
    [DllImport("kernel32.dll", SetLastError = true)][return: MarshalAs(UnmanagedType.Bool)] public static extern bool CloseHandle(nint handle);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] public static extern KernelHandle CreateJobObjectW(nint attributes, string? name);
    [DllImport("kernel32.dll", SetLastError = true)][return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetInformationJobObject(KernelHandle job, int infoClass, ref ExtendedLimits info, int size);
    [DllImport("kernel32.dll", SetLastError = true)][return: MarshalAs(UnmanagedType.Bool)] private static extern bool QueryInformationJobObject(KernelHandle job, int infoClass, out Accounting info, int size, nint returnLength);
    [DllImport("kernel32.dll", SetLastError = true)][return: MarshalAs(UnmanagedType.Bool)] public static extern bool TerminateJobObject(KernelHandle job, uint code);
    [DllImport("kernel32.dll", SetLastError = true)][return: MarshalAs(UnmanagedType.Bool)] private static extern bool InitializeProcThreadAttributeList(nint list, int count, uint flags, ref nuint size);
    [DllImport("kernel32.dll", SetLastError = true)][return: MarshalAs(UnmanagedType.Bool)] private static extern bool UpdateProcThreadAttribute(nint list, uint flags, nuint attribute, nint value, nuint size, nint previous, nint returned);
    [DllImport("kernel32.dll")] private static extern void DeleteProcThreadAttributeList(nint list);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)][return: MarshalAs(UnmanagedType.Bool)] private static extern bool CreateProcessW(string application, StringBuilder command, nint processAttributes, nint threadAttributes, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint flags, nint environment, string directory, ref StartupInfoEx startup, out ProcessInfo process);
    [DllImport("kernel32.dll", SetLastError = true)] public static extern uint ResumeThread(KernelHandle thread);
    [DllImport("kernel32.dll", SetLastError = true)] public static extern uint WaitForSingleObject(KernelHandle handle, uint ms);
    [DllImport("kernel32.dll", SetLastError = true)][return: MarshalAs(UnmanagedType.Bool)] public static extern bool GetExitCodeProcess(KernelHandle process, out uint code);
    [DllImport("kernel32.dll", SetLastError = true)][return: MarshalAs(UnmanagedType.Bool)] public static extern bool GetProcessTimes(KernelHandle process, out long creation, out long exit, out long kernel, out long user);
    [DllImport("kernel32.dll", SetLastError = true)] public static extern KernelHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int pid);
    [DllImport("kernel32.dll", SetLastError = true)][return: MarshalAs(UnmanagedType.Bool)] public static extern bool SetHandleInformation(nint handle, uint mask, uint flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, ref SecurityAttributes attributes, uint creation, uint flags, nint template);
    [DllImport("kernel32.dll")] public static extern nint GetStdHandle(int id);
    [DllImport("kernel32.dll", SetLastError = true)][return: MarshalAs(UnmanagedType.Bool)] public static extern bool SetConsoleOutputCP(uint codePage);
    [DllImport("kernel32.dll", SetLastError = true)][return: MarshalAs(UnmanagedType.Bool)] public static extern bool SetConsoleCP(uint codePage);
    [DllImport("kernel32.dll")] public static extern uint GetACP();
    /// <summary>Returns the Windows system ANSI code page (e.g. 936 on Simplified Chinese Windows), or 0 on non-Windows.</summary>
    public static int SystemAnsiCodePage() => OperatingSystem.IsWindows() ? (int)GetACP() : 0;
    [DllImport("kernel32.dll", SetLastError = true)][return: MarshalAs(UnmanagedType.Bool)] public static extern bool GenerateConsoleCtrlEvent(uint type, uint group);
    public delegate bool ConsoleCtrlHandler(uint ctrlType);
    [DllImport("kernel32.dll", SetLastError = true)][return: MarshalAs(UnmanagedType.Bool)] public static extern bool SetConsoleCtrlHandler(ConsoleCtrlHandler? handler, [MarshalAs(UnmanagedType.Bool)] bool add);
    [DllImport("kernel32.dll", SetLastError = true)][return: MarshalAs(UnmanagedType.Bool)] public static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint pid);
    [DllImport("kernel32.dll", SetLastError = true)][return: MarshalAs(UnmanagedType.Bool)] public static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint pid);
    [DllImport("kernel32.dll")][return: MarshalAs(UnmanagedType.Bool)] public static extern bool QueryUnbiasedInterruptTime(out ulong value);
    [DllImport("kernel32.dll")] public static extern ulong GetTickCount64();
    [DllImport("kernel32.dll")] public static extern nint GetCurrentProcess();
    [DllImport("kernel32.dll", SetLastError = true)][return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetProcessInformation(nint process, int infoClass, ref ProcessPowerThrottlingState info, uint size);
    [DllImport("kernel32.dll", SetLastError = true)][return: MarshalAs(UnmanagedType.Bool)] private static extern bool K32GetProcessMemoryInfo(KernelHandle process, out ProcessMemoryCounters counters, uint size);
    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] public static extern bool AllowSetForegroundWindow(int processId);
    [DllImport("advapi32.dll", SetLastError = true)][return: MarshalAs(UnmanagedType.Bool)] private static extern bool OpenProcessToken(nint process, uint access, out KernelHandle token);
    [DllImport("userenv.dll", SetLastError = true)][return: MarshalAs(UnmanagedType.Bool)] private static extern bool CreateEnvironmentBlock(out nint block, KernelHandle token, [MarshalAs(UnmanagedType.Bool)] bool inherit);
    [DllImport("userenv.dll")][return: MarshalAs(UnmanagedType.Bool)] private static extern bool DestroyEnvironmentBlock(nint block);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessPowerThrottlingState { public uint Version, ControlMask, StateMask; }
    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessMemoryCounters
    {
        public uint Size, PageFaultCount;
        public nuint PeakWorkingSetSize, WorkingSetSize, QuotaPeakPagedPoolUsage, QuotaPagedPoolUsage, QuotaPeakNonPagedPoolUsage, QuotaNonPagedPoolUsage, PagefileUsage, PeakPagefileUsage;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern SafePipeHandle CreateNamedPipeW(string name, uint openMode, uint pipeMode, uint maxInstances, uint outputSize, uint inputSize, uint timeout, ref SecurityAttributes attributes);
    [DllImport("kernel32.dll", EntryPoint = "CreateNamedPipeW", CharSet = CharSet.Unicode, SetLastError = true)] private static extern SafeFileHandle CreateNamedPipeFileW(string name, uint openMode, uint pipeMode, uint maxInstances, uint outputSize, uint inputSize, uint timeout, ref SecurityAttributes attributes);

    private static readonly Lazy<byte[]> CurrentUserPipeDacl = new(() =>
    {
        using var identity = WindowsIdentity.GetCurrent();
        var sid = identity.User!.Value;
        var acl = new RawSecurityDescriptor($"D:P(A;;GA;;;{sid})");
        var bytes = new byte[acl.BinaryLength];
        acl.GetBinaryForm(bytes, 0);
        return bytes;
    });

    /// <summary>
    /// Synchronizes the native Win32 non-client title bar with the application's dark/light mode.
    /// Uses DWMWA_USE_IMMERSIVE_DARK_MODE (20, Windows 10 2004+ / Windows 11) with a fallback to 19.
    /// Best-effort: silently ignored on non-Windows platforms or when DWM is unavailable.
    /// </summary>
    public static void SetWindowDarkTitleBar(nint hwnd, bool dark)
    {
        if (!OperatingSystem.IsWindows() || hwnd == 0) return;
        int flag = dark ? 1 : 0;
        const int DwmwaUseImmersiveDarkMode = 20;
        const int DwmwaUseImmersiveDarkModeBefore20H1 = 19;
        try
        {
            if (DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref flag, sizeof(int)) != 0)
                _ = DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkModeBefore20H1, ref flag, sizeof(int));
        }
        catch (DllNotFoundException) { }
        catch (EntryPointNotFoundException) { }
    }

    /// <summary>Toggles Windows EcoQoS (Efficiency Mode) for the current process. Best-effort: never fails on older builds.</summary>
    public static void SetEfficiencyMode(bool enable)
    {
        if (!OperatingSystem.IsWindows()) return;
        const uint ExecutionSpeed = 0x1, IgnoreTimerResolution = 0x4;
        var full = new ProcessPowerThrottlingState { Version = 1, ControlMask = ExecutionSpeed | IgnoreTimerResolution, StateMask = enable ? ExecutionSpeed | IgnoreTimerResolution : 0 };
        if (SetProcessInformation(GetCurrentProcess(), 4, ref full, (uint)Marshal.SizeOf<ProcessPowerThrottlingState>())) return;
        // Windows 10 builds before 22000 do not support IGNORE_TIMER_RESOLUTION; fall back to EXECUTION_SPEED only.
        var basic = new ProcessPowerThrottlingState { Version = 1, ControlMask = ExecutionSpeed, StateMask = enable ? ExecutionSpeed : 0 };
        _ = SetProcessInformation(GetCurrentProcess(), 4, ref basic, (uint)Marshal.SizeOf<ProcessPowerThrottlingState>());
    }

    /// <summary>Samples one process directly via Win32 without enumerating all processes on the machine.</summary>
    public static bool TrySampleProcess(int pid, long expectedCreationTime, out TimeSpan totalCpu, out long workingSetBytes)
    {
        totalCpu = default; workingSetBytes = 0;
        using var handle = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, pid);
        if (handle.IsInvalid) return false;
        if (!GetProcessTimes(handle, out var creation, out _, out var kernel, out var user) || creation != expectedCreationTime) return false;
        var counters = new ProcessMemoryCounters { Size = (uint)Marshal.SizeOf<ProcessMemoryCounters>() };
        if (!K32GetProcessMemoryInfo(handle, out counters, counters.Size)) return false;
        totalCpu = TimeSpan.FromTicks(kernel + user);
        workingSetBytes = (long)counters.WorkingSetSize;
        return true;
    }

    public static NamedPipeServerStream LocalPipe(string name, PipeDirection direction)
    {
        var bytes = CurrentUserPipeDacl.Value;
        var descriptor = Marshal.AllocHGlobal(bytes.Length);
        try
        {
            Marshal.Copy(bytes, 0, descriptor, bytes.Length);
            var sa = new SecurityAttributes { Length = Marshal.SizeOf<SecurityAttributes>(), Descriptor = descriptor, Inherit = 0 };
            var access = direction == PipeDirection.In ? 1u : direction == PipeDirection.Out ? 2u : 3u;
            var handle = CreateNamedPipeW(@"\\.\pipe\" + name, access | 0x40000000 | 0x00080000, 8, 1, 65536, 65536, 0, ref sa);
            if (handle.IsInvalid) { var error = Marshal.GetLastWin32Error(); handle.Dispose(); throw new Win32Exception(error); }
            try { return new NamedPipeServerStream(direction, true, false, handle); } catch { handle.Dispose(); throw; }
        }
        finally { Marshal.FreeHGlobal(descriptor); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileIdentityInfo
    {
        public uint Attributes, CreationLow, CreationHigh, AccessLow, AccessHigh, WriteLow, WriteHigh, Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }
    [DllImport("kernel32.dll", SetLastError = true)][return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetFileInformationByHandle(SafeFileHandle file, out FileIdentityInfo info);
    public static (uint Volume, ulong Index) FileIdentity(SafeFileHandle file)
    {
        Check(GetFileInformationByHandle(file, out var info)); return (info.Volume, ((ulong)info.IndexHigh << 32) | info.IndexLow);
    }
    public static void Check(bool success) { if (!success) throw new Win32Exception(Marshal.GetLastWin32Error()); }
    public static KernelHandle NewJob()
    {
        var job = CreateJobObjectW(0, null); if (job.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
        try { var limits = new ExtendedLimits { Basic = new() { Flags = 0x2000 } }; Check(SetInformationJobObject(job, 9, ref limits, Marshal.SizeOf<ExtendedLimits>())); return job; }
        catch { job.Dispose(); throw; }
    }
    public static uint ActiveProcesses(KernelHandle job) { Check(QueryInformationJobObject(job, 1, out var info, Marshal.SizeOf<Accounting>(), 0)); return info.ActiveProcesses; }
    public static long CreationTime(KernelHandle process) { Check(GetProcessTimes(process, out var time, out _, out _, out _)); return time; }
    public static Dictionary<string, string> UserEnvironment()
    {
        Check(OpenProcessToken(GetCurrentProcess(), 0xA, out var token)); using (token)
        {
            Check(CreateEnvironmentBlock(out var block, token, false));
            try
            {
                var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); var current = block;
                while (true) { var entry = Marshal.PtrToStringUni(current)!; if (entry.Length == 0) break; current += (entry.Length + 1) * 2; int eq = entry.IndexOf('=', 1); if (eq > 0 && entry[0] != '=') result[entry[..eq]] = entry[(eq + 1)..]; }
                return result;
            }
            finally { DestroyEnvironmentBlock(block); }
        }
    }
    /// <summary>
    /// Creates an output capture pipe whose read end supports overlapped async I/O (zero blocked threads, cancellable via
    /// CancelIoEx) while the inheritable write end stays synchronous for ordinary child stdout/stderr writes.
    /// </summary>
    public static (FileStream Read, SafeFileHandle Write) OutputPipe()
    {
        var pipePath = @"\\.\pipe\barback-out-" + Guid.NewGuid().ToString("N");
        var bytes = CurrentUserPipeDacl.Value;
        var descriptor = Marshal.AllocHGlobal(bytes.Length);
        SafeFileHandle? read = null, write = null;
        try
        {
            Marshal.Copy(bytes, 0, descriptor, bytes.Length);
            var saServer = new SecurityAttributes { Length = Marshal.SizeOf<SecurityAttributes>(), Descriptor = descriptor, Inherit = 0 };
            read = CreateNamedPipeFileW(pipePath, 1u | 0x40000000u | 0x00080000u /* INBOUND | OVERLAPPED | FIRST_INSTANCE */, 8u /* PIPE_REJECT_REMOTE_CLIENTS */, 1, 0, 65536, 0, ref saServer);
            if (read.IsInvalid) { var error = Marshal.GetLastWin32Error(); read.Dispose(); throw new Win32Exception(error); }
            var saClient = new SecurityAttributes { Length = Marshal.SizeOf<SecurityAttributes>(), Inherit = 1 };
            write = CreateFileW(pipePath, 0x40000000u /* GENERIC_WRITE */, 0, ref saClient, 3 /* OPEN_EXISTING */, 0x00100080u /* SECURITY_SQOS_PRESENT | SECURITY_ANONYMOUS | FILE_ATTRIBUTE_NORMAL */, 0);
            if (write.IsInvalid) { var error = Marshal.GetLastWin32Error(); write.Dispose(); throw new Win32Exception(error); }
            return (new FileStream(read, FileAccess.Read, 16384, isAsync: true), write);
        }
        catch { read?.Dispose(); write?.Dispose(); throw; }
        finally { Marshal.FreeHGlobal(descriptor); }
    }
    public static SafeFileHandle NullInput()
    {
        var sa = new SecurityAttributes { Length = Marshal.SizeOf<SecurityAttributes>(), Inherit = 1 };
        var h = CreateFileW("NUL", 0x80000000, 3, ref sa, 3, 0, 0); if (h.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error()); return h;
    }
    public static (KernelHandle Process, KernelHandle Thread, int Pid) Create(string exe, string command, string directory, Dictionary<string, string> environment, KernelHandle? job, nint input, nint output, nint error, uint flags)
    {
        nuint size = 0; InitializeProcThreadAttributeList(0, job is null ? 1 : 2, 0, ref size);
        var list = Marshal.AllocHGlobal(checked((int)size)); var handles = Marshal.AllocHGlobal(3 * nint.Size); var jobValue = Marshal.AllocHGlobal(nint.Size); nint env = 0; bool initialized = false;
        try
        {
            Check(InitializeProcThreadAttributeList(list, job is null ? 1 : 2, 0, ref size)); initialized = true;
            Marshal.WriteIntPtr(handles, 0, input); Marshal.WriteIntPtr(handles, nint.Size, output); Marshal.WriteIntPtr(handles, 2 * nint.Size, error);
            Check(UpdateProcThreadAttribute(list, 0, 0x20002, handles, (nuint)(3 * nint.Size), 0, 0));
            if (job is not null) { Marshal.WriteIntPtr(jobValue, job.DangerousGetHandle()); Check(UpdateProcThreadAttribute(list, 0, 0x2000D, jobValue, (nuint)nint.Size, 0, 0)); }
            var envText = string.Join('\0', environment.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase).Select(k => $"{k.Key}={k.Value}")) + "\0\0";
            env = Marshal.StringToHGlobalUni(envText);
            var si = new StartupInfoEx { Info = new() { Size = Marshal.SizeOf<StartupInfoEx>(), Flags = 0x101, Show = 0, Input = input, Output = output, Error = error }, Attributes = list };
            Check(CreateProcessW(exe, new StringBuilder(command), 0, 0, true, flags | Suspended | ExtendedStartup | UnicodeEnvironment, env, directory, ref si, out var p));
            return (new(p.Process), new(p.Thread), (int)p.Pid);
        }
        finally { if (initialized) DeleteProcThreadAttributeList(list); Marshal.FreeHGlobal(list); Marshal.FreeHGlobal(handles); Marshal.FreeHGlobal(jobValue); if (env != 0) Marshal.FreeHGlobal(env); }
    }
    private sealed class ProcessWaitHandle : WaitHandle
    {
        public ProcessWaitHandle(nint handle) => SafeWaitHandle = new SafeWaitHandle(handle, false);
    }
    public static Task<uint> WaitExitAsync(KernelHandle process)
    {
        var tcs = new TaskCompletionSource<uint>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool added = false;
        process.DangerousAddRef(ref added);
        try
        {
            var wait = new ProcessWaitHandle(process.DangerousGetHandle());
            RegisteredWaitHandle? registration = null;
            registration = ThreadPool.RegisterWaitForSingleObject(wait, (_, _) =>
            {
                try { Check(GetExitCodeProcess(process, out var code)); tcs.TrySetResult(code); }
                catch (Exception ex) { tcs.TrySetException(ex); }
            }, null, Timeout.Infinite, true);
            _ = tcs.Task.ContinueWith(_ =>
            {
                registration.Unregister(null);
                wait.Dispose();
                if (added) process.DangerousRelease();
            }, TaskScheduler.Default);
            return tcs.Task;
        }
        catch
        {
            if (added) process.DangerousRelease();
            throw;
        }
    }
}
public sealed class WindowsClock : Barback.Core.IClock
{
    public Barback.Core.ClockReading Now { get { Native.Check(Native.QueryUnbiasedInterruptTime(out var active)); return new(active / 10000000d, Native.GetTickCount64() / 1000d, DateTimeOffset.UtcNow); } }
}
