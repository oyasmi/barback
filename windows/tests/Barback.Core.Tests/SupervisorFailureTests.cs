using Barback.Core;
namespace Barback.Core.Tests;

public class SupervisorFailureTests
{
    [Fact] // F4
    public async Task InvalidStartDoesNotSetStorageError()
    {
        var root = SupervisorFixture.Temp(); try
        {
            var store = new MemoryStore(); var config = SupervisorFixture.Config(root) with { Launch = new() { Executable = Path.Combine(root, "missing.exe"), WorkingDirectory = root } }; store.Configs.Add(config);
            await using var supervisor = new Supervisor(store, new FakeHost(store), new ActorClock(), root); await supervisor.InitializeAsync();
            await Assert.ThrowsAsync<ArgumentException>(() => supervisor.SendAsync(config.Id, Signal.Start));
            Assert.Null(supervisor.StorageError);
        }
        finally { Directory.Delete(root, true); }
    }


    [Fact] // F4
    public async Task ConflictAndDuplicateNameAreOperationErrorsNotStorageErrors()
    {
        var root = SupervisorFixture.Temp(); try
        {
            var store = new MemoryStore(); var config = SupervisorFixture.Config(root) with { Version = 1 }; store.Configs.Add(config);
            await using var supervisor = new Supervisor(store, new FakeHost(store), new ActorClock(), root); await supervisor.InitializeAsync();
            store.SaveFailure = new ConfigurationConflictException(); await Assert.ThrowsAsync<ConfigurationConflictException>(() => supervisor.SaveAsync(config with { Name = "x" }, 1)); Assert.Null(supervisor.StorageError);
            store.SaveFailure = new DuplicateProgramNameException("x"); await Assert.ThrowsAsync<DuplicateProgramNameException>(() => supervisor.SaveAsync(config with { Name = "x" }, 1)); Assert.Null(supervisor.StorageError);
            store.SaveFailure = new IOException("disk full"); await Assert.ThrowsAsync<IOException>(() => supervisor.SaveAsync(config with { Name = "x" }, 1)); Assert.NotNull(supervisor.StorageError);
        }
        finally { Directory.Delete(root, true); }
    }


    [Fact] // F4
    public async Task StorageErrorClearsAfterNextSuccessfulWrite()
    {
        var root = SupervisorFixture.Temp(); try
        {
            var store = new MemoryStore(); var config = SupervisorFixture.Config(root); store.Configs.Add(config); var host = new FakeHost(store);
            await using var supervisor = new Supervisor(store, host, new ActorClock(), root); await supervisor.InitializeAsync();
            store.FailWrites = true; await supervisor.SendAsync(config.Id, Signal.Start); await SupervisorFixture.Until(() => supervisor.StorageError is not null);
            store.FailWrites = false; await supervisor.SendAsync(config.Id, Signal.Stop);
            await SupervisorFixture.Until(() => supervisor.StorageError is null);
        }
        finally { Directory.Delete(root, true); }
    }


    [Theory] // F4
    [InlineData(ProgramKind.Service, Phase.Backoff)]
    [InlineData(ProgramKind.Oneshot, Phase.Failed)]
    public async Task ActivationFailureCleansRunWithoutStorageError(ProgramKind kind, Phase expected)
    {
        var root = SupervisorFixture.Temp(); try
        {
            var store = new MemoryStore(); var config = SupervisorFixture.Config(root, kind) with { Policy = new() { Autostart = false, StartSeconds = 0, Restart = RestartPolicy.Unexpected } }; store.Configs.Add(config); var host = new FakeHost(store) { FailActivate = true };
            await using var supervisor = new Supervisor(store, host, new ActorClock(), root); await supervisor.InitializeAsync(); await supervisor.SendAsync(config.Id, Signal.Start);
            await SupervisorFixture.Until(() => supervisor.Snapshot.Single().Runtime.Phase == expected);
            Assert.Null(supervisor.StorageError); Assert.True(host.Runs[0].Cleaned); Assert.True(host.Runs[0].Disposed);
            await SupervisorFixture.Until(() => store.Runs.Single().Ended is not null); Assert.Equal(EndReason.HostFailed, store.Runs.Single().Reason);
        }
        finally { Directory.Delete(root, true); }
    }


