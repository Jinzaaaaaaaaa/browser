namespace SearchBrowser.Models;

/// <summary>
/// A credential entry encrypted at rest via Windows DPAPI in Data\vault.dat.
/// </summary>
public sealed class VaultCredential
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string SiteHost { get; set; } = string.Empty;
    public string Username { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;
    public string Notes { get; set; } = string.Empty;
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;
}
