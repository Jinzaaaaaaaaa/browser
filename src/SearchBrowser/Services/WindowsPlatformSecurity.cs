using System.IO;
using System.Runtime.CompilerServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;

namespace SearchBrowser.Services;

internal static class WindowsPlatformBootstrap
{
    [ModuleInitializer]
    internal static void RegisterDefaults()
    {
        PlatformSecurityDefaults.DefaultSecretProtector ??= new WindowsDpapiSecretProtector();
        PlatformSecurityDefaults.DefaultDirectorySecurity ??= new WindowsDataDirectorySecurity();
    }
}

public sealed class WindowsDpapiSecretProtector : ISecretProtector
{
    public byte[] Protect(byte[] plaintext, byte[] optionalEntropy) =>
        ProtectedData.Protect(plaintext, optionalEntropy, DataProtectionScope.CurrentUser);

    public byte[] Unprotect(byte[] protectedBytes, byte[] optionalEntropy) =>
        ProtectedData.Unprotect(protectedBytes, optionalEntropy, DataProtectionScope.CurrentUser);
}

public sealed class WindowsDataDirectorySecurity : IDataDirectorySecurity
{
    public bool Apply(string dataDirectory, Action<string, string, Action> measure)
    {
        measure("CheckDataDirectory", dataDirectory, () =>
        {
            if ((File.GetAttributes(dataDirectory) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("The browser data directory cannot be a symbolic link or junction.");
        });

        SecurityIdentifier? userSid = null;
        SecurityIdentifier? systemSid = null;
        measure("ResolveWindowsSids", dataDirectory, () =>
        {
            userSid = WindowsIdentity.GetCurrent().User
                ?? throw new InvalidOperationException("The current Windows user SID is unavailable.");
            systemSid = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        });

        var currentUserSid = userSid ?? throw new InvalidOperationException("The current Windows user SID is unavailable.");
        var localSystemSid = systemSid ?? throw new InvalidOperationException("The Local System SID is unavailable.");

        measure("ProtectDirectory", dataDirectory, () =>
            ProtectDirectory(dataDirectory, currentUserSid, localSystemSid));
        measure("EnumerateAndProtectDirectories", dataDirectory, () =>
        {
            foreach (var path in Directory.EnumerateDirectories(dataDirectory))
            {
                measure("ProtectDirectory", path, () =>
                {
                    if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                        throw new InvalidDataException("Browser data folders cannot be symbolic links or junctions.");
                    ProtectDirectory(path, currentUserSid, localSystemSid);
                });
            }
        });
        measure("EnumerateAndProtectFiles", dataDirectory, () =>
        {
            foreach (var path in Directory.EnumerateFiles(dataDirectory))
            {
                measure("ProtectFile", path, () =>
                {
                    if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                        throw new InvalidDataException("Browser data files cannot be symbolic links.");
                    ProtectFile(path, currentUserSid, localSystemSid);
                });
            }
        });

        return true;
    }

    private static void ProtectDirectory(string path, SecurityIdentifier userSid, SecurityIdentifier systemSid)
    {
        var inheritance = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        var directory = new DirectoryInfo(path);
        if (HasExpectedAccessRules(directory.GetAccessControl(), userSid, systemSid, inheritance))
            return;

        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new FileSystemAccessRule(userSid, FileSystemRights.FullControl, inheritance, PropagationFlags.None, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(systemSid, FileSystemRights.FullControl, inheritance, PropagationFlags.None, AccessControlType.Allow));
        directory.SetAccessControl(security);
    }

    private static void ProtectFile(string path, SecurityIdentifier userSid, SecurityIdentifier systemSid)
    {
        var file = new FileInfo(path);
        if (HasExpectedAccessRules(file.GetAccessControl(), userSid, systemSid, InheritanceFlags.None))
            return;

        var security = new FileSecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new FileSystemAccessRule(userSid, FileSystemRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(systemSid, FileSystemRights.FullControl, AccessControlType.Allow));
        file.SetAccessControl(security);
    }

    private static bool HasExpectedAccessRules(
        FileSystemSecurity security,
        SecurityIdentifier userSid,
        SecurityIdentifier systemSid,
        InheritanceFlags inheritance)
    {
        if (!security.AreAccessRulesProtected)
            return false;

        var rules = security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier))
            .OfType<FileSystemAccessRule>()
            .ToArray();

        return rules.Length == 2 &&
               rules.All(rule => rule.AccessControlType == AccessControlType.Allow &&
                                 rule.FileSystemRights == FileSystemRights.FullControl &&
                                 rule.InheritanceFlags == inheritance &&
                                 rule.PropagationFlags == PropagationFlags.None &&
                                 !rule.IsInherited) &&
               rules.Any(rule => rule.IdentityReference.Equals(userSid)) &&
               rules.Any(rule => rule.IdentityReference.Equals(systemSid));
    }
}
