namespace HeyGenda.Persistence;

/// <summary>
/// Mail attachments opened from the reader are written to a private folder under %TEMP%\heygenda-open so Windows can
/// hand them to the right app (AL1-SPEC-0020 CTRL13-03). Folders older than a day are removed at the next start:
/// late enough that an app still showing the file is not affected, and anything in use is skipped and tried again
/// next time.
/// </summary>
public static class OpenedAttachments
{
    public static readonly TimeSpan KeepFor = TimeSpan.FromDays(1);

    public static string Root(string? tempRoot = null) => Path.Combine(tempRoot ?? Path.GetTempPath(), "heygenda-open");

    /// <summary>A new, empty folder for one opened attachment.</summary>
    public static string NewFolder(string? tempRoot = null)
    {
        var folder = Path.Combine(Root(tempRoot), Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(folder);
        return folder;
    }

    /// <summary>Deletes folders (and loose files) last written before <paramref name="now"/> minus <see cref="KeepFor"/>.
    /// Returns how many were removed; never throws.</summary>
    public static int Prune(DateTime nowUtc, string? tempRoot = null)
    {
        var root = Root(tempRoot);
        var removed = 0;
        try
        {
            if (!Directory.Exists(root))
                return 0;
            var cutoff = nowUtc - KeepFor;
            foreach (var entry in new DirectoryInfo(root).EnumerateFileSystemInfos())
            {
                try
                {
                    // Only this app's own entries: no links are followed out of the folder.
                    if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    {
                        entry.Delete();
                        removed++;
                        continue;
                    }
                    if (LastWriteUtc(entry) >= cutoff)
                        continue;
                    if (entry is DirectoryInfo folder)
                        folder.Delete(recursive: true);
                    else
                        entry.Delete();
                    removed++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Still open in another app: next start.
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
        return removed;
    }

    private static DateTime LastWriteUtc(FileSystemInfo entry)
    {
        var latest = entry.LastWriteTimeUtc;
        if (entry is DirectoryInfo folder)
            foreach (var file in folder.EnumerateFiles("*", SearchOption.AllDirectories))
                if (file.LastWriteTimeUtc > latest)
                    latest = file.LastWriteTimeUtc;
        return latest;
    }
}
