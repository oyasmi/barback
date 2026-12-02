using Barback.Core;
namespace Barback.Core.Tests;

public class SupervisorLifecycleTests
{
    [Fact]
    public async Task PublishedRunConfigurationRemainsOriginalAfterEditing()
    {
        var root = SupervisorFixture.Temp(); try
        {
            var store = new MemoryStore(); var config = SupervisorFixture.Config(root); store.Configs.Add(config); var host = new FakeHost(store);
            await using var supervisor = new Supervisor(store, host, new ActorClock(), root);
            await supervisor.InitializeAsync(); await supervisor.SendAsync(config.Id, Signal.Start);
            await SupervisorFixture.Until(() => host.Runs.Any(r => r.Activated));
            await supervisor.SaveAsync(config with { Name = "renamed", Launch = config.Launch with { EncodingCodePage = 1200 } }, 0);
            var snapshot = supervisor.Snapshot.Single();
            Assert.Equal(1200, snapshot.Config.Launch.EncodingCodePage);
            Assert.Equal(65001, snapshot.RunConfig!.Launch.EncodingCodePage);
            Assert.Equal("test", snapshot.RunConfig.Name);
            await supervisor.SendAsync(config.Id, Signal.Force);
            await SupervisorFixture.Until(() => !supervisor.Snapshot.Single().Runtime.Active);
            Assert.Null(supervisor.Snapshot.Single().RunConfig);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task FailedIdentityCommitAndCleanupExceptionRetainOwnershipForRetry()
    {
        var root = SupervisorFixture.Temp(); try
        {
            var store = new MemoryStore { FailIdentify = true }; var config = SupervisorFixture.Config(root); store.Configs.Add(config); var host = new FakeHost(store) { CleanupFailures = 1 };
            await using var supervisor = new Supervisor(store, host, new ActorClock(), root); await supervisor.InitializeAsync(); await supervisor.SendAsync(config.Id, Signal.Start);
            await SupervisorFixture.Until(() => supervisor.Snapshot.Single().Runtime.CleanupFailed);
            Assert.False(host.Runs[0].Activated); Assert.False(host.Runs[0].Disposed);
            await supervisor.SendAsync(config.Id, Signal.Force); await SupervisorFixture.Until(() => supervisor.Snapshot.Single().Runtime.Phase == Phase.Stopped);
            Assert.True(host.Runs[0].Cleaned); Assert.True(host.Runs[0].Disposed);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task StopDuringPrepareNeverResumesTarget()
    {
        var root = SupervisorFixture.Temp(); try
        {
            var store = new MemoryStore(); var config = SupervisorFixture.Config(root); store.Configs.Add(config); var host = new FakeHost(store) { Hold = new(TaskCreationOptions.RunContinuationsAsynchronously) };
            await using var supervisor = new Supervisor(store, host, new ActorClock(), root); await supervisor.InitializeAsync(); await supervisor.SendAsync(config.Id, Signal.Start); await SupervisorFixture.Until(() => host.Runs.Length == 1);
            await supervisor.SendAsync(config.Id, Signal.Stop); host.Hold.SetResult(); await SupervisorFixture.Until(() => supervisor.Snapshot.Single().Runtime.Phase == Phase.Stopped);
            Assert.False(host.Runs[0].Activated); Assert.True(host.Runs[0].Cleaned); Assert.True(host.Runs[0].Disposed); await SupervisorFixture.Until(() => store.Runs.Single().Ended is not null); Assert.Equal(EndReason.UserStop, store.Runs.Single().Reason);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task DuplicateOneShotStartReturnsSameRunAndStopWorksWhenStoreFails()
    {
        var root = SupervisorFixture.Temp(); try
        {
            var store = new MemoryStore(); var config = SupervisorFixture.Config(root, ProgramKind.Oneshot); store.Configs.Add(config); var host = new FakeHost(store);
            await using var supervisor = new Supervisor(store, host, new ActorClock(), root); await supervisor.InitializeAsync();
            await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => supervisor.SendAsync(config.Id, Signal.Start))); await SupervisorFixture.Until(() => host.Runs.Any(r => r.Activated)); Assert.Single(host.Runs); Assert.Single(store.Runs);
            store.FailWrites = true; await supervisor.SendAsync(config.Id, Signal.Stop); await SupervisorFixture.Until(() => supervisor.Snapshot.Single().Runtime.Phase == Phase.Cancelled); Assert.True(host.Runs[0].Cleaned); await SupervisorFixture.Until(() => supervisor.StorageError is not null);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task FailedSaveDoesNotStopActiveRunAndSuccessfulRestartUsesNewestVersion()
    {
        var root = SupervisorFixture.Temp(); try
        {
            var store = new MemoryStore(); var config = SupervisorFixture.Config(root) with { Version = 1 }; store.Configs.Add(config); var host = new FakeHost(store);
            await using var supervisor = new Supervisor(store, host, new ActorClock(), root); await supervisor.InitializeAsync(); await supervisor.SendAsync(config.Id, Signal.Start); await SupervisorFixture.Until(() => host.Runs.Any(r => r.Activated));
            store.FailWrites = true; await Assert.ThrowsAsync<IOException>(() => supervisor.SaveAsync(config with { Name = "changed" }, 1)); Assert.False(host.Runs[0].Cleaned);
            store.FailWrites = false; await supervisor.SaveAsync(config with { Name = "changed" }, 1); await supervisor.SendAsync(config.Id, Signal.Restart); await SupervisorFixture.Until(() => host.Runs.Length == 2 && host.Runs[1].Activated);
            Assert.True(host.Runs[0].Cleaned); Assert.Equal(2, supervisor.Snapshot.Single().Runtime.ConfigVersion); await supervisor.ShutdownAsync(TimeSpan.FromSeconds(1));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task CancelBatchBeforeQueuedHandshakesStart()
    {
        var root = SupervisorFixture.Temp(); try
        {
            var store = new MemoryStore(); for (int i = 0; i < 7; i++) store.Configs.Add(SupervisorFixture.Config(root) with { Name = "test" + i }); var host = new FakeHost(store) { Hold = new(TaskCreationOptions.RunContinuationsAsynchronously) };
            await using var supervisor = new Supervisor(store, host, new ActorClock(), root); await supervisor.InitializeAsync(); await supervisor.BatchAsync(Signal.Start); await SupervisorFixture.Until(() => host.Runs.Length == 4);
            await supervisor.BatchAsync(Signal.Stop); host.Hold.SetResult(); await SupervisorFixture.Until(() => supervisor.Snapshot.All(x => !x.Runtime.Active)); Assert.Equal(4, host.Runs.Length); Assert.All(host.Runs, r => Assert.False(r.Activated));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task BlockedConfigurationSaveDoesNotBlockStop()
    {
        var root = SupervisorFixture.Temp(); try
        {
            var store = new MemoryStore(); var config = SupervisorFixture.Config(root); store.Configs.Add(config); var host = new FakeHost(store);
            await using var supervisor = new Supervisor(store, host, new ActorClock(), root); await supervisor.InitializeAsync(); await supervisor.SendAsync(config.Id, Signal.Start); await SupervisorFixture.Until(() => host.Runs.Any(r => r.Activated));
            store.SaveHold = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var saving = supervisor.SaveAsync(config with { Name = "new" }, 0); await SupervisorFixture.Until(() => store.SaveEntered);
            await supervisor.SendAsync(config.Id, Signal.Stop).WaitAsync(TimeSpan.FromMilliseconds(500)); await SupervisorFixture.Until(() => host.Runs[0].Cleaned);
            Assert.False(saving.IsCompleted); store.SaveHold.SetResult(); await saving;
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact] // F1
    public async Task StoppingQueuedStartDoesNotRelaunchProgramInStartGate()
    {
        var root = SupervisorFixture.Temp(); try
        {
            var store = new MemoryStore();
            var a = SupervisorFixture.Config(root) with { Name = "a", Policy = new() { Autostart = false, StartSeconds = 5, Restart = RestartPolicy.Never } };
            var held = Enumerable.Range(0, 4).Select(i => SupervisorFixture.Config(root) with { Name = "held" + i }).ToArray();
            var queued = SupervisorFixture.Config(root) with { Name = "queued" };
            store.Configs.Add(a); store.Configs.AddRange(held); store.Configs.Add(queued);
            var host = new FakeHost(store);
            await using var supervisor = new Supervisor(store, host, new ActorClock(), root); await supervisor.InitializeAsync();
            await supervisor.SendAsync(a.Id, Signal.Start); await SupervisorFixture.Until(() => host.Runs.Length == 1 && host.Runs[0].Activated);
            Assert.Equal(Phase.Starting, supervisor.Snapshot.Single(s => s.Config.Id == a.Id).Runtime.Phase); // inside startSeconds gate
            host.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
            foreach (var h in held) await supervisor.SendAsync(h.Id, Signal.Start); // occupy all four startup slots
            await SupervisorFixture.Until(() => host.Runs.Length == 5);
            await supervisor.SendAsync(queued.Id, Signal.Start);
            await supervisor.SendAsync(queued.Id, Signal.Stop);
            host.Hold.SetResult();
            await Task.Delay(1000);
            var aRun = supervisor.Snapshot.Single(s => s.Config.Id == a.Id).Runtime.RunId;
            var count = host.Runs.Count(r => r.Id == aRun);
            foreach (var r in host.Runs) await r.DisposeAsync(); // unblock orphaned observers before the supervisor is disposed
            Assert.Equal(1, count);
        }
        finally { Directory.Delete(root, true); }
    }


    [Fact] // F1
    public async Task CancellingOneQueuedStartStartsExactlyTheRemainingPrograms()
    {
        var root = SupervisorFixture.Temp(); try
        {
            var store = new MemoryStore(); var configs = Enumerable.Range(0, 7).Select(i => SupervisorFixture.Config(root) with { Name = "p" + i, Priority = 10 + i }).ToArray(); store.Configs.AddRange(configs);
            var host = new FakeHost(store) { Hold = new(TaskCreationOptions.RunContinuationsAsynchronously) };
            await using var supervisor = new Supervisor(store, host, new ActorClock(), root); await supervisor.InitializeAsync();
            await supervisor.BatchAsync(Signal.Start); await SupervisorFixture.Until(() => host.Runs.Length == 4);
            await supervisor.SendAsync(configs[5].Id, Signal.Stop); // queued, never prepared
            host.Hold.SetResult(); await SupervisorFixture.Until(() => host.Runs.Length == 6 && host.Runs.All(r => r.Activated));
            await Task.Delay(200);
            var programs = host.Runs.Select(r => store.Runs.Single(x => x.Id == r.Id).ProgramId).ToArray();
            Assert.Equal(6, programs.Length); Assert.Equal(6, programs.Distinct().Count()); Assert.DoesNotContain(configs[5].Id, programs);
            Assert.Equal(configs.Take(4).Select(c => c.Id).Order(), programs.Take(4).Order());
            Assert.Equal(new[] { configs[4].Id, configs[6].Id }.Order(), programs.Skip(4).Order()); // later starts race for freed slots; only membership is deterministic
        }
        finally { Directory.Delete(root, true); }
    }


    [Theory] // F7
    [InlineData(ProgramKind.Service, null)]
    [InlineData(ProgramKind.Oneshot, 50L * 1024 * 1024)]
    public async Task OnlyOneShotRunsGetAnOutputLimit(ProgramKind kind, long? expected)
    {
        var root = SupervisorFixture.Temp(); try
        {
            var store = new MemoryStore(); var config = SupervisorFixture.Config(root, kind); store.Configs.Add(config); var host = new FakeHost(store);
            await using var supervisor = new Supervisor(store, host, new ActorClock(), root); await supervisor.InitializeAsync(); await supervisor.SendAsync(config.Id, Signal.Start);
            await SupervisorFixture.Until(() => host.Runs.Any(r => r.Activated)); Assert.Equal(expected, host.LastRunOutputLimit);
        }
        finally { Directory.Delete(root, true); }
    }


    [Fact]
    public async Task CleanupCanBeRetriedRepeatedlyAfterNaturalExit()
    {
        var root = SupervisorFixture.Temp(); try
        {
            var store = new MemoryStore(); var config = SupervisorFixture.Config(root); store.Configs.Add(config); var host = new FakeHost(store) { CleanupFailures = 2 };
            await using var supervisor = new Supervisor(store, host, new ActorClock(), root); await supervisor.InitializeAsync(); await supervisor.SendAsync(config.Id, Signal.Start);
            await SupervisorFixture.Until(() => host.Runs.Any(r => r.Activated));
            host.Runs[0].End.TrySetResult(1); // natural exit; the automatic cleanup fails
            await SupervisorFixture.Until(() => supervisor.Snapshot.Single().Runtime.CleanupFailed);
            await supervisor.SendAsync(config.Id, Signal.Force); // first retry fails as well
            await SupervisorFixture.Until(() => host.Runs[0].CleanupFailures == 0); await Task.Delay(200); // both failed attempts have been applied
            Assert.True(supervisor.Snapshot.Single().Runtime.CleanupFailed); Assert.False(host.Runs[0].Cleaned);
            await supervisor.SendAsync(config.Id, Signal.Force); // the second retry must still reach the run
            await SupervisorFixture.Until(() => !supervisor.Snapshot.Single().Runtime.Active);
            Assert.True(host.Runs[0].Cleaned); Assert.True(host.Runs[0].Disposed);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task BackoffRelaunchesWhenItsDeadlineArrivesWithoutPolling()
    {
        var root = SupervisorFixture.Temp(); try
        {
            var store = new MemoryStore(); var config = SupervisorFixture.Config(root) with { Policy = new() { Autostart = false, StartSeconds = 0, Restart = RestartPolicy.Always, BackoffBaseSeconds = 0.2 } };
            store.Configs.Add(config); var host = new FakeHost(store); var clock = new ManualClock();
            await using var supervisor = new Supervisor(store, host, clock, root); await supervisor.InitializeAsync(); await supervisor.SendAsync(config.Id, Signal.Start);
            await SupervisorFixture.Until(() => host.Runs.Any(r => r.Activated));
            host.Runs[0].End.TrySetResult(1);
            await SupervisorFixture.Until(() => supervisor.Snapshot.Single().Runtime.Phase == Phase.Backoff);
            await Task.Delay(500); Assert.Single(host.Runs); // the clock has not advanced: the deadline is not due
            clock.Seconds += 1; // the next armed check sees the deadline as due
            await SupervisorFixture.Until(() => host.Runs.Length == 2 && host.Runs[1].Activated);
        }
        finally { Directory.Delete(root, true); }
    }
}
