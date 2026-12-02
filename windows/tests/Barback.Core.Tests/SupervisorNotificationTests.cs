using Barback.Core;
namespace Barback.Core.Tests;

public class SupervisorNotificationTests
{
    [Fact] // F14
    public async Task UserForceAndGraceExpiryAreRecordedWithoutNotification()
    {
        var root = SupervisorFixture.Temp(); try
        {
            var store = new MemoryStore(); var service = SupervisorFixture.Config(root); store.Configs.Add(service); var host = new FakeHost(store); var attention = new List<EventRecord>();
            await using var supervisor = new Supervisor(store, host, new ActorClock(), root); supervisor.Attention += e => { lock (attention) attention.Add(e); };
            await supervisor.InitializeAsync(); await supervisor.SendAsync(service.Id, Signal.Start); await SupervisorFixture.Until(() => host.Runs.Any(r => r.Activated));
            await supervisor.SendAsync(service.Id, Signal.Force); await SupervisorFixture.Until(() => supervisor.Snapshot.Single().Runtime.Phase == Phase.Stopped);
            await SupervisorFixture.Until(() => store.EventTypes.Contains("ForcedStop")); Assert.Empty(attention);
        }
        finally { Directory.Delete(root, true); }
    }


    [Fact] // F14
    public async Task OneShotFailureNotifiesWithCodeWhileRunEndedStaysTheOnlyStoredRecord()
    {
        var root = SupervisorFixture.Temp(); try
        {
            var store = new MemoryStore(); var job = SupervisorFixture.Config(root, ProgramKind.Oneshot); store.Configs.Add(job); var host = new FakeHost(store); var attention = new List<EventRecord>();
            await using var supervisor = new Supervisor(store, host, new ActorClock(), root); supervisor.Attention += e => { lock (attention) attention.Add(e); };
            await supervisor.InitializeAsync(); await supervisor.SendAsync(job.Id, Signal.Start); await SupervisorFixture.Until(() => host.Runs.Any(r => r.Activated));
            host.Runs[0].End.TrySetResult(7); await SupervisorFixture.Until(() => supervisor.Snapshot.Single().Runtime.Phase == Phase.Failed);
            await SupervisorFixture.Until(() => store.EventTypes.Contains("RunEnded"));
            lock (attention) { var notice = Assert.Single(attention); Assert.Equal("RunFailed", notice.Type); Assert.Equal(7u, notice.ExitCode); Assert.Equal(job.Id, notice.ProgramId); }
            Assert.DoesNotContain("RunFailed", store.EventTypes);
        }
        finally { Directory.Delete(root, true); }
    }


    [Fact] // F14
    public async Task UnconfirmedCleanupIsRecordedAndNotifies()
    {
        var root = SupervisorFixture.Temp(); try
        {
            var store = new MemoryStore(); var service = SupervisorFixture.Config(root); store.Configs.Add(service); var host = new FakeHost(store) { CleanupFailures = 1 }; var attention = new List<EventRecord>();
            await using var supervisor = new Supervisor(store, host, new ActorClock(), root); supervisor.Attention += e => { lock (attention) attention.Add(e); };
            await supervisor.InitializeAsync(); await supervisor.SendAsync(service.Id, Signal.Start); await SupervisorFixture.Until(() => host.Runs.Any(r => r.Activated));
            await supervisor.SendAsync(service.Id, Signal.Stop); await SupervisorFixture.Until(() => supervisor.Snapshot.Single().Runtime.CleanupFailed);
            await SupervisorFixture.Until(() => store.EventTypes.Contains("CleanupFailed")); lock (attention) Assert.Contains(attention, e => e.Type == "CleanupFailed");
            await supervisor.SendAsync(service.Id, Signal.Force); await SupervisorFixture.Until(() => supervisor.Snapshot.Single().Runtime.Phase == Phase.Stopped);
        }
        finally { Directory.Delete(root, true); }
    }


    [Fact] // F14
    public async Task NoNotificationsWhileExiting()
    {
        var root = SupervisorFixture.Temp(); try
        {
            var store = new MemoryStore(); var service = SupervisorFixture.Config(root); store.Configs.Add(service); var host = new FakeHost(store) { CleanupFailures = 1 }; var attention = new List<EventRecord>();
            await using var supervisor = new Supervisor(store, host, new ActorClock(), root); supervisor.Attention += e => { lock (attention) attention.Add(e); };
            await supervisor.InitializeAsync(); await supervisor.SendAsync(service.Id, Signal.Start); await SupervisorFixture.Until(() => host.Runs.Any(r => r.Activated));
            await supervisor.ShutdownAsync(TimeSpan.FromSeconds(1)); await SupervisorFixture.Until(() => store.EventTypes.Contains("CleanupFailed"));
            lock (attention) Assert.Empty(attention);
        }
        finally { Directory.Delete(root, true); }
    }

}
