namespace Slightshot.Core;

/// Tracks custom export directories and removes abandoned staging files
/// (.slightshot-*.mp4 / .slightshot-*.gif) left behind after a crash or forced kill.
public static class ExportStagingCleanup
{
    private const string Prefix = ".slightshot-";
    private static readonly string[] Extensions = [".mp4", ".gif"];
    public static readonly TimeSpan AbandonAge = TimeSpan.FromMinutes(2);

    public static void RememberFolder(string manifestPath, string directory)
    {
        if (string.IsNullOrWhiteSpace(directory)) return;
        string full = Path.GetFullPath(directory);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(manifestPath)!);
            var folders = ReadFolders(manifestPath);
            if (!folders.Add(full)) return;
            File.WriteAllLines(manifestPath, folders);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    public static int Sweep(string manifestPath, string? defaultSaveDirectory, DateTime utcNow)
    {
        var folders = ReadFolders(manifestPath);
        if (!string.IsNullOrWhiteSpace(defaultSaveDirectory))
            folders.Add(Path.GetFullPath(defaultSaveDirectory));

        int removed = 0;
        var remaining = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string folder in folders)
        {
            if (!Directory.Exists(folder)) continue;
            bool hadFreshStaging = false;
            try
            {
                foreach (string file in Directory.EnumerateFiles(folder, Prefix + "*"))
                {
                    if (!IsStagingFile(file)) continue;
                    DateTime modified = File.GetLastWriteTimeUtc(file);
                    if (utcNow - modified < AbandonAge) { hadFreshStaging = true; continue; }
                    try { File.Delete(file); removed++; }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { hadFreshStaging = true; }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            if (hadFreshStaging) remaining.Add(folder);
        }

        try
        {
            if (remaining.Count == 0)
            {
                if (File.Exists(manifestPath)) File.Delete(manifestPath);
            }
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(manifestPath)!);
                File.WriteAllLines(manifestPath, remaining);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return removed;
    }

    public static bool IsStagingFile(string path)
    {
        string name = Path.GetFileName(path);
        if (!name.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)) return false;
        foreach (string ext in Extensions)
            if (name.EndsWith(ext, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private static HashSet<string> ReadFolders(string manifestPath)
    {
        var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (!File.Exists(manifestPath)) return folders;
            foreach (string line in File.ReadAllLines(manifestPath))
                if (!string.IsNullOrWhiteSpace(line)) folders.Add(line.Trim());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return folders;
    }
}
