using System.Security.Cryptography;
using Barback.Core;
namespace Barback.Storage;

/// <summary>DPAPI codec for program-level sensitive environment entries.</summary>
public static class SecretEnvironment
{
    /// <summary>Values that cannot be decrypted (other account, lost DPAPI key, or portable export) become re-entry placeholders instead of failing the load.</summary>
    public static EnvironmentEntry Decode(EnvironmentEntry entry, ISecretProtector protector, bool encrypted = true)
    {
        if (!entry.Sensitive || entry.Remove) return entry with { Value = entry.Remove ? null : entry.Value, NeedsInput = false };
        if (!encrypted || entry.NeedsInput) return entry with { Value = null, NeedsInput = true };
        try { return entry with { Value = protector.Unprotect(entry.Value ?? "") }; }
        catch (Exception ex) when (ex is InvalidOperationException or CryptographicException or FormatException) { return entry with { Value = null, NeedsInput = true }; }
    }

    public static EnvironmentEntry Encode(EnvironmentEntry entry, ISecretProtector protector)
    {
        if (entry.Remove) return entry with { Value = null, NeedsInput = false };
        if (!entry.Sensitive) return entry with { NeedsInput = false };
        if (entry.NeedsInput) return entry with { Value = null };
        return entry with { Value = protector.Protect(entry.Value ?? "") };
    }
}
