using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Barback.Core;
using Microsoft.Data.Sqlite;
namespace Barback.Storage;

public interface ISecretProtector { string Protect(string plaintext); string Unprotect(string ciphertext); }
public sealed class DpapiProtector : ISecretProtector
{
    public string Protect(string plaintext)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("DPAPI requires Windows.");
        return Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(plaintext), null, DataProtectionScope.CurrentUser));
    }
    public string Unprotect(string ciphertext)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("DPAPI requires Windows.");
        try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(ciphertext), null, DataProtectionScope.CurrentUser)); }
        catch (CryptographicException ex) { throw new InvalidOperationException("Sensitive value cannot be decrypted; enter it again using this Windows account.", ex); }
    }
}
public sealed class SqliteStore : IStore
{
    public const int SchemaVersion = 3;
    public static bool AcceptsConfigurationSchema(int version) => version is >= 1 and <= SchemaVersion;
    private readonly SqliteConnection db;
    private readonly SemaphoreSlim gate = new(1);
    private readonly ISecretProtector secrets;
    public string Root { get; }
    public LogQuota? LogQuota { get; set; }
    private long runsVersion, eventsVersion;
    /// <summary>Changes whenever a run row is written. Readers compare it with what they loaded instead of re-querying on every UI refresh.</summary>
    public long RunsVersion => Interlocked.Read(ref runsVersion);
    /// <summary>Changes whenever an event row is written or pruned.</summary>
    public long EventsVersion => Interlocked.Read(ref eventsVersion);
    private void RunsChanged() => Interlocked.Increment(ref runsVersion);
    private void EventsChanged() => Interlocked.Increment(ref eventsVersion);
    /// <summary>Serializes output deletion (quota accounting must see each file once) without holding the database gate.</summary>
    private readonly SemaphoreSlim outputGate = new(1);
    private SqliteStore(string root, SqliteConnection db, ISecretProtector secrets) { Root = root; this.db = db; this.secrets = secrets; }
    public static Task<SqliteStore> OpenAsync(string root, ISecretProtector? secrets = null) => Task.Run(() => OpenInternalAsync(root, secrets));
    private static async Task<SqliteStore> OpenInternalAsync(string root, ISecretProtector? secrets)
    {
        Directory.CreateDirectory(root); var path = Path.Combine(root, "barback.db");
        var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadWriteCreate, DefaultTimeout = 5, Pooling = false }.ToString());
        try
        {
            await db.OpenAsync().ConfigureAwait(false);
            using var check = db.CreateCommand(); check.CommandText = "PRAGMA quick_check";
            if ((string?)await check.ExecuteScalarAsync().ConfigureAwait(false) != "ok") throw new InvalidDataException("Database integrity check failed. Source preserved; restore a backup before running.");
            check.CommandText = "PRAGMA user_version"; int version = Convert.ToInt32(await check.ExecuteScalarAsync().ConfigureAwait(false));
            if (version > SchemaVersion) throw new InvalidDataException("Database requires a newer Barback version.");
            if (version < SchemaVersion && new FileInfo(path).Length > 0)
            {
                Directory.CreateDirectory(Path.Combine(root, "backups"));
                using var backup = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(root, "backups", $"pre-migration-{DateTime.UtcNow:yyyyMMddHHmmss}-{Guid.NewGuid():N}.db"), Pooling = false }.ToString()); backup.Open(); db.BackupDatabase(backup);
            }
            check.CommandText = "PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL; PRAGMA journal_size_limit=4194304; PRAGMA foreign_keys=ON; PRAGMA busy_timeout=5000;";
            await check.ExecuteNonQueryAsync().ConfigureAwait(false);
            using var tx = db.BeginTransaction(); check.Transaction = tx;
            check.CommandText = """
                CREATE TABLE IF NOT EXISTS programs(id TEXT PRIMARY KEY,name_key TEXT UNIQUE NOT NULL,version INTEGER NOT NULL,json TEXT NOT NULL,total_runs INTEGER NOT NULL DEFAULT 0);
                CREATE TABLE IF NOT EXISTS runs(id TEXT PRIMARY KEY,program_id TEXT NOT NULL REFERENCES programs(id) ON DELETE CASCADE,generation INTEGER NOT NULL,config_version INTEGER NOT NULL,started TEXT NOT NULL,ended TEXT,pid INTEGER,creation_time INTEGER,outcome INTEGER NOT NULL,reason INTEGER,exit_code INTEGER,log_directory TEXT);
                CREATE TABLE IF NOT EXISTS runtime(program_id TEXT PRIMARY KEY REFERENCES programs(id) ON DELETE CASCADE,json TEXT NOT NULL);
                CREATE TABLE IF NOT EXISTS events(id INTEGER PRIMARY KEY,at TEXT NOT NULL,type TEXT NOT NULL,program_id TEXT,run_id TEXT,detail TEXT NOT NULL);
                CREATE TABLE IF NOT EXISTS settings(key TEXT PRIMARY KEY,value TEXT NOT NULL);
                CREATE TABLE IF NOT EXISTS output_cleanup(run_id TEXT PRIMARY KEY,program_id TEXT NOT NULL,directory TEXT NOT NULL);
                CREATE INDEX IF NOT EXISTS runs_program_started ON runs(program_id,started);
                CREATE INDEX IF NOT EXISTS runs_started ON runs(started DESC);
                CREATE INDEX IF NOT EXISTS runs_unfinished ON runs(program_id) WHERE ended IS NULL;
                CREATE INDEX IF NOT EXISTS events_at ON events(at);
                PRAGMA user_version=3;
                """;
            await check.ExecuteNonQueryAsync().ConfigureAwait(false); tx.Commit();
            return new(root, db, secrets ?? new DpapiProtector());
        }
        catch { await db.DisposeAsync().ConfigureAwait(false); throw; }
    }
    private async Task<T> Locked<T>(Func<Task<T>> action)
    {
        await gate.WaitAsync().ConfigureAwait(false);
        try { return await Task.Run(action).ConfigureAwait(false); }
        finally { gate.Release(); }
    }
    private Task Locked(Func<Task> action) => Locked(async () => { await action().ConfigureAwait(false); return true; });
    private SqliteCommand Command(string sql, params (string Name, object? Value)[] values)
    {
        var cmd = db.CreateCommand(); cmd.CommandText = sql;
        foreach (var (name, value) in values) cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return cmd;
    }
    private ProgramConfig Encode(ProgramConfig c) => c with
    {
        Launch = c.Launch with
        {
            Environment = c.Launch.Environment.Select(e => ApplicationEnvironment.Encode(e, secrets)).ToArray()
        }
    };
    private ProgramConfig Decode(ProgramConfig c)
    {
        var decoded = c with { Launch = c.Launch with { Environment = c.Launch.Environment.Select(e => ApplicationEnvironment.Decode(e, secrets)).ToArray() } };
        return decoded.Launch.Environment.Any(e => e.NeedsInput) ? decoded with { Enabled = false } : decoded;
    }
    public Task<IReadOnlyList<ProgramConfig>> LoadProgramsAsync() => Locked<IReadOnlyList<ProgramConfig>>(async () =>
    {
        using var cmd = Command("SELECT json FROM programs ORDER BY name_key"); using var reader = await cmd.ExecuteReaderAsync().ConfigureAwait(false); var result = new List<ProgramConfig>();
        while (await reader.ReadAsync().ConfigureAwait(false)) result.Add(Decode(JsonSerializer.Deserialize<ProgramConfig>(reader.GetString(0))!)); return result;
    });
    /// <summary>Maps the expected user-facing constraint violations to typed exceptions; anything else stays a storage fault.</summary>
    private static Exception? ToTypedException(SqliteException ex, IEnumerable<string> names)
    {
        if (ex.SqliteErrorCode != 19) return null;
        if (ex.Message.Contains("programs.name_key", StringComparison.Ordinal)) return new DuplicateProgramNameException(names, ex);
        if (ex.Message.Contains("programs.id", StringComparison.Ordinal)) return new ConfigurationConflictException(inner: ex);
        return null;
    }
    private async Task RecordBackupFailureAsync()
    {
        using var warn = Command("INSERT INTO events(at,type,detail) VALUES($at,'BackupFailed','Configuration saved; backup could not be written.')", ("$at", DateTimeOffset.UtcNow.ToString("O")));
        try { await warn.ExecuteNonQueryAsync().ConfigureAwait(false); EventsChanged(); } catch (SqliteException) { }
    }
    public Task<ProgramConfig> SaveAsync(ProgramConfig c, long expectedVersion) => Locked(async () =>
    {
        var next = c with { Version = expectedVersion + 1 }; var encoded = Encode(next);
        using var tx = db.BeginTransaction();
        using var cmd = expectedVersion == 0 ? Command("INSERT INTO programs(id,name_key,version,json) VALUES($id,$name,$version,$json)", ("$id", c.Id.ToString()), ("$name", c.NameKey), ("$version", next.Version), ("$json", JsonSerializer.Serialize(encoded))) :
            Command("UPDATE programs SET name_key=$name,version=$version,json=$json WHERE id=$id AND version=$expected", ("$id", c.Id.ToString()), ("$name", c.NameKey), ("$version", next.Version), ("$json", JsonSerializer.Serialize(encoded)), ("$expected", expectedVersion));
        cmd.Transaction = tx;
        int changed;
        try { changed = await cmd.ExecuteNonQueryAsync().ConfigureAwait(false); }
        catch (SqliteException ex) when (ToTypedException(ex, [c.Name]) is { } typed) { throw typed; }
        if (changed != 1) throw new ConfigurationConflictException();
        tx.Commit();
        // The durable save has succeeded; a backup failure is recorded without reporting a false save failure.
        try { await BackupConfigInternalAsync().ConfigureAwait(false); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { await RecordBackupFailureAsync().ConfigureAwait(false); }
        return next;
    });

    public Task<IReadOnlyList<ProgramConfig>> ImportAsync(IReadOnlyList<ProgramConfig> drafts) => Locked<IReadOnlyList<ProgramConfig>>(async () =>
    {
        using var tx = db.BeginTransaction(); var result = new List<ProgramConfig>();
        foreach (var draft in drafts)
        {
            var c = draft with { Version = 1, Enabled = false, Policy = draft.Policy with { Autostart = false } };
            using var cmd = Command("INSERT INTO programs(id,name_key,version,json) VALUES($id,$name,1,$json)", ("$id", c.Id.ToString()), ("$name", c.NameKey), ("$json", JsonSerializer.Serialize(Encode(c))));
            cmd.Transaction = tx;
            try { await cmd.ExecuteNonQueryAsync().ConfigureAwait(false); }
            catch (SqliteException ex) when (ToTypedException(ex, [c.Name]) is { } typed) { throw typed; }
            result.Add(c);
        }
        tx.Commit();
        try { await BackupConfigInternalAsync().ConfigureAwait(false); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { await RecordBackupFailureAsync().ConfigureAwait(false); }
        return result;
    });
    public async Task DeleteAsync(Guid id)
    {
        await Locked(async () =>
        {
            using var tx = db.BeginTransaction();
            using var cmd = Command("INSERT OR IGNORE INTO output_cleanup SELECT id,program_id,log_directory FROM runs WHERE program_id=$id AND log_directory IS NOT NULL; DELETE FROM programs WHERE id=$id", ("$id", id.ToString()));
            cmd.Transaction = tx; await cmd.ExecuteNonQueryAsync().ConfigureAwait(false); tx.Commit(); RunsChanged();
        }).ConfigureAwait(false);
        await outputGate.WaitAsync().ConfigureAwait(false);
        try { await CleanOutputQueueAsync().ConfigureAwait(false); }
        finally { outputGate.Release(); }
    }
    public Task BeginRunAsync(RunRecord r) => Locked(async () =>
    {
        using var tx = db.BeginTransaction();
        using var cmd = Command("INSERT INTO runs(id,program_id,generation,config_version,started,outcome,log_directory) VALUES($id,$p,$g,$v,$s,$o,$l)", ("$id", r.Id.ToString()), ("$p", r.ProgramId.ToString()), ("$g", r.Generation), ("$v", r.ConfigVersion), ("$s", r.Started.ToString("O")), ("$o", (int)Phase.Starting), ("$l", r.LogDirectory));
        cmd.Transaction = tx; await cmd.ExecuteNonQueryAsync().ConfigureAwait(false);
        cmd.CommandText = "UPDATE programs SET total_runs=total_runs+1 WHERE id=$p"; await cmd.ExecuteNonQueryAsync().ConfigureAwait(false); tx.Commit(); RunsChanged();
    });
    public Task IdentifyRunAsync(Guid id, int pid, long time) => Locked(async () => { using var cmd = Command("UPDATE runs SET pid=$pid,creation_time=$time,outcome=$o WHERE id=$id AND ended IS NULL", ("$pid", pid), ("$time", time), ("$o", (int)Phase.Running), ("$id", id.ToString())); await cmd.ExecuteNonQueryAsync().ConfigureAwait(false); RunsChanged(); });
    public Task EndRunAsync(Guid id, Phase outcome, EndReason reason, uint? code) => Locked(async () =>
    {
        using var cmd = Command("UPDATE runs SET ended=$at,outcome=$o,reason=$r,exit_code=$c WHERE id=$id AND ended IS NULL", ("$at", DateTimeOffset.UtcNow.ToString("O")), ("$o", (int)outcome), ("$r", (int)reason), ("$c", code is uint u ? (long)u : null), ("$id", id.ToString())); await cmd.ExecuteNonQueryAsync().ConfigureAwait(false); RunsChanged();
    });
    public Task SaveRuntimeAsync(Guid id, RuntimeState state) => Locked(async () => { using var cmd = Command("INSERT INTO runtime VALUES($id,$json) ON CONFLICT(program_id) DO UPDATE SET json=excluded.json", ("$id", id.ToString()), ("$json", JsonSerializer.Serialize(state, JsonOptions))); await cmd.ExecuteNonQueryAsync().ConfigureAwait(false); });
    private static readonly JsonSerializerOptions JsonOptions = new() { NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals };
    public Task<IReadOnlyDictionary<Guid, RuntimeState>> LoadRuntimeAsync() => Locked<IReadOnlyDictionary<Guid, RuntimeState>>(async () =>
    {
        using var cmd = Command("SELECT program_id,json FROM runtime"); using var reader = await cmd.ExecuteReaderAsync().ConfigureAwait(false); var result = new Dictionary<Guid, RuntimeState>();
        while (await reader.ReadAsync().ConfigureAwait(false)) result.Add(Guid.Parse(reader.GetString(0)), JsonSerializer.Deserialize<RuntimeState>(reader.GetString(1), JsonOptions)!); return result;
    });
    private const string RunColumns = "id,program_id,generation,config_version,started,ended,pid,creation_time,outcome,reason,exit_code,log_directory";
    private static DateTimeOffset ParseTime(string text) => DateTimeOffset.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
    private static RunRecord ReadRun(SqliteDataReader r) => new(Guid.Parse(r.GetString(0)), Guid.Parse(r.GetString(1)), r.GetInt64(2), r.GetInt64(3), ParseTime(r.GetString(4)), r.IsDBNull(5) ? null : ParseTime(r.GetString(5)), r.IsDBNull(6) ? null : r.GetInt32(6), r.IsDBNull(7) ? null : r.GetInt64(7), (Phase)r.GetInt32(8), r.IsDBNull(9) ? null : (EndReason)r.GetInt32(9), r.IsDBNull(10) ? null : checked((uint)r.GetInt64(10)), r.IsDBNull(11) ? null : r.GetString(11));
    private async Task<IReadOnlyList<RunRecord>> ReadRunsAsync(SqliteCommand cmd)
    {
        using var r = await cmd.ExecuteReaderAsync().ConfigureAwait(false); var result = new List<RunRecord>();
        while (await r.ReadAsync().ConfigureAwait(false)) result.Add(ReadRun(r)); return result;
    }
    public Task<IReadOnlyList<RunRecord>> RunsAsync() => Locked(async () =>
    {
        using var cmd = Command($"SELECT {RunColumns} FROM runs ORDER BY started DESC LIMIT 5000"); return await ReadRunsAsync(cmd).ConfigureAwait(false);
    });
    /// <summary>The newest runs of one program; served by the (program_id, started) index.</summary>
    public Task<IReadOnlyList<RunRecord>> RunsAsync(Guid programId, int limit) => Locked(async () =>
    {
        using var cmd = Command($"SELECT {RunColumns} FROM runs WHERE program_id=$p ORDER BY started DESC LIMIT $limit", ("$p", programId.ToString()), ("$limit", limit)); return await ReadRunsAsync(cmd).ConfigureAwait(false);
    });
    /// <summary>All unfinished runs (served by the partial <c>runs_unfinished</c> index, unaffected by history limits).</summary>
    public Task<IReadOnlyList<RunRecord>> UnfinishedRunsAsync() => Locked(async () =>
    {
        using var cmd = Command($"SELECT {RunColumns} FROM runs WHERE ended IS NULL"); return await ReadRunsAsync(cmd).ConfigureAwait(false);
    });
    public Task<bool> HasUnfinishedRunsAsync() => Locked(async () =>
    {
        using var cmd = Command("SELECT EXISTS(SELECT 1 FROM runs WHERE ended IS NULL)"); return Convert.ToInt64(await cmd.ExecuteScalarAsync().ConfigureAwait(false), CultureInfo.InvariantCulture) != 0;
    });
    public Task EventAsync(EventRecord e) => Locked(async () =>
    {
        using var cmd = Command("INSERT INTO events(at,type,program_id,run_id,detail) VALUES($at,$type,$p,$r,$d)", ("$at", e.At.ToString("O")), ("$type", e.Type), ("$p", e.ProgramId?.ToString()), ("$r", e.RunId?.ToString()), ("$d", e.Detail));
        await cmd.ExecuteNonQueryAsync().ConfigureAwait(false); EventsChanged();
        if (++eventsSincePrune >= 500) await PruneEventsAsync().ConfigureAwait(false);
    });
    public Task<IReadOnlyList<EventRecord>> EventsAsync() => Locked<IReadOnlyList<EventRecord>>(async () =>
    {
        using var cmd = Command("SELECT at,type,program_id,run_id,detail FROM events ORDER BY id DESC LIMIT 5000"); using var r = await cmd.ExecuteReaderAsync().ConfigureAwait(false); var result = new List<EventRecord>();
        while (await r.ReadAsync().ConfigureAwait(false)) result.Add(new(ParseTime(r.GetString(0)), r.GetString(1), r.IsDBNull(2) ? null : Guid.Parse(r.GetString(2)), r.IsDBNull(3) ? null : Guid.Parse(r.GetString(3)), r.GetString(4))); return result;
    });
    public Task<bool> RecoverAsync() => Locked(async () =>
    {
        using var tx = db.BeginTransaction();
        using var cmd = Command("SELECT value FROM settings WHERE key='clean_shutdown'");
        cmd.Transaction = tx;
        bool interrupted = (string?)await cmd.ExecuteScalarAsync().ConfigureAwait(false) == "false";
        cmd.CommandText = "UPDATE runs SET ended=$at,outcome=$out,reason=$reason,exit_code=NULL WHERE ended IS NULL; INSERT INTO settings VALUES('clean_shutdown','false') ON CONFLICT(key) DO UPDATE SET value='false'";
        cmd.Parameters.AddWithValue("$at", DateTimeOffset.UtcNow.ToString("O")); cmd.Parameters.AddWithValue("$out", (int)Phase.Interrupted); cmd.Parameters.AddWithValue("$reason", (int)EndReason.AppInterrupted);
        await cmd.ExecuteNonQueryAsync().ConfigureAwait(false); tx.Commit(); RunsChanged(); return interrupted;
    });
    public Task MarkCleanAsync() => Locked(async () => { using var cmd = Command("INSERT INTO settings VALUES('clean_shutdown','true') ON CONFLICT(key) DO UPDATE SET value='true'"); await cmd.ExecuteNonQueryAsync().ConfigureAwait(false); });
    public Task BackupDatabaseAsync(string destination) => Locked(() => { using var backup = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = destination, Pooling = false }.ToString()); backup.Open(); db.BackupDatabase(backup); return Task.CompletedTask; });
    private async Task BackupConfigInternalAsync()
    {
        using var cmd = Command("SELECT json FROM programs ORDER BY name_key"); using var r = await cmd.ExecuteReaderAsync().ConfigureAwait(false); var configs = new List<JsonElement>();
        while (await r.ReadAsync().ConfigureAwait(false)) configs.Add(JsonSerializer.Deserialize<JsonElement>(r.GetString(0)));
        var data = JsonSerializer.SerializeToUtf8Bytes(new { schemaVersion = SchemaVersion, sourcePlatform = "windows", encryptedSecrets = true, programs = configs });
        var dir = Path.Combine(Root, "backups"); Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, $"config-{DateTime.UtcNow:yyyyMMddHHmmssfffffff}.json");
        var temp = file + ".tmp";
        await File.WriteAllBytesAsync(temp, data).ConfigureAwait(false); File.Move(temp, file, overwrite: true);
        foreach (var old in Directory.GetFiles(dir, "config-*.json").OrderByDescending(static p => p, StringComparer.Ordinal).Skip(10)) File.Delete(old);
    }
    public async Task ExportPortableAsync(string path)
    {
        var configs = await LoadProgramsAsync().ConfigureAwait(false);
        var safe = configs.Select(c => c with { Enabled = false, Policy = c.Policy with { Autostart = false }, Launch = c.Launch with { Environment = c.Launch.Environment.Select(e => e.Sensitive ? e with { Value = null, NeedsInput = true } : e).ToArray() } });
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(new { schemaVersion = SchemaVersion, sourcePlatform = "windows", programs = safe }, new JsonSerializerOptions { WriteIndented = true })).ConfigureAwait(false);
    }
    public Task<string?> GetSettingAsync(string key) => Locked(async () => { using var cmd = Command("SELECT value FROM settings WHERE key=$key", ("$key", key)); return (string?)await cmd.ExecuteScalarAsync().ConfigureAwait(false); });
    public Task SetSettingAsync(string key, string value) => Locked(async () => { using var cmd = Command("INSERT INTO settings VALUES($key,$v) ON CONFLICT(key) DO UPDATE SET value=excluded.value", ("$key", key), ("$v", value)); await cmd.ExecuteNonQueryAsync().ConfigureAwait(false); });

    private enum OutputRemoval { Removed, Skipped, Retry }
    private static readonly System.Text.RegularExpressions.Regex OwnedOutputFile = new(@"^(stdout|stderr)\.log(?:\.[0-9]+|\.gaps)?$", System.Text.RegularExpressions.RegexOptions.Compiled);
    private static readonly System.Text.RegularExpressions.Regex RotatedSegmentFile = new(@"^(stdout|stderr)\.log\.[0-9]+$", System.Text.RegularExpressions.RegexOptions.Compiled);
    private bool UnderReparsePoint(string path)
    {
        var fullRoot = Path.GetFullPath(Root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        for (var parent = new DirectoryInfo(path); parent is not null; parent = parent.Parent)
        {
            var current = parent.FullName.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (current.Equals(fullRoot, StringComparison.OrdinalIgnoreCase) || !current.StartsWith(fullRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) break;
            if (parent.Attributes.HasFlag(FileAttributes.ReparsePoint)) return true;
        }
        return false;
    }
    /// <summary>
    /// Deletes the captured output of one run, only for directories derivable from immutable ownership ids (never user-provided paths),
    /// and removes the per-program / per-run parent directory once it is empty.
    /// <c>Skipped</c> = not ours or behind a reparse point (left untouched); <c>Retry</c> = locked or otherwise undeletable right now.
    /// </summary>
    private OutputRemoval RemoveOwnedOutput(Guid program, Guid run, string directory)
    {
        var serviceParent = Path.Combine(Root, "logs", "programs", program.ToString("N"));
        var runParent = Path.Combine(Root, "logs", "runs", run.ToString("N"));
        var path = Path.GetFullPath(directory);
        string parentPath;
        if (path.Equals(Path.Combine(serviceParent, run.ToString("N")), StringComparison.OrdinalIgnoreCase)) parentPath = serviceParent;
        else if (path.Equals(Path.Combine(runParent, run.ToString("N")), StringComparison.OrdinalIgnoreCase)) parentPath = runParent;
        else return OutputRemoval.Skipped; // external files remain untouched
        try
        {
            if (Directory.Exists(path))
            {
                if (UnderReparsePoint(path)) return OutputRemoval.Skipped;
                foreach (var file in Directory.GetFiles(path))
                {
                    var name = Path.GetFileName(file); if (!OwnedOutputFile.IsMatch(name)) continue;
                    var info = new FileInfo(file); if (info.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                    var size = info.Length; File.Delete(file);
                    if (!name.EndsWith(".gaps", StringComparison.Ordinal)) LogQuota?.Release(size); // sidecars are never counted
                }
                if (!Directory.EnumerateFileSystemEntries(path).Any()) Directory.Delete(path);
            }
            // Empty owner directories are noise: drop the parent too, but only the exact one and never through a reparse point.
            if (Directory.Exists(parentPath) && !UnderReparsePoint(parentPath) && !Directory.EnumerateFileSystemEntries(parentPath).Any()) Directory.Delete(parentPath);
            return OutputRemoval.Removed;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return OutputRemoval.Retry; }
    }
    /// <summary>Reclaims oldest rotated segments (.1..N, never active stdout.log/stderr.log) under logs/programs when global budget is still pressured.</summary>
    private void ReclaimActiveRotatedSegments()
    {
        if (!OverQuotaTarget()) return;
        var programsRoot = Path.Combine(Root, "logs", "programs");
        if (!Directory.Exists(programsRoot) || UnderReparsePoint(programsRoot)) return;
        var candidates = new List<(string Path, DateTime WrittenUtc)>();
        try
        {
            foreach (var file in Directory.EnumerateFiles(programsRoot, "*", SearchOption.AllDirectories))
            {
                var name = Path.GetFileName(file);
                if (!RotatedSegmentFile.IsMatch(name)) continue;
                try
                {
                    var info = new FileInfo(file);
                    if (info.Attributes.HasFlag(FileAttributes.ReparsePoint) || UnderReparsePoint(info.DirectoryName!)) continue;
                    candidates.Add((file, info.LastWriteTimeUtc));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return; }
        foreach (var (file, _) in candidates.OrderBy(static c => c.WrittenUtc))
        {
            if (!OverQuotaTarget()) break;
            try
            {
                var info = new FileInfo(file);
                if (!info.Exists) continue;
                var size = info.Length;
                File.Delete(file);
                LogQuota?.Release(size);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        // If usage still appears over target after reclaiming everything eligible, reconcile against actual disk usage to correct any accounting drift.
        if (OverQuotaTarget() && LogQuota is { } quota)
        {
            long actual = 0;
            foreach (var area in new[] { "programs", "runs" })
            {
                var dir = Path.Combine(Root, "logs", area);
                if (!Directory.Exists(dir)) continue;
                try
                {
                    foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                    {
                        if (file.EndsWith(".gaps", StringComparison.Ordinal)) continue;
                        try { actual += new FileInfo(file).Length; } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            quota.Reconcile(actual);
        }
    }
    /// <summary>
    /// Works through the output cleanup queue. Deleting run output can mean thousands of files, so the database gate is only
    /// held to read the work list and to commit the result; launches and state writes never queue behind the file system.
    /// Callers hold <see cref="outputGate"/>.
    /// </summary>
    private async Task CleanOutputQueueAsync()
    {
        var pending = await Locked(async () =>
        {
            var items = new List<(Guid Run, Guid Program, string Path)>();
            using var cmd = Command("SELECT run_id,program_id,directory FROM output_cleanup LIMIT 1000"); using var r = await cmd.ExecuteReaderAsync().ConfigureAwait(false);
            while (await r.ReadAsync().ConfigureAwait(false)) items.Add((Guid.Parse(r.GetString(0)), Guid.Parse(r.GetString(1)), r.GetString(2)));
            return items;
        }).ConfigureAwait(false);
        var done = pending.Where(item => RemoveOwnedOutput(item.Program, item.Run, item.Path) != OutputRemoval.Retry).Select(item => item.Run).ToArray();
        if (done.Length == 0) return;
        await Locked(async () =>
        {
            using var tx = db.BeginTransaction();
            foreach (var run in done) { using var cmd = Command("DELETE FROM output_cleanup WHERE run_id=$id", ("$id", run.ToString())); cmd.Transaction = tx; await cmd.ExecuteNonQueryAsync().ConfigureAwait(false); }
            tx.Commit();
        }).ConfigureAwait(false);
    }
    private int eventsSincePrune;
    /// <summary>Keeps the newest 50,000 events and drops anything older than 30 days; runs from MaintainAsync and every 500 inserts.</summary>
    private async Task PruneEventsAsync()
    {
        eventsSincePrune = 0;
        using var cmd = Command("DELETE FROM events WHERE at<$cut OR id <= (SELECT id FROM events ORDER BY id DESC LIMIT 1 OFFSET 50000)", ("$cut", DateTimeOffset.UtcNow.AddDays(-30).ToString("O")));
        if (await cmd.ExecuteNonQueryAsync().ConfigureAwait(false) > 0) EventsChanged();
    }
    /// <summary>Clean completed output until usage falls to 90 % of the global budget; without a budget nothing is trimmed.</summary>
    private bool OverQuotaTarget() => LogQuota is { } quota && quota.UsedBytes > (long)(quota.Limit * 0.9);
    /// <summary>Trims history and output. File deletion happens outside the database gate (see <see cref="CleanOutputQueueAsync"/>).</summary>
    public async Task MaintainAsync()
    {
        await outputGate.WaitAsync().ConfigureAwait(false);
        try
        {
            await CleanOutputQueueAsync().ConfigureAwait(false);
            var completed = await Locked(async () =>
            {
                await PruneEventsAsync().ConfigureAwait(false);
                var limits = new Dictionary<Guid, int>();
                using (var cmd = Command("SELECT id,json FROM programs")) using (var r = await cmd.ExecuteReaderAsync().ConfigureAwait(false))
                    while (await r.ReadAsync().ConfigureAwait(false)) limits[Guid.Parse(r.GetString(0))] = JsonSerializer.Deserialize<ProgramConfig>(r.GetString(1))!.Policy.HistoryLimit;
                var items = new List<(Guid Id, Guid Program, string Directory, bool Prune)>(); var counts = new Dictionary<Guid, int>();
                using (var cmd = Command("SELECT id,program_id,log_directory FROM runs WHERE ended IS NOT NULL ORDER BY started DESC")) using (var r = await cmd.ExecuteReaderAsync().ConfigureAwait(false))
                    while (await r.ReadAsync().ConfigureAwait(false)) { var program = Guid.Parse(r.GetString(1)); counts[program] = counts.GetValueOrDefault(program) + 1; items.Add((Guid.Parse(r.GetString(0)), program, r.IsDBNull(2) ? "" : r.GetString(2), counts[program] > limits.GetValueOrDefault(program, 50))); }
                return items;
            }).ConfigureAwait(false);
            var applied = new List<(Guid Id, bool Prune)>();
            foreach (var item in completed.Where(x => x.Prune).Concat(OverQuotaTarget() ? completed.Where(x => !x.Prune).Reverse() : []))
            {
                // Runs without a recorded directory (or pointing to external files) still have their metadata pruned when over HistoryLimit.
                if (item.Directory.Length > 0)
                {
                    var removal = RemoveOwnedOutput(item.Program, item.Id, item.Directory);
                    if (removal == OutputRemoval.Retry) continue;
                    if (!item.Prune && removal != OutputRemoval.Removed) continue;
                }
                applied.Add((item.Id, item.Prune));
                if (!item.Prune && !OverQuotaTarget()) break;
            }
            if (applied.Count > 0)
            {
                await Locked(async () =>
                {
                    // A row that changed meanwhile (its program was deleted) simply matches nothing here.
                    using var tx = db.BeginTransaction();
                    foreach (var (id, prune) in applied)
                    {
                        using var cmd = Command(prune ? "DELETE FROM runs WHERE id=$id AND ended IS NOT NULL" : "UPDATE runs SET log_directory=NULL WHERE id=$id AND ended IS NOT NULL", ("$id", id.ToString()));
                        cmd.Transaction = tx; await cmd.ExecuteNonQueryAsync().ConfigureAwait(false);
                    }
                    tx.Commit(); RunsChanged();
                }).ConfigureAwait(false);
            }
            ReclaimActiveRotatedSegments();
        }
        finally { outputGate.Release(); }
    }
    public async ValueTask DisposeAsync()
    {
        await outputGate.WaitAsync().ConfigureAwait(false);
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            try
            {
                using var cmd = Command("PRAGMA optimize; PRAGMA wal_checkpoint(TRUNCATE);");
                await cmd.ExecuteNonQueryAsync().ConfigureAwait(false);
            }
            catch (SqliteException) { }
            await db.DisposeAsync().ConfigureAwait(false);
        }
        finally { gate.Release(); gate.Dispose(); outputGate.Release(); outputGate.Dispose(); }
    }
}
