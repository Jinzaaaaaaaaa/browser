using SearchBrowser.Models;

namespace SearchBrowser.Services;

/// <summary>
/// Cross-platform application version metadata shared across desktop and mobile targets.
/// </summary>
public static class AppVersionInfo
{
    public const string CurrentVersion = "1.4.10";
}

/// <summary>
/// Encrypts and decrypts local secrets (password vault, remembered sync passphrase)
/// using the host OS security facility (Windows DPAPI or Android Keystore AES-GCM).
/// </summary>
public interface ISecretProtector
{
    byte[] Protect(byte[] plaintext, byte[] optionalEntropy);
    byte[] Unprotect(byte[] protectedBytes, byte[] optionalEntropy);
}

/// <summary>
/// Optional platform-specific ACL / permission hardening for the browser Data directory.
/// </summary>
public interface IDataDirectorySecurity
{
    bool Apply(string dataDirectory, Action<string, string, Action> measure);
}

/// <summary>
/// Process-wide defaults wired by desktop or mobile entrypoints so parameterless core services work uniformly.
/// </summary>
public static class PlatformSecurityDefaults
{
    public static ISecretProtector? DefaultSecretProtector { get; set; }
    public static IDataDirectorySecurity? DefaultDirectorySecurity { get; set; }
    public static Func<string>? DefaultDataDirectoryResolver { get; set; }
    public static Func<string, string?>? ReadBundledAsset { get; set; }

    internal static ISecretProtector RequireSecretProtector(ISecretProtector? overrideProtector = null) =>
        overrideProtector ?? DefaultSecretProtector ?? throw new PlatformNotSupportedException(
            "No ISecretProtector has been configured for this platform.");
}
