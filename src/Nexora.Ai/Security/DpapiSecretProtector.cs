using System.Security.Cryptography;
using System.Text;
using Nexora.Core.Abstractions;

namespace Nexora.Ai.Security;

/// <summary>
/// Encrypts and decrypts local API keys using Windows DPAPI scoped to the current Windows user.
/// </summary>
public sealed class DpapiSecretProtector : ISecretProtector
{
    private static readonly byte[] AppEntropy = Encoding.UTF8.GetBytes("Nexora.LocalSecrets.v1");

    /// <inheritdoc />
    public string Protect(string plaintext)
    {
        ArgumentException.ThrowIfNullOrEmpty(plaintext);

        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("DPAPI secret protection requires Windows.");
        }

        byte[] rawBytes = Encoding.UTF8.GetBytes(plaintext);
        byte[] encrypted = ProtectedData.Protect(rawBytes, AppEntropy, DataProtectionScope.CurrentUser);
        return Convert.ToBase64String(encrypted);
    }

    /// <inheritdoc />
    public string Unprotect(string protectedPayload)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(protectedPayload);

        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("DPAPI secret protection requires Windows.");
        }

        byte[] encrypted = Convert.FromBase64String(protectedPayload);
        byte[] rawBytes = ProtectedData.Unprotect(encrypted, AppEntropy, DataProtectionScope.CurrentUser);
        return Encoding.UTF8.GetString(rawBytes);
    }
}
