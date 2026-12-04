using System.IO;

namespace SearchBrowser.Installer.Services;

/// <summary>Replaces package files in place; profile data and unrelated files are never removed.</summary>
public static class PortableUpdateFiles
{
    public static void Apply(string staging, string application, string data, string backup)
    {
        application = Path.GetFullPath(application);
        data = Path.GetFullPath(data);
        string dataPrefix = Path.TrimEndingDirectorySeparator(data) + Path.DirectorySeparatorChar;
        var changes = new List<(string Target, string Saved, bool Existed)>();
        try
        {
            foreach (string source in Directory.EnumerateFiles(staging, "*", SearchOption.AllDirectories).OrderBy(path => path, StringComparer.Ordinal))
            {
                string relative = Path.GetRelativePath(staging, source);
                string target = Path.GetFullPath(Path.Combine(application, relative));
                if (!target.StartsWith(Path.TrimEndingDirectorySeparator(application) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Update file escapes the application directory.");
                if (target.Equals(data, StringComparison.OrdinalIgnoreCase) || target.StartsWith(dataPrefix, StringComparison.OrdinalIgnoreCase)) continue;
                for (string? current = target; current != null; current = Path.GetDirectoryName(current))
                {
                    try
                    {
                        if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                            throw new IOException("Updating through a symbolic link or junction is not supported.");
                    }
                    catch (FileNotFoundException) { }
                    catch (DirectoryNotFoundException) { }
                }
                string saved = Path.Combine(backup, relative);
                bool existed = File.Exists(target);
                if (existed)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(saved)!);
                    File.Copy(target, saved);
                }
                changes.Add((target, saved, existed));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(source, target, overwrite: true);
            }
        }
        catch (Exception failure)
        {
            var errors = new List<Exception> { failure };
            foreach (var change in changes.AsEnumerable().Reverse())
            {
                try
                {
                    if (change.Existed) File.Copy(change.Saved, change.Target, overwrite: true);
                    else if (File.Exists(change.Target)) File.Delete(change.Target);
                }
                catch (Exception rollback) when (rollback is IOException or UnauthorizedAccessException) { errors.Add(rollback); }
            }
            if (errors.Count > 1) throw new AggregateException($"Update failed and rollback needs recovery from {backup}.", errors);
            throw;
        }
    }
}
