using Barback.Core;
namespace Barback.Core.Tests;

public class SupervisorRecoveryTests
{
    [Fact]
    public async Task CancelExitKeepsStoppedIntentAndAllowsNewExplicitStarts()
    {
        var root = SupervisorFixture.Temp(); try
        {
            var store = new MemoryStore(); var config = SupervisorFixture.Config(root); config = config with { Launch = config.Launch with { StopMode = StopMode.ConsoleBreakThenTerminate, StopWaitSeconds = 30 } };
            var other = SupervisorFixture.Config(root) with { Name = "other" }; store.Configs.AddRange([config, other]); var host = new FakeHost(store);
            await using var supervisor = new Supervisor(store, host, new ActorClock(), root); await supervisor.InitializeAsync(); await supervisor.SendAsync(config.Id, Signal.Start); await SupervisorFixture.Until(() => host.Runs.Any(r => r.Activated));
            using var cancellation = new CancellationTokenSource(); var shutdown = supervisor.ShutdownAsync(TimeSpan.FromSeconds(25), cancellation.Token);
            await SupervisorFixture.Until(() => supervisor.Snapshot.Single(s => s.Config.Id == config.Id).Runtime.Phase == Phase.Stopping);
            cancellation.Cancel(); await Assert.ThrowsAnyAsync<OperationCanceledException>(() => shutdown);
            Assert.False(host.Runs[0].Cleaned); Assert.Single(host.Runs);
            await supervisor.SendAsync(other.Id, Signal.Start); await SupervisorFixture.Until(() => host.Runs.Length == 2 && host.Runs[1].Activated);
            await supervisor.SendAsync(config.Id, Signal.Force); await supervisor.SendAsync(other.Id, Signal.Force);
            await SupervisorFixture.Until(() => supervisor.Snapshot.All(s => !s.Runtime.Active));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task ExplicitForceExitBypassesGraceAndWaitsForCleanup()
    {
        var root = SupervisorFixture.Temp(); try
        {
            var store = new MemoryStore(); var config = SupervisorFixture.Config(root); config = config with { Launch = config.Launch with { StopMode = StopMode.ConsoleBreakThenTerminate, StopWaitSeconds = 30 } }; store.Configs.Add(config); var host = new FakeHost(store);
            await using var supervisor = new Supervisor(store, host, new ActorClock(), root); await supervisor.InitializeAsync(); await supervisor.SendAsync(config.Id, Signal.Start); await SupervisorFixture.Until(() => host.Runs.Any(r => r.Activated));
            var force = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var shutdown = supervisor.ShutdownAsync(TimeSpan.FromSeconds(25), forceRequested: force.Task);
            await SupervisorFixture.Until(() => supervisor.Snapshot.Single().Runtime.Phase == Phase.Stopping); force.SetResult();
            await shutdown.WaitAsync(TimeSpan.FromSeconds(2)); Assert.True(host.Runs[0].Cleaned); Assert.True(host.Runs[0].Disposed); Assert.Equal(Phase.Stopped, supervisor.Snapshot.Single().Runtime.Phase);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task CrashRecoveryDoesNotResetFatalOrRerunOneShot()
    {
        var root = SupervisorFixture.Temp(); try
        {
            var store = new MemoryStore { Interrupted = true }; var service = SupervisorFixture.Config(root) with { Policy = new() { Autostart = true } }; var oneshot = SupervisorFixture.Config(root, ProgramKind.Oneshot); store.Configs.AddRange([service, oneshot]);
            store.Runtime[service.Id] = new() { Phase = Phase.Fatal, Error = "storm" }; store.Runtime[oneshot.Id] = new() { Phase = Phase.Running, RunId = Guid.NewGuid() }; var host = new FakeHost(store);
            await using var supervisor = new Supervisor(store, host, new ActorClock(), root); await supervisor.InitializeAsync(); Assert.Empty(host.Runs); Assert.Equal(Phase.Fatal, supervisor.Snapshot.Single(x => x.Config.Id == service.Id).Runtime.Phase); Assert.Equal(Phase.Interrupted, supervisor.Snapshot.Single(x => x.Config.Id == oneshot.Id).Runtime.Phase);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact] // F3
    public async Task CleanExitKeepsFatal()
    {
        var root = SupervisorFixture.Temp(); try
        {
            var store = new MemoryStore(); var service = SupervisorFixture.Config(root) with { Policy = new() { Autostart = true } }; store.Configs.Add(service);
            store.Runtime[service.Id] = new() { Phase = Phase.Fatal, Error = "Startup retries exhausted." }; var host = new FakeHost(store);
            await using (var supervisor = new Supervisor(store, host, new ActorClock(), root)) { await supervisor.InitializeAsync(); await supervisor.ShutdownAsync(TimeSpan.FromSeconds(1)); }
            await using var next = new Supervisor(store, host, new ActorClock(), root); await next.InitializeAsync();
            Assert.Empty(host.Runs);
            Assert.Equal(Phase.Fatal, next.Snapshot.Single().Runtime.Phase);
        }
        finally { Directory.Delete(root, true); }
    }


    [Fact] // F2
    public async Task ShutdownStopInterruptedBeforeMarkCleanStillAutostartsNextBoot()
    {
        var root = SupervisorFixture.Temp(); try
        {
            var store = new MemoryStore(); var service = SupervisorFixture.Config(root) with { Policy = new() { Autostart = true, StartSeconds = 0, Restart = RestartPolicy.Never } }; store.Configs.Add(service);
            var host = new FakeHost(store);
            await using (var supervisor = new Supervisor(store, host, new ActorClock(), root))
            {
                await supervisor.InitializeAsync(); await SupervisorFixture.Until(() => host.Runs.Any(r => r.Activated));
                await supervisor.ShutdownAsync(TimeSpan.FromSeconds(1)); // persisted runtime equals what a session-end stop leaves behind
            }
            store.Interrupted = true; // MarkClean never became durable (process ended during WM_ENDSESSION)
            await using var next = new Supervisor(store, host, new ActorClock(), root); await next.InitializeAsync();
            await SupervisorFixture.Until(() => host.Runs.Length == 2);
        }
        finally { Directory.Delete(root, true); }
    }


    [Fact] // F2
    public async Task AppShutdownStopIsRecordedAsAppShutdownAndMarksResume()
    {
        var root = SupervisorFixture.Temp(); try
        {
            var store = new MemoryStore(); var service = SupervisorFixture.Config(root) with { Policy = new() { Autostart = true, StartSeconds = 0, Restart = RestartPolicy.Never } }; store.Configs.Add(service); var host = new FakeHost(store);
            await using (var supervisor = new Supervisor(store, host, new ActorClock(), root)) { await supervisor.InitializeAsync(); await SupervisorFixture.Until(() => host.Runs.Any(r => r.Activated)); await supervisor.ShutdownAsync(TimeSpan.FromSeconds(1)); }
            Assert.Equal(EndReason.AppShutdown, store.Runs.Single().Reason); Assert.True(store.Runtime[service.Id].ResumeAfterAppExit);
        }
        finally { Directory.Delete(root, true); }
    }


    [Fact] // F2
    public async Task ServiceInBackoffAtExitResumesAfterInterruptedShutdown()
    {
        var root = SupervisorFixture.Temp(); try
        {
            var store = new MemoryStore(); var service = SupervisorFixture.Config(root) with { Policy = new() { Autostart = true, StartSeconds = 0, Restart = RestartPolicy.Unexpected } }; store.Configs.Add(service); var host = new FakeHost(store);
            await using (var supervisor = new Supervisor(store, host, new ActorClock(), root))
            {
                await supervisor.InitializeAsync(); await SupervisorFixture.Until(() => host.Runs.Any(r => r.Activated));
                host.Runs[0].End.TrySetResult(1); await SupervisorFixture.Until(() => supervisor.Snapshot.Single().Runtime.Phase == Phase.Backoff);
                await supervisor.ShutdownAsync(TimeSpan.FromSeconds(1));
            }
            store.Interrupted = true;
            await using var next = new Supervisor(store, host, new ActorClock(), root); await next.InitializeAsync();
            await SupervisorFixture.Until(() => host.Runs.Length == 2);
        }
        finally { Directory.Delete(root, true); }
    }


    [Fact] // F2
    public async Task ManuallyStoppedServiceIsNotResumedAfterInterruptedShutdown()
    {
        var root = SupervisorFixture.Temp(); try
        {
            var store = new MemoryStore(); var service = SupervisorFixture.Config(root) with { Policy = new() { Autostart = true, StartSeconds = 0, Restart = RestartPolicy.Never } }; store.Configs.Add(service); var host = new FakeHost(store);
            await using (var supervisor = new Supervisor(store, host, new ActorClock(), root))
            {
                await supervisor.InitializeAsync(); await SupervisorFixture.Until(() => host.Runs.Any(r => r.Activated));
                await supervisor.SendAsync(service.Id, Signal.Stop); await SupervisorFixture.Until(() => supervisor.Snapshot.Single().Runtime.Phase == Phase.Stopped);
            }
            store.Interrupted = true;
            await using var next = new Supervisor(store, host, new ActorClock(), root); await next.InitializeAsync();
            await Task.Delay(300); Assert.Single(host.Runs); Assert.Equal(Phase.Stopped, next.Snapshot.Single().Runtime.Phase);
        }
        finally { Directory.Delete(root, true); }
    }


    [Fact] // F2
    public async Task CancelledExitClearsResumeMarker()
    {
        var root = SupervisorFixture.Temp(); try
        {
            var store = new MemoryStore(); var service = SupervisorFixture.Config(root) with { Launch = SupervisorFixture.Config(root).Launch with { StopMode = StopMode.ConsoleBreakThenTerminate, StopWaitSeconds = 30 }, Policy = new() { Autostart = true, StartSeconds = 0, Restart = RestartPolicy.Never } }; store.Configs.Add(service); var host = new FakeHost(store);
            await using (var supervisor = new Supervisor(store, host, new ActorClock(), root))
            {
                await supervisor.InitializeAsync(); await SupervisorFixture.Until(() => host.Runs.Any(r => r.Activated));
                using var cancellation = new CancellationTokenSource(); var shutdown = supervisor.ShutdownAsync(TimeSpan.FromSeconds(25), cancellation.Token);
                await SupervisorFixture.Until(() => supervisor.Snapshot.Single().Runtime.Phase == Phase.Stopping); cancellation.Cancel(); await Assert.ThrowsAnyAsync<OperationCanceledException>(() => shutdown);
            }
            Assert.False(store.Runtime[service.Id].ResumeAfterAppExit);
            store.Interrupted = true;
            await using var next = new Supervisor(store, host, new ActorClock(), root); await next.InitializeAsync();
            await Task.Delay(300); Assert.Single(host.Runs);
        }
        finally { Directory.Delete(root, true); }
    }


    [Fact]
    public async Task TimedOutShutdownPreservesResumeMarkerForAlreadyStoppedServices()
    {
        var root = SupervisorFixture.Temp(); try
        {
            var store = new MemoryStore();
            var clean = SupervisorFixture.Config(root) with { Name = "clean", Policy = new() { Autostart = true, StartSeconds = 0, Restart = RestartPolicy.Never } };
            var stuck = SupervisorFixture.Config(root) with { Name = "stuck", Policy = new() { Autostart = true, StartSeconds = 0, Restart = RestartPolicy.Never } };
            store.Configs.AddRange([clean, stuck]);
            var host = new FakeHost(store);
            await using (var supervisor = new Supervisor(store, host, new ActorClock(), root))
            {
                await supervisor.InitializeAsync();
                await SupervisorFixture.Until(() => host.Runs.Length == 2 && host.Runs.All(r => r.Activated));
                var stuckRunId = supervisor.Snapshot.Single(s => s.Config.Id == stuck.Id).Runtime.RunId;
                host.Runs.Single(r => r.Id == stuckRunId).CleanupFailures = 10;
                var ex = await Assert.ThrowsAsync<LocalizedCoreException>(() => supervisor.ShutdownAsync(TimeSpan.FromMilliseconds(150), forceBudget: TimeSpan.FromMilliseconds(150)));
                Assert.Equal(CoreErrorCodes.ExitCleanupUnconfirmed, ex.Code);
                Assert.True(supervisor.Snapshot.Single(s => s.Config.Id == clean.Id).Runtime.ResumeAfterAppExit);
                foreach (var run in host.Runs) await run.DisposeAsync();
            }
            Assert.True(store.Runtime[clean.Id].ResumeAfterAppExit);
            store.Interrupted = true;
            var nextHost = new FakeHost(store);
            await using var next = new Supervisor(store, nextHost, new ActorClock(), root);
            await next.InitializeAsync();
            await SupervisorFixture.Until(() => nextHost.Runs.Any(r => store.Runs.Any(rec => rec.Id == r.Id && rec.ProgramId == clean.Id)));
        }
        finally { Directory.Delete(root, true); }
    }


    [Fact]
    public void AssemblyVersionIsConfiguredFromBuildProps()
    {
        var version = typeof(Supervisor).Assembly.GetName().Version;
        Assert.NotNull(version);
        Assert.NotEqual(new Version(1, 0, 0, 0), version);
    }


    [Fact] // F5
    public async Task ClearFailureReleasesUnverifiableOldProcessSoStartWorks()
    {
        var root = SupervisorFixture.Temp(); try
        {
            var store = new MemoryStore { Interrupted = true }; var service = SupervisorFixture.Config(root); store.Configs.Add(service); var host = new FakeHost(store) { Alive = true };
            var old = new RunRecord(Guid.NewGuid(), service.Id, 1, 1, DateTimeOffset.UtcNow, Pid: 4321, CreationTime: 77); await store.BeginRunAsync(old with { Pid = null, CreationTime = null }); await store.IdentifyRunAsync(old.Id, 4321, 77);
            await using var supervisor = new Supervisor(store, host, new ActorClock(), root); await supervisor.InitializeAsync();
            // RecoverAsync of the fake store does not end old runs, mirroring a crash before the recorder ran.
            var snapshot = supervisor.Snapshot.Single(); Assert.Equal(Phase.Fatal, snapshot.Runtime.Phase); Assert.Equal(4321, snapshot.UnresolvedPid); Assert.Contains("4321", snapshot.Runtime.Error); Assert.Equal(CoreErrorCodes.UnresolvedProcess, snapshot.Runtime.ErrorCode); Assert.NotNull(snapshot.Runtime.ErrorArguments); Assert.Equal(["4321"], snapshot.Runtime.ErrorArguments);
            var blocked = await Assert.ThrowsAsync<LocalizedCoreException>(() => supervisor.SendAsync(service.Id, Signal.Start)); Assert.Contains("4321", blocked.Message); Assert.Equal(CoreErrorCodes.UnresolvedProcess, blocked.Code); Assert.Equal(["4321"], blocked.Arguments);
            await supervisor.SendAsync(service.Id, Signal.ClearFailure); Assert.Null(supervisor.Snapshot.Single().UnresolvedPid);
            await supervisor.SendAsync(service.Id, Signal.Start); await SupervisorFixture.Until(() => host.Runs.Length == 1 && host.Runs[0].Activated);
        }
        finally { Directory.Delete(root, true); }
    }


    [Fact] // S7
    public async Task DeletingAnUnknownProgramIsANoOp()
    {
        var root = SupervisorFixture.Temp(); try
        {
            var store = new MemoryStore(); await using var supervisor = new Supervisor(store, new FakeHost(store), new ActorClock(), root); await supervisor.InitializeAsync();
            await supervisor.DeleteAsync(Guid.NewGuid());
        }
        finally { Directory.Delete(root, true); }
    }
}
