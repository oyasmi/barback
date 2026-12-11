namespace Barback.Core;

/// <summary>Optimistic version check failed; the caller should reload and merge. Not a storage fault.</summary>
public sealed class ConfigurationConflictException(string? message = null, Exception? inner = null)
    : Exception(message ?? "Configuration version conflict. Preserve your draft and reload before saving.", inner);

/// <summary>A program name collides (case-insensitively) with an existing one. Not a storage fault.</summary>
public sealed class DuplicateProgramNameException : Exception
{
    public IReadOnlyList<string> Names { get; }
    public DuplicateProgramNameException(IEnumerable<string> names, Exception? inner = null)
        : base("A program with this name already exists: " + string.Join(", ", names), inner) => Names = names.ToArray();
    public DuplicateProgramNameException(string name, Exception? inner = null) : this([name], inner) { }
}

/// <summary>Configuration validation failed; carries structured field errors for UI localization.</summary>
public sealed class ConfigurationValidationException(IReadOnlyList<FieldError> errors)
    : ArgumentException(string.Join("\n", errors.Select(e => $"{e.Field}: {e.Message}")))
{
    public IReadOnlyList<FieldError> Errors { get; } = errors;
}

/// <summary>Operation rejected by core rules; carries a stable resource key and arguments for UI localization.</summary>
public sealed class LocalizedCoreException(string code, string fallbackMessage, params string[] arguments)
    : InvalidOperationException(fallbackMessage)
{
    public string Code { get; } = code;
    public string[] Arguments { get; } = arguments;
}
