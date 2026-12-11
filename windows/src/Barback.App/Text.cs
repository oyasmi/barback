using System.Globalization;
using System.Resources;
using Barback.Core;
namespace Barback.App;

public static class Text
{
    private static readonly ResourceManager Resources = new("Barback.App.Resources.Strings", typeof(Text).Assembly);
    private static readonly Dictionary<string, string> LegacyCoreErrors = new(StringComparer.Ordinal)
    {
        ["Startup retries exhausted."] = CoreErrorCodes.StartupRetriesExhausted,
        ["Automatic restart storm limit reached."] = CoreErrorCodes.RestartStormLimit,
        ["Persisted automatic restart storm limit reached."] = CoreErrorCodes.PersistedRestartStormLimit,
        ["Process tree cleanup could not be confirmed; retry cleanup."] = CoreErrorCodes.CleanupUnconfirmed,
        ["Process tree cleanup could not be confirmed."] = CoreErrorCodes.CleanupUnconfirmed,
        ["Failed launch cleanup could not be confirmed."] = CoreErrorCodes.FailedLaunchCleanupUnconfirmed,
        ["Automatic retry stopped."] = "EventFatal"
    };
    public static string Get(string key) => Resources.GetString(key, CultureInfo.CurrentUICulture) ?? key;
    public static string Format(string key, params object[] arguments) => string.Format(CultureInfo.CurrentUICulture, Get(key), arguments);
    public static string Status(Phase phase) => Get("Phase" + phase);
    public static string Option(object value) => Get("Option" + value);
    public static string FieldError(FieldError error) => error.Code is string code
        ? (error.Arguments is { Length: > 0 } args ? Format(code, args) : Get(code))
        : error.Message;
    public static string FieldErrorWithLabel(FieldError error) => Format("FieldErrorFormat", Get(error.Field), FieldError(error));
    public static string? RuntimeError(RuntimeState state)
    {
        if (state.ErrorCode is string code) return state.ErrorArguments is { Length: > 0 } args ? Format(code, args) : Get(code);
        return LocalizeLegacyCoreError(state.Error);
    }
    public static string? LocalizeLegacyCoreError(string? raw)
    {
        if (raw is null) return null;
        return LegacyCoreErrors.TryGetValue(raw, out var key) ? Get(key) : raw;
    }
    public static string Describe(Exception ex) => ex switch
    {
        ConfigurationValidationException validation => string.Join("\n", validation.Errors.Select(FieldErrorWithLabel)),
        LocalizedCoreException core => core.Arguments.Length > 0 ? Format(core.Code, core.Arguments) : Get(core.Code),
        ConfigurationConflictException => Get("ErrorConfigurationConflict"),
        DuplicateProgramNameException duplicate => Format("ErrorDuplicateProgramName", string.Join(", ", duplicate.Names)),
        _ => ex.Message
    };
    /// <summary>Formats a Windows DWORD exit code, always pairing hex with decimal for large NTSTATUS/HRESULT codes.</summary>
    public static string FormatExitCode(uint code) => code >= 0x10000
        ? $"{code} (0x{code:X8})"
        : code.ToString(CultureInfo.InvariantCulture);
    public static string FormatSize(long bytes)
    {
        long value = Math.Max(0, bytes);
        if (value >= 1L << 30) return (value / (double)(1L << 30)).ToString("0.#", CultureInfo.CurrentUICulture) + " GiB";
        if (value >= 1L << 20) return (value / 1048576d).ToString(value < 10L << 20 ? "0.#" : "0", CultureInfo.CurrentUICulture) + " MiB";
        if (value >= 1024) return (value / 1024d).ToString(value < 10 * 1024 ? "0.#" : "0", CultureInfo.CurrentUICulture) + " KiB";
        return value.ToString(CultureInfo.InvariantCulture) + " B";
    }
}
