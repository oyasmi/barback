using Barback.Core;

namespace Barback.Core.Tests;

/// <summary>Wall clock frozen so a deadline is due only when a test advances it.</summary>
internal sealed class ActorClock : IClock
{
    public ClockReading Now => new(10, 10, DateTimeOffset.UtcNow);
}

internal sealed class ManualClock : IClock
{
    public double Seconds = 10;
    public ClockReading Now => new(Seconds, Seconds, DateTimeOffset.UtcNow);
}

/// <summary>In-memory store. Write failures are injected; version conflicts stay <see cref="IOException"/> unless a test sets <see cref="SaveFailure"/>.</summary>
internal sealed class MemoryStore : IStore
{
    public List<ProgramConfig> Configs = [];
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, RunRecord> records = [];
    public RunRecord[] Runs => records.Values.ToArray();
    public Dictionary<Guid, RuntimeState> Runtime = [];
    public bool FailWrites;
    public bool FailIdentify;
    public Exception? SaveFailure;
    public bool Interrupted;
    public TaskCompletionSource? SaveHold;
    public bool SaveEntered;

    public Task<IReadOnlyList<ProgramConfig>> LoadProgramsAsync() => Task.FromResult<IReadOnlyList<ProgramConfig>>(Configs.ToArray());

    public async Task<ProgramConfig> SaveAsync(ProgramConfig config, long expected)
    {
        SaveEntered = true;
        if (SaveHold is not null) await SaveHold.Task;
        if (SaveFailure is not null) throw SaveFailure;
        if (FailWrites) throw new IOException("disk full");
        var current = Configs.SingleOrDefault(x => x.Id == config.Id);
        if ((current?.Version ?? 0) != expected) throw new IOException("conflict");
        var next = config with { Version = expected + 1 };
        Configs.RemoveAll(x => x.Id == config.Id);
        Configs.Add(next);
        return next;
    }

    public Task<IReadOnlyList<ProgramConfig>> ImportAsync(IReadOnlyList<ProgramConfig> drafts)
    {
        var items = drafts.Select(c => c with { Version = 1 }).ToArray();
        Configs.AddRange(items);
        return Task.FromResult<IReadOnlyList<ProgramConfig>>(items);
    }

    public Task DeleteAsync(Guid id)
    {
        Configs.RemoveAll(x => x.Id == id);
        return Task.CompletedTask;
    }

    public Task BeginRunAsync(RunRecord run)
    {
        if (FailWrites) throw new IOException("disk full");
        records[run.Id] = run;
        return Task.CompletedTask;
    }

    public Task IdentifyRunAsync(Guid id, int pid, long time)
    {
        if (FailWrites || FailIdentify) throw new IOException("disk full");
        records[id] = records[id] with { Pid = pid, CreationTime = time };
        return Task.CompletedTask;
    }

    public Task EndRunAsync(Guid id, Phase phase, EndReason reason, uint? code)
    {
        if (FailWrites) throw new IOException("disk full");
        if (records.TryGetValue(id, out var run) && run.Ended is null)
            records[id] = run with { Ended = DateTimeOffset.UtcNow, Outcome = phase, Reason = reason, ExitCode = code };
        return Task.CompletedTask;
    }

    public Task SaveRuntimeAsync(Guid id, RuntimeState runtime)
    {
        if (FailWrites) throw new IOException("disk full");
        Runtime[id] = runtime;
        return Task.CompletedTask;
    }

    public Task<IReadOnlyDictionary<Guid, RuntimeState>> LoadRuntimeAsync() =>
        Task.FromResult<IReadOnlyDictionary<Guid, RuntimeState>>(new Dictionary<Guid, RuntimeState>(Runtime));

    public Task<IReadOnlyList<RunRecord>> RunsAsync() => Task.FromResult<IReadOnlyList<RunRecord>>(Runs.ToArray());

    public readonly List<EventRecord> Events = [];
    public Task<IReadOnlyList<EventRecord>> EventsAsync()
    {
        lock (Events) return Task.FromResult<IReadOnlyList<EventRecord>>(Events.ToArray());
    }

    public Task EventAsync(EventRecord record)
    {
        lock (Events) Events.Add(record);
        return Task.CompletedTask;
    }

    public string[] EventTypes
    {
        get { lock (Events) return Events.Select(e => e.Type).ToArray(); }
    }

    public Task<bool> RecoverAsync() => Task.FromResult(Interrupted);
    public Task MarkCleanAsync() => Task.CompletedTask;
    public int Maintained;
    public TaskCompletionSource? MaintainHold;
    public async Task MaintainAsync()
    {
        Interlocked.Increment(ref Maintained);
        if (MaintainHold is not null) await MaintainHold.Task;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

internal sealed class FakeRun(Guid id) : IProcessRun
{
    public Guid Id => id;
    public int Pid => 42;
    public long CreationTime => 100;
    public readonly TaskCompletionSource<uint> End = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Task<uint> Exit => End.Task;
    public bool Activated, Cleaned, Disposed;
    public int CleanupFailures;
    public bool FailActivate;

    public Task ActivateAsync(CancellationToken token)
    {
        if (FailActivate) throw new InvalidOperationException("resume failed");
        Activated = true;
        return Task.CompletedTask;
    }

    public Task RequestBreakAsync(CancellationToken token) => Task.CompletedTask;

    public Task<bool> CleanAsync(CancellationToken token)
    {
        if (CleanupFailures-- > 0) throw new IOException("cleanup unavailable");
        Cleaned = true;
        End.TrySetResult(0xC000013A);
        return Task.FromResult(true);
    }

    public ValueTask DisposeAsync()
    {
        Disposed = true;
        End.TrySetResult(0xC000013A);
        return ValueTask.CompletedTask;
    }
}

internal sealed class FakeHost(MemoryStore store) : IProcessHost
{
    private readonly System.Collections.Concurrent.ConcurrentQueue<FakeRun> created = [];
    public FakeRun[] Runs => created.ToArray();
    public TaskCompletionSource? Hold;
    public int CleanupFailures;
    public bool FailActivate;
    public long? LastRunOutputLimit;
    public bool Alive;
    public Exception? LaunchBlocked;

    public async Task<IProcessRun> PrepareAsync(Guid id, LaunchSpec launch, string path, Action<long> loss, long? limit, CancellationToken token)
    {
        LastRunOutputLimit = limit;
        Assert.Contains(store.Runs, r => r.Id == id);
        var run = new FakeRun(id) { CleanupFailures = CleanupFailures, FailActivate = FailActivate };
        created.Enqueue(run);
        if (Hold is not null) await Hold.Task.WaitAsync(token);
        return run;
    }

    public void EnsureCanLaunch()
    {
        if (LaunchBlocked is not null) throw LaunchBlocked;
    }

    public bool IsSameProcessAlive(int pid, long time) => Alive;
}

internal static class SupervisorFixture
{
    public static async Task Until(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException();
            await Task.Delay(10);
        }
    }

    public static ProgramConfig Config(string root, ProgramKind kind = ProgramKind.Service) => new()
    {
        Name = "test",
        Kind = kind,
        Launch = new() { Executable = Path.Combine(root, "fixture.exe"), WorkingDirectory = root, StopMode = StopMode.TerminateJob },
        Policy = new() { Autostart = false, StartSeconds = 0, Restart = RestartPolicy.Never }
    };

    public static string Temp()
    {
        var root = Path.Combine(Path.GetTempPath(), "barback-actor-" + Guid.NewGuid());
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "fixture.exe"), "");
        return root;
    }
}
