using System.IO.Pipes;
using System.Security.Principal;
using System.Security.AccessControl;
using System.Diagnostics;
using Barback.Windows;
namespace Barback.App;

public sealed class SingleInstance : IDisposable
{
    private readonly Mutex mutex;
    private readonly string pipeName;
    private readonly CancellationTokenSource lifetime = new();
    private readonly Task? server;
    private bool disposed;
    public bool IsOwner { get; }
    public SingleInstance(bool packaged, Action activated)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var sid = identity.User!;
        var name = "Barback-" + (packaged ? "Release-" : "Dev-") + sid.Value;
        pipeName = name;
        var security = new MutexSecurity(); security.SetAccessRuleProtection(true, false); security.AddAccessRule(new MutexAccessRule(sid, MutexRights.FullControl, AccessControlType.Allow));
        mutex = MutexAcl.Create(false, "Global\\" + name, out _, security);
        // Mutex acquisition and release remain on the UI thread.
        try { IsOwner = mutex.WaitOne(0); } catch (AbandonedMutexException) { IsOwner = true; }
        if (IsOwner) server = ListenAsync(activated);
    }
    private async Task ListenAsync(Action activated)
    {
        var token = lifetime.Token;
        int backoffMs = 100;
        while (!token.IsCancellationRequested)
        {
            try
            {
                using var pipe = Native.LocalPipe(pipeName, PipeDirection.In);
                await pipe.WaitForConnectionAsync(token).ConfigureAwait(false);
                backoffMs = 100;
                Native.Check(Native.GetNamedPipeClientProcessId(pipe.SafePipeHandle, out var pid));
                using var peer = Process.GetProcessById((int)pid);
                if (peer.SessionId != Process.GetCurrentProcess().SessionId) continue;
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token); timeout.CancelAfter(2000);
                var bytes = new byte[5]; await pipe.ReadExactlyAsync(bytes, timeout.Token).ConfigureAwait(false);
                if (bytes.SequenceEqual(new byte[] { 1, 0, 0, 0, 1 })) activated();
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or ArgumentException or ObjectDisposedException or System.ComponentModel.Win32Exception)
            {
                try { await Task.Delay(backoffMs, token).ConfigureAwait(false); } catch (OperationCanceledException) { break; }
                backoffMs = Math.Min(5000, backoffMs * 2);
            }
        }
    }
    public async Task<bool> ActivateExistingAsync()
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.Out, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await pipe.ConnectAsync(2000).ConfigureAwait(false);
            Native.Check(Native.GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var pid));
            using var peer = Process.GetProcessById((int)pid);
            if (peer.SessionId != Process.GetCurrentProcess().SessionId) return false;
            _ = Native.AllowSetForegroundWindow((int)pid);
            await pipe.WriteAsync(new byte[] { 1, 0, 0, 0, 1 }).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or ArgumentException or System.ComponentModel.Win32Exception or InvalidOperationException) { return false; }
    }
    public void Dispose()
    {
        if (disposed) return; disposed = true;
        lifetime.Cancel();
        try { server?.Wait(500); } catch { }
        if (IsOwner) mutex.ReleaseMutex();
        mutex.Dispose();
        lifetime.Dispose();
    }
}
