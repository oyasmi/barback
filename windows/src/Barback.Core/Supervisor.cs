using System.Threading.Channels;
namespace Barback.Core;

/// <summary>The only writer of runtime state. Native startup and cleanup never block the actor.</summary>
public sealed class Supervisor : IAsyncDisposable
{
    private sealed record Request(Func<Task> Action, TaskCompletionSource? Completion = null, bool PublishAfter = true);
    private readonly Channel<Request> queue = Channel.CreateUnbounded<Request>(new() { SingleReader = true });
    private readonly Dictionary<Guid, ProgramConfig> configs = [];
    private readonly Dictionary<Guid, ProgramConfig> runConfigs = [];
    private readonly Dictionary<Guid, RuntimeState> states = [];
    private readonly Dictionary<Guid, IProcessRun> runs = [];
    private readonly HashSet<Guid> cleaning = [];
    private readonly Channel<Func<Task>> storageQueue = Channel.CreateUnbounded<Func<Task>>(new() { SingleReader = true });
    private readonly Task storageLoop;
    private readonly HashSet<Guid> deleting = [];
    private readonly Dictionary<Guid, (int Pid, long Time)> unresolved = [];
    private readonly IStore store;
    private readonly IProcessHost host;
    private readonly IClock clock;
    private readonly string logRoot;
    private readonly CancellationTokenSource lifetime = new();
    private readonly Task loop;
    private readonly Task ticker;
    private volatile ProgramSnapshot[] snapshot = [];
    private readonly List<Task> workers = [];
    private bool exiting;
    private string? publishedStorageError;
    private int startupSlots;
    private int tickQueued;
    private readonly Queue<(Guid Id, Guid RunId)> pendingStarts = [];
    private readonly HashSet<Guid> preparing = [];
    private volatile string? storageError;
    public event Action? Changed;
    public event Action<EventRecord>? Attention;
    public IReadOnlyList<ProgramSnapshot> Snapshot => snapshot;
    public string? StorageError { get => storageError; private set => storageError = value; }
    public Action<string, Exception>? Diagnostic { get; set; }
    public Supervisor(IStore store, IProcessHost host, IClock clock, string logRoot)
    {
        this.store = store; this.host = host; this.clock = clock; this.logRoot = logRoot;
        loop = Task.Run(ConsumeAsync); ticker = Task.Run(TickAsync); storageLoop = Task.Run(ConsumeStorageAsync);
    }
    private Task Enqueue(Func<Task> action, bool publishAfter = true)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!queue.Writer.TryWrite(new(action, done, publishAfter))) done.SetException(new ObjectDisposedException(nameof(Supervisor)));
        return done.Task;
    }
    private void Post(Func<Task> action) => queue.Writer.TryWrite(new(action));
    private async Task ConsumeAsync()
    {
        await foreach (var r in queue.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            try { await r.Action().ConfigureAwait(false); if (r.PublishAfter) Publish(); r.Completion?.SetResult(); }
            catch (Exception ex)
            {
                // Operation failures belong to the caller. Only the storage paths publish StorageError.
                if (r.Completion is null) ReportInternalError(ex);
                if (r.PublishAfter) Publish(); r.Completion?.SetException(ex);
            }
        }
    }
    private void Report(string message, Exception ex) { try { Diagnostic?.Invoke(message, ex); } catch { /* diagnostics must not break supervision */ } }
    private void ReportInternalError(Exception ex)
    {
        Report("supervisor request failed", ex);
        try { Record("InternalError", null, null, ex.Message); } catch { }
    }
    private static bool IsStorageFailure(Exception ex) => ex is IOException or UnauthorizedAccessException or System.Data.Common.DbException;
    private async Task ReportStorageFailureAsync(Exception ex)
    {
        if (IsStorageFailure(ex)) await Enqueue(() => { StorageError = ex.Message; return Task.CompletedTask; }).ConfigureAwait(false);
    }
    /// <summary>History budget of a one-shot run; services are bounded by their rotation settings instead.</summary>
    public const long OneshotOutputLimit = 50L * 1024 * 1024;
    private static string UnresolvedMessage(int pid) => $"Previous process (PID {pid}) may still be running; verify before retrying.";
    private void Publish()
    {
        var next = configs.Values.OrderBy(c => c.Priority).ThenBy(c => c.NameKey).ThenBy(c => c.Id)
            .Select(c => new ProgramSnapshot(c, states.GetValueOrDefault(c.Id) ?? new(), states.GetValueOrDefault(c.Id)?.Active == true ? runConfigs.GetValueOrDefault(c.Id) : null, unresolved.TryGetValue(c.Id, out var identity) ? identity.Pid : null)).ToArray();
        if (!snapshot.SequenceEqual(next) || publishedStorageError != StorageError)
        {
            snapshot = next; publishedStorageError = StorageError;
            try { Changed?.Invoke(); } catch (Exception ex) { Report("snapshot listener failed", ex); }
        }
        ScheduleNextTick();
    }
    public Task InitializeAsync() => Enqueue(async () =>
    {
        foreach (var c in await store.LoadProgramsAsync().ConfigureAwait(false)) { configs[c.Id] = c; states[c.Id] = new(); }
        var saved = await store.LoadRuntimeAsync().ConfigureAwait(false); var oldRuns = await store.UnfinishedRunsAsync().ConfigureAwait(false);
        bool interrupted = await store.RecoverAsync().ConfigureAwait(false);
        var staleResumeFlags = new List<Guid>();
        foreach (var c in configs.Values)
        {
            var previous = saved.GetValueOrDefault(c.Id) ?? new();
            if (previous.ResumeAfterAppExit) staleResumeFlags.Add(c.Id);
            var restarts = previous.RestartUtc.Where(t => clock.Now.Utc - t < TimeSpan.FromSeconds(c.Policy.StormWindowSeconds) || clock.Now.Utc < t).ToArray();
            // Conservatively retain all recent persisted attempts for a full active-time window.
            states[c.Id] = new()
            {
                Phase = previous.Phase == Phase.Fatal ? Phase.Fatal : previous.Active && c.Kind == ProgramKind.Oneshot ? Phase.Interrupted : Phase.Stopped,
                Generation = previous.Generation,
                Error = previous.Phase == Phase.Fatal ? previous.Error : null,
                ErrorCode = previous.Phase == Phase.Fatal ? previous.ErrorCode : null,
                ErrorArguments = previous.Phase == Phase.Fatal ? previous.ErrorArguments : null,
                Restarts = restarts.Select(_ => clock.Now.Active).ToArray(),
                RestartUtc = restarts
            };
            var remaining = oldRuns.FirstOrDefault(r => r.ProgramId == c.Id && r.Ended is null && r.Pid is int pid && r.CreationTime is long time && host.IsSameProcessAlive(pid, time));
            if (remaining is not null) { var unresolvedPid = remaining.Pid!.Value; unresolved[c.Id] = (unresolvedPid, remaining.CreationTime!.Value); states[c.Id] = states[c.Id] with { Phase = Phase.Fatal, Error = UnresolvedMessage(unresolvedPid), ErrorCode = CoreErrorCodes.UnresolvedProcess, ErrorArguments = [unresolvedPid.ToString(System.Globalization.CultureInfo.InvariantCulture)] }; continue; }
            bool recover = !interrupted || previous.ResumeAfterAppExit || (previous.Phase is Phase.Starting or Phase.Running or Phase.Backoff && previous.StopReason is null);
            if (c.Enabled && c.Policy.Autostart && c.Kind == ProgramKind.Service && recover && previous.Phase != Phase.Fatal)
            {
                // Automatic boot must not reset storm history as explicit manual recovery does.
                var old = states[c.Id];
                if (old.Restarts.Length >= c.Policy.StormLimit) { states[c.Id] = old with { Phase = Phase.Fatal, Error = "Persisted automatic restart storm limit reached.", ErrorCode = CoreErrorCodes.PersistedRestartStormLimit, ErrorArguments = null }; continue; }
                var t = Reducer.Apply(old, new(Signal.Start), c, clock.Now);
                states[c.Id] = t.State with { Restarts = old.Restarts, RestartUtc = old.RestartUtc };
                runConfigs[c.Id] = c; QueueLaunch(c.Id);
            }
        }
        // The one-shot resume marker has been consumed; persist the cleared state so it cannot trigger a later recovery.
        foreach (var id in staleResumeFlags) { var cleared = states[id]; WriteLater(() => store.SaveRuntimeAsync(id, cleared)); }
        if (interrupted) Record("AppInterrupted", null, null, "Previous session ended unexpectedly; one-shot commands were not rerun.", true);
    });
    public async Task SaveAsync(ProgramConfig draft, long expectedVersion)
    {
        var errors = ConfigurationValidator.Validate(draft, false);
        if (errors.Count != 0) throw new ConfigurationValidationException(errors);
        try
        {
            var saved = await store.SaveAsync(draft, expectedVersion).ConfigureAwait(false);
            await Enqueue(() =>
            {
                if (deleting.Contains(saved.Id) || configs.TryGetValue(saved.Id, out var newer) && newer.Version > saved.Version) return Task.CompletedTask;
                configs[saved.Id] = saved; states.TryAdd(saved.Id, new()); StorageError = null;
                Record("ConfigSaved", saved.Id, null, "Configuration saved; active launch snapshots remain unchanged.");
                return Task.CompletedTask;
            }).ConfigureAwait(false);
        }
        catch (Exception ex) { await ReportStorageFailureAsync(ex).ConfigureAwait(false); throw; }
    }
    public async Task ImportAsync(IReadOnlyList<ProgramConfig> drafts)
    {
        var safe = drafts.Select(c => c with { Id = Guid.NewGuid(), Version = 0, Enabled = false, Policy = c.Policy with { Autostart = false } }).ToArray();
        foreach (var c in safe) { var errors = ConfigurationValidator.Validate(c, false); if (errors.Count > 0) throw new ConfigurationValidationException(errors); }
        // Fail with the full list of colliding names before anything is written; the store's unique index stays the last line of defence.
        string[] collisions = [];
        await Enqueue(() =>
        {
            var used = configs.Values.Select(c => c.NameKey).ToHashSet(); var names = new List<string>();
            foreach (var c in safe) if (!used.Add(c.NameKey)) names.Add(c.Name);
            collisions = names.ToArray(); return Task.CompletedTask;
        }, publishAfter: false).ConfigureAwait(false);
        if (collisions.Length > 0) throw new DuplicateProgramNameException(collisions);
        IReadOnlyList<ProgramConfig> saved;
        try { saved = await store.ImportAsync(safe).ConfigureAwait(false); }
        catch (Exception ex) { await ReportStorageFailureAsync(ex).ConfigureAwait(false); throw; }
        await Enqueue(() => { foreach (var c in saved) { configs[c.Id] = c; states[c.Id] = new(); } Record("ConfigImported", null, null, $"Imported disabled drafts: {saved.Count}"); return Task.CompletedTask; }).ConfigureAwait(false);
    }
    public async Task DeleteAsync(Guid id)
    {
        bool exists = false;
        await Enqueue(() =>
        {
            if (!states.TryGetValue(id, out var state)) return Task.CompletedTask; // already gone (deleted elsewhere): nothing to do
            if (state.Active || state.Phase == Phase.Backoff) throw new LocalizedCoreException(CoreErrorCodes.DeleteRequiresStop, "Stop and confirm cleanup before deleting.");
            deleting.Add(id); exists = true; return Task.CompletedTask;
        }, publishAfter: false).ConfigureAwait(false);
        if (!exists) return;
        try { await FlushWritesAsync().ConfigureAwait(false); await store.DeleteAsync(id).ConfigureAwait(false); await Enqueue(() => { configs.Remove(id); states.Remove(id); runConfigs.Remove(id); unresolved.Remove(id); return Task.CompletedTask; }).ConfigureAwait(false); }
        catch (Exception ex) { await ReportStorageFailureAsync(ex).ConfigureAwait(false); throw; }
        finally { await Enqueue(() => { deleting.Remove(id); return Task.CompletedTask; }, publishAfter: false).ConfigureAwait(false); }
    }
    public Task SendAsync(Guid id, Signal signal) => Enqueue(() => ApplyAsync(id, new(signal)));
    public Task BatchAsync(Signal signal) => Enqueue(async () =>
    {
        var candidates = configs.Values.Where(c => signal == Signal.Stop ? states[c.Id].Active || states[c.Id].Phase == Phase.Backoff : c.Enabled && c.Kind == ProgramKind.Service);
        var ordered = signal == Signal.Stop ? candidates.OrderByDescending(c => c.Priority).ThenBy(c => c.NameKey) : candidates.OrderBy(c => c.Priority).ThenBy(c => c.NameKey);
        foreach (var c in ordered.ToArray()) await ApplyAsync(c.Id, new(signal)).ConfigureAwait(false);
    });
    private async Task ApplyAsync(Guid id, MachineEvent e)
    {
        if (!configs.TryGetValue(id, out var config) || deleting.Contains(id)) return;
        if (exiting && e.Signal is Signal.Start or Signal.Restart) return;
        if (e.Signal is Signal.Start or Signal.Restart && unresolved.TryGetValue(id, out var previousIdentity))
        {
            if (host.IsSameProcessAlive(previousIdentity.Pid, previousIdentity.Time)) throw new LocalizedCoreException(CoreErrorCodes.UnresolvedProcess, UnresolvedMessage(previousIdentity.Pid), previousIdentity.Pid.ToString(System.Globalization.CultureInfo.InvariantCulture));
            unresolved.Remove(id);
        }
        if (e.Signal == Signal.ClearFailure) unresolved.Remove(id); // explicit user confirmation that the old process is gone
        var before = states[id];
        // Policies of an active run remain immutable; a fresh manual start uses latest config.
        var basis = before.Active ? runConfigs.GetValueOrDefault(id) ?? config : config;
        if (e.Signal == Signal.Start && !before.Active && before.Phase != Phase.Backoff)
        {
            var errors = ConfigurationValidator.Validate(config);
            if (errors.Count > 0) throw new ConfigurationValidationException(errors);
        }
        var transition = Reducer.Apply(before, e, basis, clock.Now);
        states[id] = transition.State;
        // An unchanged state can still carry work: a repeated "retry cleanup" re-issues Terminate. BeginCleanup is idempotent.
        if (transition.State == before && transition.Effects.Length == 0) return;
        if (transition.Effects.Contains(Effect.Finish) && before.RunId is Guid finished)
        {
            var reason = before.StopReason ?? e.Reason ?? (e.Signal == Signal.SpawnFailed ? EndReason.SpawnFailed : EndReason.Natural);
            var outcome = before.StopReason == EndReason.Timeout ? Phase.Timeout : before.StopReason is not null ? config.Kind == ProgramKind.Oneshot ? Phase.Cancelled : Phase.Stopped : config.Kind == ProgramKind.Oneshot ? transition.State.Phase : e.Signal == Signal.SpawnFailed ? Phase.Failed : Phase.Exited;
            WriteLater(() => store.EndRunAsync(finished, outcome, reason, e.ExitCode));
            runs.Remove(id);
            runConfigs.Remove(id); // drop snapshot of previous decrypted environment once the run ends
            cleaning.Remove(id);
            RequestMaintenance();
            var runDetail = $"{outcome}; reason={reason}; code={(e.ExitCode is uint code ? $"{code} (0x{code:X8})" : "unknown")}";
            Record("RunEnded", id, finished, runDetail);
            // One-shot failures need the user's attention; a service that fails to start is retried and reports Fatal when it gives up.
            if (config.Kind == ProgramKind.Oneshot && outcome is Phase.Failed or Phase.Timeout)
                Record(outcome == Phase.Timeout ? "RunTimeout" : "RunFailed", id, finished, runDetail, attention: true, exitCode: e.ExitCode, persist: false);
        }
        if (!before.CleanupFailed && states[id].CleanupFailed) Record("CleanupFailed", id, before.RunId, states[id].Error ?? "Process tree cleanup could not be confirmed.", true);
        if (states[id].Phase == Phase.Fatal) Record("Fatal", id, before.RunId, states[id].Error ?? "Automatic retry stopped.", true);
        // A queued handshake may have been cancelled before a process exists.
        if (states[id].Phase == Phase.Stopping && !runs.ContainsKey(id) && !preparing.Contains(id))
        {
            RemovePendingStart(id); // cancelled batch entries never launch; the rest keep their order
            await ApplyAsync(id, new(Signal.Cleaned, states[id].RunId, states[id].Generation)).ConfigureAwait(false);
        }
        foreach (var effect in transition.Effects)
        {
            switch (effect)
            {
                case Effect.Launch:
                    if (exiting) { states[id] = states[id] with { Phase = Phase.Stopped, RunId = null }; break; }
                    if (!config.Enabled) { states[id] = states[id] with { Phase = Phase.Stopped, RunId = null }; break; }
                    states[id] = states[id] with { ConfigVersion = config.Version };
                    runConfigs[id] = config; QueueLaunch(id); break;
                case Effect.Break:
                    if (runs.TryGetValue(id, out var run)) Track(BreakAsync(id, before.Generation, run));
                    // A stop received during prepare is applied when the suspended run returns.
                    break;
                case Effect.Terminate:
                    if (e.Signal is Signal.Force or Signal.Tick) Record("ForcedStop", id, before.RunId, "Grace period was skipped or elapsed; terminating the entire Job.");
                    if (runs.TryGetValue(id, out var kill)) BeginCleanup(id, before.Generation, kill, null, before.StopReason);
                    break;
            }
        }
        var durableState = states[id]; WriteLater(() => store.SaveRuntimeAsync(id, durableState));
    }
    private void Track(Task task)
    {
        for (int i = workers.Count - 1; i >= 0; i--)
        {
            var existing = workers[i];
            if (!existing.IsCompleted) continue;
            if (existing.IsFaulted && existing.Exception is { } ex) Report("background supervision task failed", ex.GetBaseException());
            workers.RemoveAt(i);
        }
        workers.Add(task);
    }
    private void QueueLaunch(Guid id)
    {
        pendingStarts.Enqueue((id, states[id].RunId!.Value)); DrainStarts();
    }
    private void RemovePendingStart(Guid id)
    {
        var kept = pendingStarts.Where(x => x.Id != id).ToArray();
        pendingStarts.Clear();
        foreach (var item in kept) pendingStarts.Enqueue(item);
    }
    private void DrainStarts()
    {
        while (startupSlots < 4 && pendingStarts.TryDequeue(out var item))
        {
            var id = item.Id;
            // Skip entries whose run was cancelled, replaced, or is already owned (e.g. inside the startSeconds gate).
            if (exiting || !states.TryGetValue(id, out var state)) continue;
            if (state.Phase != Phase.Starting || state.RunId != item.RunId || runs.ContainsKey(id) || preparing.Contains(id)) continue;
            startupSlots++; preparing.Add(id); Track(PrepareAsync(id, state, runConfigs[id]));
        }
    }
    private async Task PrepareAsync(Guid id, RuntimeState state, ProgramConfig config)
    {
        IProcessRun? native = null;
        try
        {
            var dir = Path.Combine(logRoot, config.Kind == ProgramKind.Service ? "programs" : "runs", config.Kind == ProgramKind.Service ? id.ToString("N") : state.RunId!.Value.ToString("N"), state.RunId!.Value.ToString("N"));
            // Commit before invoking any native process creation.
            await ExecuteStorageAsync(async () => { await store.SaveRuntimeAsync(id, state).ConfigureAwait(false); await store.BeginRunAsync(new(state.RunId.Value, id, state.Generation, config.Version, clock.Now.Utc, LogDirectory: dir)).ConfigureAwait(false); }).ConfigureAwait(false);
            native = await host.PrepareAsync(state.RunId.Value, config.Launch, dir, lost => Post(() => { Record("LogIncomplete", id, state.RunId, $"Dropped bytes: {lost}", true); return Task.CompletedTask; }), config.Kind == ProgramKind.Oneshot ? OneshotOutputLimit : null, lifetime.Token).ConfigureAwait(false);
            var prepared = native;
            await ExecuteStorageAsync(() => store.IdentifyRunAsync(prepared.Id, prepared.Pid, prepared.CreationTime)).ConfigureAwait(false);
            await Enqueue(async () =>
            {
                var current = states[id];
                if (current.RunId != state.RunId || current.Generation != state.Generation) { await prepared.DisposeAsync().ConfigureAwait(false); return; }
                if (runs.TryGetValue(id, out var existing) && existing.Id != prepared.Id)
                {
                    // Invariant violation: never replace a run the supervisor already owns.
                    await prepared.DisposeAsync().ConfigureAwait(false);
                    Report($"invariant violation: duplicate run for program {id}", new InvalidOperationException($"Run {prepared.Id} duplicates {existing.Id}."));
                    return;
                }
                runs[id] = prepared;
                if (current.Phase == Phase.Stopping) { BeginCleanup(id, state.Generation, prepared, null, current.StopReason); return; }
                await ApplyAsync(id, new(Signal.Prepared, state.RunId, state.Generation, Pid: prepared.Pid, CreationTime: prepared.CreationTime)).ConfigureAwait(false);
                try
                {
                    using var activationDeadline = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                    activationDeadline.CancelAfter(TimeSpan.FromSeconds(10));
                    await prepared.ActivateAsync(activationDeadline.Token).ConfigureAwait(false);
                }
                catch (Exception activation)
                {
                    // The actor already owns the run: clean it through the normal path so it ends as HostFailed.
                    BeginCleanup(id, state.Generation, prepared, null, EndReason.HostFailed, activation.Message);
                    return;
                }
                Track(ObserveExitAsync(id, state.Generation, prepared));
            }).ConfigureAwait(false);
            native = null; // actor owns it now
        }
        catch (Exception ex)
        {
            Report($"launch failed for program {id} (run {state.RunId})", ex);
            if (native is not null)
            {
                var failedRun = native;
                bool empty;
                string cleanupError = "Failed launch cleanup could not be confirmed.";
                string? cleanupErrorCode = CoreErrorCodes.FailedLaunchCleanupUnconfirmed;
                try { empty = await failedRun.CleanAsync(CancellationToken.None).ConfigureAwait(false); }
                catch (Exception cleanupException) { empty = false; cleanupError = cleanupException.Message; cleanupErrorCode = null; Report($"launch cleanup failed for program {id}", cleanupException); }
                if (!empty)
                {
                    Post(async () =>
                    {
                        if (states[id].RunId != state.RunId || states[id].Generation != state.Generation) { try { await failedRun.DisposeAsync().ConfigureAwait(false); } catch { } return; }
                        runs[id] = failedRun;
                        await ApplyAsync(id, new(Signal.CleanupFailed, state.RunId, state.Generation, Error: cleanupError, ErrorCode: cleanupErrorCode)).ConfigureAwait(false);
                    });
                    return;
                }
                try { await failedRun.DisposeAsync().ConfigureAwait(false); }
                catch (Exception disposeException) { Report($"failed launch dispose failed for program {id}", disposeException); }
            }
            Post(async () => { if (states[id].RunId != state.RunId || states[id].Generation != state.Generation) return; if (runs.TryGetValue(id, out var owned) && owned.Id == state.RunId) runs.Remove(id); await ApplyAsync(id, new(Signal.SpawnFailed, state.RunId, state.Generation, Error: ex.Message)).ConfigureAwait(false); });
        }
        finally { Post(() => { startupSlots--; preparing.Remove(id); DrainStarts(); return Task.CompletedTask; }); }
    }
    private async Task ObserveExitAsync(Guid id, long generation, IProcessRun run)
    {
        uint? code = null; EndReason? reason = null; string? error = null;
        try { code = await run.Exit.ConfigureAwait(false); } catch (Exception ex) { reason = EndReason.HostFailed; error = ex.Message; }
        Post(() => { if (states.TryGetValue(id, out var current) && current.RunId == run.Id) BeginCleanup(id, generation, run, code, reason, error); return Task.CompletedTask; });
    }
    private async Task BreakAsync(Guid id, long generation, IProcessRun run)
    {
        try { await run.RequestBreakAsync(lifetime.Token).ConfigureAwait(false); }
        catch (Exception ex) { Post(() => { BeginCleanup(id, generation, run, null, EndReason.HostFailed, ex.Message); return Task.CompletedTask; }); }
    }
    private void BeginCleanup(Guid id, long generation, IProcessRun run, uint? code, EndReason? reason, string? error = null)
    {
        if (!states.TryGetValue(id, out var current) || current.RunId != run.Id || current.Generation != generation || !cleaning.Add(id)) return;
        states[id] = Reducer.Apply(current, new(Signal.CleanupStarted, run.Id, generation, ObservedActive: clock.Now.Active), runConfigs[id], clock.Now).State;
        var cleaningState = states[id]; WriteLater(() => store.SaveRuntimeAsync(id, cleaningState));
        Track(Task.Run(async () =>
        {
            bool empty;
            try { empty = await run.CleanAsync(CancellationToken.None).ConfigureAwait(false); if (empty) { if (run.Exit.IsCompletedSuccessfully) code ??= await run.Exit.ConfigureAwait(false); await run.DisposeAsync().ConfigureAwait(false); } }
            catch (Exception ex) { empty = false; error = ex.Message; Report($"process tree cleanup failed for program {id} (run {run.Id})", ex); }
            Post(async () =>
            {
                cleaning.Remove(id);
                var cleanupErrorCode = !empty && error is null ? CoreErrorCodes.CleanupUnconfirmed : null;
                await ApplyAsync(id, new(empty ? Signal.Cleaned : Signal.CleanupFailed, run.Id, generation, code, error ?? (empty ? null : "Process tree cleanup could not be confirmed; retry cleanup."), Reason: reason, ErrorCode: cleanupErrorCode)).ConfigureAwait(false);
            });
        }));
    }
    /// <summary>Environment.TickCount64 at which the next reducer deadline falls due; long.MaxValue when none is pending.</summary>
    private long nextTickAt = long.MaxValue;
    private readonly SemaphoreSlim tickWake = new(0, 1);
    /// <summary>Lower bound between ticks, so a deadline the reducer does not act on can never turn into a busy loop.</summary>
    private const int MinTickDelayMilliseconds = 50;
    /// <summary>Long waits are re-evaluated hourly; this also keeps timer arguments in range.</summary>
    private const int MaxTickDelayMilliseconds = 3_600_000;
    /// <summary>Runs on the actor after every request: arms the ticker for the earliest deadline instead of polling.</summary>
    private void ScheduleNextTick()
    {
        var now = clock.Now; double soonest = double.PositiveInfinity;
        foreach (var (id, state) in states)
        {
            if (!configs.TryGetValue(id, out var config)) continue;
            var basis = state.Active ? runConfigs.GetValueOrDefault(id) ?? config : config;
            if (Reducer.SecondsUntilTick(state, basis, now) is double remaining) soonest = Math.Min(soonest, remaining);
        }
        long due = double.IsFinite(soonest)
            ? Environment.TickCount64 + (long)Math.Clamp(Math.Ceiling(soonest * 1000), MinTickDelayMilliseconds, MaxTickDelayMilliseconds)
            : long.MaxValue;
        var previous = Interlocked.Exchange(ref nextTickAt, due);
        // Only an earlier deadline needs to interrupt the current wait; a later one is picked up when that wait ends.
        if (due < previous) { try { tickWake.Release(); } catch (SemaphoreFullException) { } }
    }
    /// <summary>Wakes the deadline scheduler after system sleep/Modern Standby so elapsed-time deadlines (one-shot timeouts, stop grace) fire immediately.</summary>
    public void OnSystemResume()
    {
        if (lifetime.IsCancellationRequested) return;
        Post(async () =>
        {
            foreach (var id in states.Keys.ToArray()) await ApplyAsync(id, new(Signal.Tick)).ConfigureAwait(false);
        });
    }
    /// <summary>Sleeps until the next deadline. A running service with no pending deadline costs zero wakeups.</summary>
    private async Task TickAsync()
    {
        try
        {
            while (true)
            {
                var due = Interlocked.Read(ref nextTickAt);
                var wait = due == long.MaxValue ? Timeout.Infinite : (int)Math.Clamp(due - Environment.TickCount64, 0, MaxTickDelayMilliseconds);
                if (await tickWake.WaitAsync(wait, lifetime.Token).ConfigureAwait(false)) continue; // an earlier deadline appeared
                if (due == long.MaxValue || Environment.TickCount64 < due) continue; // hourly re-check, or the deadline moved
                // Consumed: the tick's own publish arms the next deadline.
                Interlocked.CompareExchange(ref nextTickAt, long.MaxValue, due);
                if (Interlocked.Exchange(ref tickQueued, 1) == 0) Post(async () =>
                {
                    try { foreach (var id in states.Keys.ToArray()) await ApplyAsync(id, new(Signal.Tick)).ConfigureAwait(false); }
                    finally { Volatile.Write(ref tickQueued, 0); }
                });
            }
        }
        catch (OperationCanceledException) { }
    }
    private int maintenanceQueued;
    private Task activeMaintenance = Task.CompletedTask;
    /// <summary>
    /// Coalesced and decoupled from <see cref="storageQueue"/>: file deletion during maintenance never head-of-line blocks
    /// process launches or runtime state persistence (<see cref="SqliteStore"/> coordinates file work via its own output gate).
    /// </summary>
    public void RequestMaintenance()
    {
        if (lifetime.IsCancellationRequested || Interlocked.Exchange(ref maintenanceQueued, 1) != 0) return;
        Volatile.Write(ref activeMaintenance, Task.Run(async () =>
        {
            try { await store.MaintainAsync().ConfigureAwait(false); }
            catch (Exception ex) { Report("storage maintenance failed", ex); if (IsStorageFailure(ex)) Post(() => { StorageError = ex.Message; return Task.CompletedTask; }); }
            finally { Volatile.Write(ref maintenanceQueued, 0); }
        }));
    }
    private void WriteLater(Func<Task> write) => storageQueue.Writer.TryWrite(write);
    private async Task ConsumeStorageAsync()
    {
        bool storageFaulted = false;
        await foreach (var write in storageQueue.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            try
            {
                await write().ConfigureAwait(false);
                // Storage recovered: the banner clears itself on the next successful write.
                if (storageFaulted) { storageFaulted = false; Post(() => { StorageError = null; return Task.CompletedTask; }); }
            }
            catch (Exception ex) { storageFaulted = true; Post(() => { StorageError = ex.Message; return Task.CompletedTask; }); }
        }
    }
    private Task ExecuteStorageAsync(Func<Task> write)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        WriteLater(async () => { try { await write().ConfigureAwait(false); completion.SetResult(); } catch (Exception ex) { completion.SetException(ex); throw; } });
        return completion.Task;
    }
    private async Task FlushWritesAsync()
    {
        await Enqueue(() => Task.CompletedTask, publishAfter: false).ConfigureAwait(false);
        await ExecuteStorageAsync(() => Task.CompletedTask).ConfigureAwait(false);
        await Enqueue(() => Task.CompletedTask, publishAfter: false).ConfigureAwait(false);
    }
    /// <summary>Notifications are suppressed while the app is exiting; <paramref name="persist"/> false is for notification-only records whose facts are already stored.</summary>
    private void Record(string type, Guid? id, Guid? run, string detail, bool attention = false, uint? exitCode = null, bool persist = true)
    {
        var record = new EventRecord(clock.Now.Utc, type, id, run, detail, exitCode);
        if (persist) WriteLater(() => store.EventAsync(record));
        if (attention && !exiting)
        {
            try { Attention?.Invoke(record); } catch (Exception ex) { Report("attention listener failed", ex); }
        }
    }
    public async Task ShutdownAsync(TimeSpan budget, CancellationToken cancellationToken = default, Task? forceRequested = null, TimeSpan? forceBudget = null)
    {
        try
        {
            await Enqueue(async () =>
            {
                exiting = true; pendingStarts.Clear();
                foreach (var c in configs.Values.OrderByDescending(x => x.Priority).ThenBy(x => x.NameKey).ToArray())
                {
                    var s = states[c.Id];
                    if (!s.Active && s.Phase != Phase.Backoff) continue;
                    if (c.Kind == ProgramKind.Service && (s.Phase == Phase.Backoff || s.StopReason is null))
                    {
                        // Marked before the stop so the durable state of an interrupted exit still resumes next start.
                        s = s with { ResumeAfterAppExit = true }; states[c.Id] = s;
                        var marked = s; WriteLater(() => store.SaveRuntimeAsync(c.Id, marked));
                    }
                    await ApplyAsync(c.Id, new(Signal.Stop, Reason: EndReason.AppShutdown)).ConfigureAwait(false);
                }
            }).ConfigureAwait(false);
            var elapsed = System.Diagnostics.Stopwatch.StartNew();
            while (Snapshot.Any(s => s.Runtime.Active) && elapsed.Elapsed < budget && forceRequested?.IsCompleted != true) await Task.Delay(50, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            await Enqueue(async () => { foreach (var id in states.Keys.ToArray()) if (states[id].Active) await ApplyAsync(id, new(Signal.Force)).ConfigureAwait(false); }).ConfigureAwait(false);
            elapsed.Restart();
            while (Snapshot.Any(s => s.Runtime.Active) && elapsed.Elapsed < (forceBudget ?? TimeSpan.FromSeconds(5))) await Task.Delay(50, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (Snapshot.Any(s => s.Runtime.Active)) throw new LocalizedCoreException(CoreErrorCodes.ExitCleanupUnconfirmed, "Cleanup is not confirmed; retry cleanup before exiting. Run records remain interrupted.");
            await FlushWritesAsync().ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (StorageError is null && !await store.HasUnfinishedRunsAsync().ConfigureAwait(false)) await store.MarkCleanAsync().ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            await Enqueue(() =>
            {
                exiting = false;
                // A cancelled exit leaves stopped programs stopped; they must not resume on the next start.
                foreach (var id in states.Where(x => x.Value.ResumeAfterAppExit).Select(x => x.Key).ToArray())
                {
                    var cleared = states[id] with { ResumeAfterAppExit = false }; states[id] = cleared;
                    WriteLater(() => store.SaveRuntimeAsync(id, cleared));
                }
                return Task.CompletedTask;
            }).ConfigureAwait(false);
            throw;
        }
        catch
        {
            // A timed-out or failed shutdown (e.g. SessionEnding cleanup timeout) must preserve
            // ResumeAfterAppExit so already-stopped services still recover on next launch (design.md §4.3).
            await Enqueue(() => { exiting = false; return Task.CompletedTask; }).ConfigureAwait(false);
            throw;
        }
    }
    public async ValueTask DisposeAsync()
    {
        await Enqueue(() => { exiting = true; pendingStarts.Clear(); return Task.CompletedTask; }).ConfigureAwait(false);
        lifetime.Cancel(); await ticker.ConfigureAwait(false);
        // A run can still be registered by an in-flight prepare after the first sweep; keep sweeping until nothing is left,
        // otherwise its exit observer would wait forever on a run nobody disposes.
        var disposed = new HashSet<IProcessRun>();
        while (true)
        {
            IProcessRun[] fresh = []; Task[] pending = [];
            await Enqueue(() =>
            {
                fresh = runs.Values.Where(disposed.Add).ToArray();
                workers.RemoveAll(t => t.IsCompleted);
                pending = workers.ToArray();
                return Task.CompletedTask;
            }).ConfigureAwait(false);
            foreach (var run in fresh) { try { await run.DisposeAsync().ConfigureAwait(false); } catch (Exception ex) { Report($"dispose failed for run {run.Id}", ex); } }
            if (fresh.Length == 0 && pending.Length == 0) break;
            try { await Task.WhenAll(pending).ConfigureAwait(false); }
            catch (Exception ex) { Report("worker failed during shutdown", ex); }
        }
        try { await Volatile.Read(ref activeMaintenance).ConfigureAwait(false); } catch { }
        await FlushWritesAsync().ConfigureAwait(false);
        storageQueue.Writer.TryComplete(); await storageLoop.ConfigureAwait(false);
        queue.Writer.TryComplete(); await loop.ConfigureAwait(false);
        lifetime.Dispose();
        tickWake.Dispose();
    }
}
