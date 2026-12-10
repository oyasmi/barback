using System.ComponentModel;
using System.IO.Pipes;
using System.Diagnostics;
using Barback.Core;
namespace Barback.Windows;

public sealed class WindowsProcessHost(string consoleHostPath, LogQuota? globalQuota = null) : IProcessHost
{
    private volatile Dictionary<string, string> baseline = Native.UserEnvironment();
    private volatile EnvironmentEntry[] applicationEnvironment = [];
    public void SetApplicationEnvironment(EnvironmentEntry[] entries) => applicationEnvironment = entries;
    public void RefreshEnvironment() => baseline = Native.UserEnvironment();
    /// <summary>Whole-boot tolerance for coarse clocks; a process created before this window cannot survive a reboot.</summary>
    private const long BootToleranceTicks = 60L * 10_000_000;
    /// <summary>True when a process created at <paramref name="creationTime"/> (FILETIME) must predate the current boot.</summary>
    public static bool PredatesBoot(long creationTime, long nowFileTime, ulong uptimeMilliseconds) =>
        creationTime < nowFileTime - (long)uptimeMilliseconds * 10_000 - BootToleranceTicks;
    public bool IsSameProcessAlive(int pid, long creationTime)
    {
        if (PredatesBoot(creationTime, DateTime.UtcNow.ToFileTimeUtc(), Native.GetTickCount64())) return false;
        using var p = Native.OpenProcess(0x101000, false, pid);
        if (p.IsInvalid)
        {
            // Barback only tracks processes it created as the current user, which that user can always open.
            // Not-found and access-denied therefore mean the PID was reused by someone else; anything else stays conservative.
            var error = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
            return error is not (87 or 5);
        }
        var wait = Native.WaitForSingleObject(p, 0);
        if (wait == 0) return false;
        if (wait != 258) return true;
        try { return Native.CreationTime(p) == creationTime; } catch (Win32Exception) { return true; }
    }
    private static Dictionary<string, string> HostEnvironment()
    {
        var environment = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (System.Collections.DictionaryEntry entry in Environment.GetEnvironmentVariables()) environment[(string)entry.Key] = (string?)entry.Value ?? "";
        environment.Remove("DOTNET_STARTUP_HOOKS"); // never inject code into the supervision host
        environment["DOTNET_EnableDiagnostics"] = "0"; // avoid an extra CLR EventPipe thread & pipe per managed service
        return environment;
    }
    public void EnsureCanLaunch()
    {
        if (applicationEnvironment.Any(e => e.NeedsInput)) throw new ApplicationEnvironmentNeedsInputException();
    }
    public async Task<IProcessRun> PrepareAsync(Guid runId, LaunchSpec launch, string logDirectory, Action<long> logLoss, long? runOutputLimit, CancellationToken token)
    {
        EnsureCanLaunch();
        LogQuota? runQuota = runOutputLimit is long limit ? new LogQuota(limit) : null;
        var job = Native.NewJob(); var collectors = new List<LogCollector>(); KernelHandle? process = null, thread = null, target = null; NamedPipeServerStream? pipe = null;
        (FileStream? Read, Microsoft.Win32.SafeHandles.SafeFileHandle? Write) stdout = default, stderr = default;
        Microsoft.Win32.SafeHandles.SafeFileHandle? input = null;
        void CloseChildStdHandles() { input?.Dispose(); input = null; stdout.Write?.Dispose(); stdout.Write = null; stderr.Write?.Dispose(); stderr.Write = null; }
        try
        {
            var (outputRead, outputWrite) = Native.OutputPipe(); stdout = (outputRead, outputWrite);
            var (errorRead, errorWrite) = Native.OutputPipe(); stderr = (errorRead, errorWrite); input = Native.NullInput();
            collectors.Add(new(outputRead, Path.Combine(logDirectory, "stdout.log"), launch.LogSegmentBytes, launch.LogSegments, logLoss, globalQuota, runQuota));
            collectors.Add(new(errorRead, Path.Combine(logDirectory, "stderr.log"), launch.LogSegmentBytes, launch.LogSegments, logLoss, globalQuota, runQuota));
            var env = EnvironmentDraft.Merge(baseline, applicationEnvironment, launch.Environment);
            if (launch.StopMode == StopMode.TerminateJob)
            {
                var (exe, command) = WindowsCommandLine.Build(launch, Environment.SystemDirectory);
                var created = Native.Create(exe, command, launch.WorkingDirectory, env, job, input.DangerousGetHandle(), outputWrite.DangerousGetHandle(), errorWrite.DangerousGetHandle(), Native.NoWindow);
                process = created.Process; thread = created.Thread;
                return new WindowsRun(runId, job, process, thread, created.Pid, collectors, null, null);
            }
            if (!File.Exists(consoleHostPath)) throw new FileNotFoundException("ConsoleHost is missing. Reinstall Barback.");
            var pipeName = "barback-run-" + Guid.NewGuid().ToString("N");
            pipe = Native.LocalPipe(pipeName, PipeDirection.InOut);
            var hostCommand = WindowsCommandLine.Quote(consoleHostPath) + " " + pipeName + " " + Environment.ProcessId;
            // The host is a .NET process: it runs in Barback's own environment so DOTNET_* variables meant for the target cannot break it.
            // The target's merged environment travels in the Launch message instead.
            var host = Native.Create(consoleHostPath, hostCommand, launch.WorkingDirectory, HostEnvironment(), job, input.DangerousGetHandle(), outputWrite.DangerousGetHandle(), errorWrite.DangerousGetHandle(), Native.NewConsole);
            process = host.Process; thread = host.Thread;
            CloseChildStdHandles(); // host now owns its inherited copies; close parent ends early so any later failure EOFs cleanly
            if (Native.ResumeThread(thread) == uint.MaxValue) throw new Win32Exception(); thread.Dispose(); thread = null;
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token); deadline.CancelAfter(TimeSpan.FromSeconds(10));
            await pipe.WaitForConnectionAsync(deadline.Token).ConfigureAwait(false);
            Native.Check(Native.GetNamedPipeClientProcessId(pipe.SafePipeHandle, out var peer)); if (peer != host.Pid) throw new InvalidDataException("Unexpected host peer.");
            var protocol = new HostProtocol(pipe); await protocol.SendAsync(new("Launch", Launch: launch, Environment: env), deadline.Token).ConfigureAwait(false);
            var ready = await protocol.ReadAsync(deadline.Token).ConfigureAwait(false);
            if (ready.Type != "Ready" || ready.Pid is null || ready.CreationTime is null) throw new InvalidDataException("Host launch handshake failed.");
            target = Native.OpenProcess(0x101000, false, ready.Pid.Value);
            if (target.IsInvalid || Native.CreationTime(target) != ready.CreationTime.Value) { target.Dispose(); throw new InvalidDataException("Target identity could not be verified."); }
            return new WindowsRun(runId, job, target, null, ready.Pid.Value, collectors, pipe, protocol, process);
        }
        catch
        {
            // Close parent write ends BEFORE disposing collectors so pipe readers always see EOF immediately.
            CloseChildStdHandles();
            Native.TerminateJobObject(job, 0xC000013A); thread?.Dispose(); target?.Dispose(); process?.Dispose(); pipe?.Dispose(); job.Dispose();
            foreach (var collector in collectors) await collector.DisposeAsync().ConfigureAwait(false);
            if (collectors.Count == 0) { stdout.Read?.Dispose(); stderr.Read?.Dispose(); }
            throw;
        }
        finally { CloseChildStdHandles(); }
    }
    private sealed class WindowsRun : IProcessRun
    {
        private readonly KernelHandle job, process;
        private KernelHandle? thread;
        private readonly KernelHandle? host;
        private readonly NamedPipeServerStream? pipe;
        private readonly HostProtocol? protocol;
        private readonly List<LogCollector> collectors;
        private readonly CancellationTokenSource lifetime = new();
        private readonly TaskCompletionSource<uint> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly Task<uint> processExit;
        private Task? observe;
        private int terminating;
        private int disposed;
        public Guid Id { get; }
        public int Pid { get; }
        public long CreationTime { get; }
        public Task<uint> Exit => completion.Task;
        public WindowsRun(Guid id, KernelHandle job, KernelHandle process, KernelHandle? thread, int pid, List<LogCollector> collectors, NamedPipeServerStream? pipe, HostProtocol? protocol, KernelHandle? host = null)
        {
            Id = id; this.job = job; this.process = process; this.thread = thread; Pid = pid; this.collectors = collectors; this.pipe = pipe; this.protocol = protocol; this.host = host;
            CreationTime = Native.CreationTime(process); processExit = Native.WaitExitAsync(process);
        }
        public async Task ActivateAsync(CancellationToken token)
        {
            if (protocol is null)
            {
                if (thread is null) throw new InvalidOperationException("Run was already activated.");
                if (Native.ResumeThread(thread) == uint.MaxValue) throw new Win32Exception();
                thread.Dispose(); thread = null;
            }
            else await protocol.SendAsync(new("Resume"), token).ConfigureAwait(false);
            observe = ObserveAsync();
        }
        private async Task ObserveAsync()
        {
            try
            {
                if (protocol is null) { completion.TrySetResult(await processExit.ConfigureAwait(false)); return; }
                var message = await protocol.ReadAsync(lifetime.Token).ConfigureAwait(false);
                if (message.Type != "Exited" || message.ExitCode is null) throw new InvalidDataException("Host exited without valid result.");
                var actual = await processExit.ConfigureAwait(false);
                if (actual != message.ExitCode.Value) throw new InvalidDataException("Host exit identity mismatch.");
                completion.TrySetResult(actual);
            }
            catch (Exception ex)
            {
                // CleanAsync terminates the whole Job (including ConsoleHost); report the real process exit code instead of faulting as HostFailed.
                if (Volatile.Read(ref terminating) != 0)
                {
                    try { completion.TrySetResult(await processExit.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false)); return; }
                    catch { /* fall through to fault if target itself never terminated */ }
                }
                completion.TrySetException(ex);
            }
        }
        public Task RequestBreakAsync(CancellationToken token) => protocol?.SendAsync(new("Break"), token) ?? Task.CompletedTask;
        public async Task<bool> CleanAsync(CancellationToken token)
        {
            Volatile.Write(ref terminating, 1);
            Native.Check(Native.TerminateJobObject(job, 0xC000013A));
            var deadline = Stopwatch.GetTimestamp() + 5 * Stopwatch.Frequency;
            do
            {
                if (Native.ActiveProcesses(job) == 0)
                {
                    completion.TrySetResult(await processExit.ConfigureAwait(false));
                    return true;
                }
                await Task.Delay(25, token).ConfigureAwait(false);
            }
            while (Stopwatch.GetTimestamp() < deadline);
            return false;
        }
        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            Volatile.Write(ref terminating, 1);
            lifetime.Cancel();
            try
            {
                job.Dispose(); thread?.Dispose(); pipe?.Dispose();
                if (observe is not null) { try { await observe.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); } catch { } }
                try { await processExit.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); } catch { }
                if (host is not null) { try { await Native.WaitExitAsync(host).WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); } catch { } }
            }
            finally
            {
                process.Dispose();
                host?.Dispose();
                foreach (var collector in collectors) { try { await collector.DisposeAsync().ConfigureAwait(false); } catch { } }
                lifetime.Dispose();
            }
        }
    }
}
