using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SearchBrowser.Models;

namespace SearchBrowser.Services;

/// <summary>
/// Encrypted local password vault with strict host matching and autofill script builder.
/// </summary>
public sealed class PasswordVaultService
{
    private static readonly byte[] Entropy = "SearchBrowser.Vault.v1"u8.ToArray();
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly string _vaultPath;
    private readonly StorageService? _storage;
    private readonly ISecretProtector? _protector;

    public PasswordVaultService(StorageService storage, ISecretProtector? protector = null)
        : this(storage.VaultPath, storage, protector)
    {
    }

    public PasswordVaultService(string vaultFilePath, StorageService? storage = null, ISecretProtector? protector = null)
    {
        _vaultPath = vaultFilePath;
        _storage = storage;
        _protector = protector;
    }

    public List<VaultCredential> LoadAll()
    {
        try
        {
            if (!File.Exists(_vaultPath))
                return [];

            var protectedBytes = File.ReadAllBytes(_vaultPath);
            if (protectedBytes.Length == 0)
                return [];

            var plainBytes = PlatformSecurityDefaults.RequireSecretProtector(_protector).Unprotect(protectedBytes, Entropy);
            var json = Encoding.UTF8.GetString(plainBytes);
            return JsonSerializer.Deserialize<List<VaultCredential>>(json, JsonOptions) ?? [];
        }
        catch (Exception ex)
        {
            _storage?.LogError("PasswordVault.LoadAll", ex);
            return [];
        }
    }

    public void SaveAll(IEnumerable<VaultCredential> credentials)
    {
        var list = credentials
            .OrderBy(c => c.SiteHost, StringComparer.OrdinalIgnoreCase)
            .ThenBy(c => c.Username, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var dir = Path.GetDirectoryName(_vaultPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var json = JsonSerializer.Serialize(list, JsonOptions);
        var plainBytes = Encoding.UTF8.GetBytes(json);
        var protectedBytes = PlatformSecurityDefaults.RequireSecretProtector(_protector).Protect(plainBytes, Entropy);

        var tmp = $"{_vaultPath}.{Guid.NewGuid():N}.tmp";
        File.WriteAllBytes(tmp, protectedBytes);
        File.Move(tmp, _vaultPath, overwrite: true);
    }

    public void AddOrUpdate(VaultCredential credential)
    {
        credential.SiteHost = NormalizeCredentialOrigin(credential.SiteHost)
            ?? throw new ArgumentException("A valid HTTPS site origin is required.", nameof(credential));
        credential.UpdatedUtc = DateTime.UtcNow;

        var all = LoadAll();
        int idx = all.FindIndex(c => string.Equals(c.Id, credential.Id, StringComparison.Ordinal));
        if (idx >= 0)
            all[idx] = credential;
        else
            all.Add(credential);

        SaveAll(all);
    }

    public void Delete(string id)
    {
        var all = LoadAll();
        all.RemoveAll(c => string.Equals(c.Id, id, StringComparison.Ordinal));
        SaveAll(all);
    }

    public List<VaultCredential> FindMatchingForHost(string? host)
    {
        return FindMatchingForOrigin(host);
    }

    public List<VaultCredential> FindMatchingForOrigin(string? origin)
    {
        var normalizedOrigin = NormalizeCredentialOrigin(origin);
        if (normalizedOrigin == null)
            return [];

        return LoadAll()
            .Where(c => string.Equals(normalizedOrigin, NormalizeCredentialOrigin(c.SiteHost), StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    public static string? NormalizeCredentialOrigin(string? site)
    {
        if (string.IsNullOrWhiteSpace(site))
            return null;
        var origin = PermissionService.NormalizeOrigin(site.Contains("://", StringComparison.Ordinal) ? site : "https://" + site);
        return origin?.StartsWith("https://", StringComparison.OrdinalIgnoreCase) == true ? origin : null;
    }

    public static string GetAutofillScript(string username, string password)
    {
        var userJson = JsonSerializer.Serialize(username);
        var passJson = JsonSerializer.Serialize(password);
        return $$"""
            (() => {
                const userVal = {{userJson}};
                const passVal = {{passJson}};

                const setInput = (el, val) => {
                    if (!el) return;
                    const setter = Object.getOwnPropertyDescriptor(window.HTMLInputElement.prototype, 'value')?.set;
                    if (setter) setter.call(el, val);
                    else el.value = val;
                    el.dispatchEvent(new Event('input', { bubbles: true }));
                    el.dispatchEvent(new Event('change', { bubbles: true }));
                };

                const isVisible = (el) => {
                    if (!el || el.disabled || el.readOnly) return false;
                    const r = el.getBoundingClientRect();
                    return r.width > 0 && r.height > 0;
                };

                const pwFields = Array.from(document.querySelectorAll('input[type="password"]')).filter(isVisible);
                const pw = pwFields[0] || null;
                const allInputs = Array.from(document.querySelectorAll('input')).filter(isVisible);

                let userField = null;
                if (pw) {
                    const pwIdx = allInputs.indexOf(pw);
                    for (let i = pwIdx - 1; i >= 0; i--) {
                        const t = (allInputs[i].type || 'text').toLowerCase();
                        if (t === 'email' || t === 'text' || t === 'tel' || t === 'search') {
                            userField = allInputs[i];
                            break;
                        }
                    }
                } else {
                    userField = allInputs.find(el => {
                        const t = (el.type || 'text').toLowerCase();
                        const n = ((el.name || '') + ' ' + (el.id || '') + ' ' + (el.autocomplete || '')).toLowerCase();
                        return (t === 'email' || t === 'text') && /user|email|login|account|name/.test(n);
                    }) || null;
                }

                if (userField && userVal) setInput(userField, userVal);
                if (pw && passVal) setInput(pw, passVal);
                return JSON.stringify({ filledUser: !!userField, filledPass: !!pw });
            })();
            """;
    }

}
