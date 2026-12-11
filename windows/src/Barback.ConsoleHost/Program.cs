using System.IO.Pipes;
using Barback.Core;
using Barback.Windows;
// No configuration, persistent state, logging, restart logic, or Job handles live here.
if (args.Length != 2 || !int.TryParse(args[1], out var owner)) return 2;
// Shield this relay host from Ctrl+C / Ctrl+Break broadcast to the shared console (group 0)
// so target-initiated console signals do not kill the host and make the app terminate the Job.
Native.ConsoleCtrlHandler ctrlHandler = static ctrlType => ctrlType is 0 or 1;
_ = Native.SetConsoleCtrlHandler(ctrlHandler, true);
try
{
    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
    using var pipe = new NamedPipeClientStream(".", args[0], PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
    await pipe.ConnectAsync(deadline.Token).ConfigureAwait(false);
    Native.Check(Native.GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var peer)); if (peer != owner) return 3;
    var protocol = new HostProtocol(pipe); var launch = await protocol.ReadAsync(deadline.Token).ConfigureAwait(false);
    if (launch.Type != "Launch" || launch.Launch is null || launch.Environment is null) return 4;
    var s = launch.Launch; var (exe, command) = WindowsCommandLine.Build(s, Environment.SystemDirectory);
    // Align the hidden console code page with the configured log code page so PowerShell 5.1 / cmd output matches the default UTF-8 viewer.
    // Skip UTF-16/UTF-32 code pages (not valid console code pages); best-effort so an unsupported CP never blocks launch.
    if (s.EncodingCodePage is > 0 and not (1200 or 1201 or 12000 or 12001))
    {
        _ = Native.SetConsoleOutputCP((uint)s.EncodingCodePage);
        _ = Native.SetConsoleCP((uint)s.EncodingCodePage);
    }
    nint input = Native.GetStdHandle(-10), output = Native.GetStdHandle(-11), error = Native.GetStdHandle(-12);
    Native.Check(Native.SetHandleInformation(input, 1, 1)); Native.Check(Native.SetHandleInformation(output, 1, 1)); Native.Check(Native.SetHandleInformation(error, 1, 1));
    var target = Native.Create(exe, command, s.WorkingDirectory, launch.Environment, null, input, output, error, Native.NewGroup);
    using var process = target.Process;
    try
    {
        await protocol.SendAsync(new("Ready", Pid: target.Pid, CreationTime: Native.CreationTime(process)), deadline.Token).ConfigureAwait(false);
        // Waiting for Resume has no deadline: the app may be busy persisting identity. It closes the pipe (EOF) to abandon the run,
        // and a crashed app takes the whole Job, host included, with it.
        var resume = await protocol.ReadAsync(CancellationToken.None).ConfigureAwait(false); if (resume.Type != "Resume") return 5;
        if (Native.ResumeThread(target.Thread) == uint.MaxValue) return 6;
    }
    finally { target.Thread.Dispose(); } // never retain the primary thread handle for the target's lifetime
    // Throttle only this idle relay host after the target has been spawned so the target itself runs at normal QoS.
    Native.SetEfficiencyMode(true);
    using var reading = new CancellationTokenSource();
    var exited = Native.WaitExitAsync(process);
    var next = protocol.ReadAsync(reading.Token);
    while (true)
    {
        if (await Task.WhenAny(exited, next).ConfigureAwait(false) == exited)
        {
            await protocol.SendAsync(new("Exited", ExitCode: await exited.ConfigureAwait(false)), CancellationToken.None).ConfigureAwait(false); reading.Cancel();
            try { await next.ConfigureAwait(false); } catch (OperationCanceledException) { }
            return 0;
        }
        var message = await next.ConfigureAwait(false); if (message.Type != "Break") return 7;
        // If the target exited or detached concurrently, ignore the Ctrl+Break error and keep waiting for the exit handle.
        _ = Native.GenerateConsoleCtrlEvent(1, (uint)target.Pid);
        next = protocol.ReadAsync(reading.Token);
    }
}
catch { return 8; } // App observes EOF and kills the entire Job; no secret-bearing error output.
finally { GC.KeepAlive(ctrlHandler); }
