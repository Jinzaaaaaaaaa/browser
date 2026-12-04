using System.Buffers.Binary;
using System.Security.Cryptography;
using Android.Security.Keystore;
using Java.Security;
using Javax.Crypto;
using Javax.Crypto.Spec;
using SearchBrowser.Services;

namespace Xer.Mobile.Platforms.Android;

/// <summary>
/// Encrypts and decrypts Xer secrets (Password Vault and Sync passphrase) using an
/// AES-256-GCM master key stored in AndroidKeyStore.
/// </summary>
public sealed class AndroidKeystoreSecretProtector : ISecretProtector
{
    private const string KeyStoreProvider = "AndroidKeyStore";
    private const string KeyAlias = "XerBrowserVaultKey_v1";
    private const string Transformation = "AES/GCM/NoPadding";
    private const int GcmTagBits = 128;
    private static readonly byte[] MagicHeader = "XERK1"u8.ToArray();
    private readonly object _keyLock = new();

    public byte[] Protect(byte[] plaintext, byte[] optionalEntropy)
    {
        ArgumentNullException.ThrowIfNull(plaintext);
        var key = GetOrCreateSecretKey();
        var cipher = Cipher.GetInstance(Transformation)
            ?? throw new InvalidOperationException("AES/GCM/NoPadding cipher unavailable.");
        cipher.Init(Javax.Crypto.CipherMode.EncryptMode, key);
        if (optionalEntropy is { Length: > 0 })
            cipher.UpdateAAD(optionalEntropy);

        var iv = cipher.GetIV() ?? throw new InvalidOperationException("Keystore IV generation failed.");
        var encrypted = cipher.DoFinal(plaintext) ?? throw new InvalidOperationException("Keystore encryption failed.");

        var result = new byte[MagicHeader.Length + 1 + iv.Length + encrypted.Length];
        MagicHeader.CopyTo(result, 0);
        result[MagicHeader.Length] = (byte)iv.Length;
        iv.CopyTo(result, MagicHeader.Length + 1);
        encrypted.CopyTo(result, MagicHeader.Length + 1 + iv.Length);
        return result;
    }

    public byte[] Unprotect(byte[] protectedBytes, byte[] optionalEntropy)
    {
        ArgumentNullException.ThrowIfNull(protectedBytes);
        if (protectedBytes.Length <= MagicHeader.Length + 1 ||
            !protectedBytes.AsSpan(0, MagicHeader.Length).SequenceEqual(MagicHeader))
        {
            throw new CryptographicException("Invalid Android Keystore secret payload.");
        }

        int ivLength = protectedBytes[MagicHeader.Length];
        int cipherOffset = MagicHeader.Length + 1 + ivLength;
        if (ivLength < 12 || cipherOffset >= protectedBytes.Length)
            throw new CryptographicException("Corrupted Android Keystore secret header.");

        var iv = protectedBytes.AsSpan(MagicHeader.Length + 1, ivLength).ToArray();
        var ciphertext = protectedBytes.AsSpan(cipherOffset).ToArray();

        var key = GetOrCreateSecretKey();
        var cipher = Cipher.GetInstance(Transformation)
            ?? throw new InvalidOperationException("AES/GCM/NoPadding cipher unavailable.");
        cipher.Init(Javax.Crypto.CipherMode.DecryptMode, key, new GCMParameterSpec(GcmTagBits, iv));
        if (optionalEntropy is { Length: > 0 })
            cipher.UpdateAAD(optionalEntropy);

        return cipher.DoFinal(ciphertext) ?? [];
    }

    private ISecretKey GetOrCreateSecretKey()
    {
        lock (_keyLock)
        {
            var keyStore = KeyStore.GetInstance(KeyStoreProvider)
                ?? throw new InvalidOperationException("AndroidKeyStore provider is unavailable.");
            keyStore.Load(null);

            if (keyStore.ContainsAlias(KeyAlias))
            {
                var entry = keyStore.GetEntry(KeyAlias, null) as KeyStore.SecretKeyEntry;
                if (entry?.SecretKey != null)
                    return entry.SecretKey;
            }

            var generator = KeyGenerator.GetInstance(KeyProperties.KeyAlgorithmAes, KeyStoreProvider)
                ?? throw new InvalidOperationException("AndroidKeyStore AES KeyGenerator unavailable.");
            var spec = new KeyGenParameterSpec.Builder(
                    KeyAlias,
                    KeyStorePurpose.Encrypt | KeyStorePurpose.Decrypt)
                .SetBlockModes(KeyProperties.BlockModeGcm)
                .SetEncryptionPaddings(KeyProperties.EncryptionPaddingNone)
                .SetKeySize(256)
                .Build();
            generator.Init(spec);
            return generator.GenerateKey()
                ?? throw new InvalidOperationException("Failed to generate AndroidKeyStore master key.");
        }
    }
}
