using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;
using Barback.Core;
using Barback.Storage;
using Microsoft.Win32;
namespace Barback.App;

public sealed class ShellIntegration : IDisposable
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValueName = "Barback";

    public string Root { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Barback");
    public AppLog? Log { get; set; }
    private readonly NotificationThrottle throttle = new();
    public bool NotificationsEnabled { get; set; } = true;
    public Action<string, string, Guid?>? NotificationSender { get; set; }

    private static string Body(EventRecord e) => e.Type switch
    {
        "Fatal" => Text.Format("NotifyFatal", Summary(Text.LocalizeLegacyCoreError(e.Detail) ?? e.Detail)),
        "RunFailed" => e.ExitCode is uint code ? Text.Format("NotifyRunFailed", code, $"0x{code:X8}") : Text.Get("NotifyRunFailedUnknown"),
        "RunTimeout" => Text.Get("NotifyRunTimeout"),
        "CleanupFailed" => Text.Get("NotifyCleanupFailed"),
        "LogIncomplete" => Text.Get("NotifyLogIncomplete"),
        "AppInterrupted" => Text.Get("NotifyAppInterrupted"),
        _ => Text.Get("Error")
    };
    private static string Summary(string detail) { var line = detail.Split('\n')[0].Trim(); return line.Length <= 160 ? line : line[..160] + "…"; }

    public void Notify(EventRecord e, string? programName)
    {
        if (!NotificationsEnabled || !throttle.ShouldNotify(e)) return;
        try { NotificationSender?.Invoke(programName ?? "Barback", Body(e), e.ProgramId); }
        catch (Exception ex) { Log?.Error("notification", "Could not show a notification.", ex); }
    }

    /// <summary>A resource-key suffix ("Startup" + value), never display text.</summary>
    public Task<string> StartupStateAsync()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            var value = key?.GetValue(RunValueName) as string;
            return Task.FromResult(string.IsNullOrWhiteSpace(value) ? "Disabled" : "Enabled");
        }
        catch { return Task.FromResult("Unavailable"); }
    }

    public Task SetStartupAsync(bool enable)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true)
            ?? throw new InvalidOperationException("Could not open current-user startup registry key.");
        if (!enable) { key.DeleteValue(RunValueName, throwOnMissingValue: false); return Task.CompletedTask; }
        var exe = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exe)) throw new InvalidOperationException("Could not determine the Barback executable path.");
        key.SetValue(RunValueName, $"\"{exe}\" --startup", RegistryValueKind.String);
        return Task.CompletedTask;
    }

    public static void Open(string path)
    {
        using var process = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }

    public async Task DiagnosticsAsync(string destination, Supervisor supervisor, SqliteStore store)
    {
        var temp = Path.Combine(Path.GetTempPath(), "barback-diagnostics-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(temp);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(temp, "system.json"), JsonSerializer.Serialize(new { app = typeof(App).Assembly.GetName().Version?.ToString(), architecture = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString(), os = Environment.OSVersion.ToString(), schema = SqliteStore.SchemaVersion }));
            var configs = supervisor.Snapshot.Select(x => new { x.Config.Id, x.Config.Name, x.Config.Kind, x.Config.Enabled, x.Config.Version, x.Runtime.Phase, x.Runtime.Generation, x.Runtime.ExitCode, mode = x.Config.Launch.Mode, stop = x.Config.Launch.StopMode, environmentKeys = x.Config.Launch.Environment.Select(e => new { e.Key, e.Sensitive, e.Remove }) });
            await File.WriteAllTextAsync(Path.Combine(temp, "config-structure.json"), JsonSerializer.Serialize(configs));
            // Event details may contain OS-generated command paths; export stable fields only.
            await File.WriteAllTextAsync(Path.Combine(temp, "events.json"), JsonSerializer.Serialize((await store.EventsAsync()).Select(e => new { e.At, e.Type, e.ProgramId, e.RunId })));
            // Barback's own log (never program output); opened with shared access because it is still being written.
            var appLogs = Path.Combine(Root, "logs", "app");
            if (Directory.Exists(appLogs))
            {
                var target = Path.Combine(temp, "app-log"); Directory.CreateDirectory(target);
                foreach (var file in Directory.GetFiles(appLogs, "barback.log*"))
                {
                    try
                    {
                        await using var source = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                        await using var copy = new FileStream(Path.Combine(target, Path.GetFileName(file)), FileMode.Create, FileAccess.Write);
                        await source.CopyToAsync(copy);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                }
            }
            // A confirmed overwrite must replace the existing file, so build the archive beside it and move it into place.
            var staging = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try { ZipFile.CreateFromDirectory(temp, staging); File.Move(staging, destination, overwrite: true); }
            finally { if (File.Exists(staging)) File.Delete(staging); }
        }
        finally { Directory.Delete(temp, true); }
    }

    public void Dispose() { }
}