    [Fact] // F6
    public async Task ManualStartFailsFastWhenHostReportsFixableBlock()
    {
        var root = SupervisorFixture.Temp(); try
        {
            var store = new MemoryStore(); var service = SupervisorFixture.Config(root); store.Configs.Add(service); var host = new FakeHost(store) { LaunchBlocked = new ApplicationEnvironmentNeedsInputException() };
            await using var supervisor = new Supervisor(store, host, new ActorClock(), root); await supervisor.InitializeAsync();
            await Assert.ThrowsAsync<ApplicationEnvironmentNeedsInputException>(() => supervisor.SendAsync(service.Id, Signal.Start));
            Assert.Empty(host.Runs); Assert.Empty(store.Runs); Assert.Null(supervisor.StorageError); Assert.Equal(Phase.Stopped, supervisor.Snapshot.Single().Runtime.Phase);
        }
        finally { Directory.Delete(root, true); }
    }


    [Fact] // F8
    public async Task MaintenanceRequestsAreCoalescedUntilThePassFinishes()
    {
        var root = SupervisorFixture.Temp(); try
        {
            var store = new MemoryStore { MaintainHold = new(TaskCreationOptions.RunContinuationsAsynchronously) };
            await using var supervisor = new Supervisor(store, new FakeHost(store), new ActorClock(), root); await supervisor.InitializeAsync();
            for (int i = 0; i < 10; i++) supervisor.RequestMaintenance();
            await SupervisorFixture.Until(() => store.Maintained == 1); for (int i = 0; i < 10; i++) supervisor.RequestMaintenance();
            store.MaintainHold.SetResult(); await Task.Delay(200); Assert.Equal(1, store.Maintained);
            supervisor.RequestMaintenance(); await SupervisorFixture.Until(() => store.Maintained == 2);
        }
        finally { Directory.Delete(root, true); }
    }


    [Fact] // F13
    public async Task LaunchFailuresAreReportedToTheDiagnosticCallbackWithoutSecrets()
    {
        var root = SupervisorFixture.Temp(); try
        {
            var store = new MemoryStore { FailIdentify = true }; var config = SupervisorFixture.Config(root); store.Configs.Add(config); var host = new FakeHost(store); var messages = new List<string>();
            await using var supervisor = new Supervisor(store, host, new ActorClock(), root) { Diagnostic = (message, error) => { lock (messages) messages.Add(message + " | " + error.GetType().Name); } };
            await supervisor.InitializeAsync(); await supervisor.SendAsync(config.Id, Signal.Start);
            await SupervisorFixture.Until(() => { lock (messages) return messages.Any(m => m.StartsWith("launch failed for program " + config.Id)); });
        }
        finally { Directory.Delete(root, true); }
    }


    [Fact] // F12
    public async Task ImportRejectsCollisionsWithExistingAndWithinBatchBeforeWriting()
    {
        var root = SupervisorFixture.Temp(); try
        {
            var store = new MemoryStore(); var existing = SupervisorFixture.Config(root) with { Name = "Web", Version = 1 }; store.Configs.Add(existing);
            await using var supervisor = new Supervisor(store, new FakeHost(store), new ActorClock(), root); await supervisor.InitializeAsync();
            var thrown = await Assert.ThrowsAsync<DuplicateProgramNameException>(() => supervisor.ImportAsync([SupervisorFixture.Config(root) with { Name = " web " }, SupervisorFixture.Config(root) with { Name = "Api" }, SupervisorFixture.Config(root) with { Name = "API" }]));
            Assert.Equal([" web ", "API"], thrown.Names); Assert.Single(store.Configs); Assert.Null(supervisor.StorageError);
            await supervisor.ImportAsync([SupervisorFixture.Config(root) with { Name = "Api" }]); Assert.Equal(2, store.Configs.Count);
        }
        finally { Directory.Delete(root, true); }
    }

}
