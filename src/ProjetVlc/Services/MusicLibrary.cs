using ProjetVlc.Models;
using TagLibFile = TagLib.File;

namespace ProjetVlc.Services;

// Walked by the scan to drive the progress bar: Done out of Total files.
public readonly record struct ScanProgress(int Done, int Total);

// Walks the folders picked by the user and returns the audio files they contain.
public static class MusicLibrary
{
    private static readonly HashSet<string> AudioExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp3", ".flac", ".ogg", ".oga", ".opus", ".wav", ".m4a", ".aac", ".wma", ".ape", ".aiff",
    };

    // Full scan, used when nothing is cached yet.
    public static IReadOnlyList<LibraryEntry> Scan(IEnumerable<string> folders, IProgress<ScanProgress>? progress = null) =>
        Refresh(folders, new Dictionary<string, LibraryEntry>(StringComparer.OrdinalIgnoreCase), progress);

    // Reuses the cached entry when the file is unchanged (same size and
    // modification time), so only new or edited files reach TagLib.
    public static IReadOnlyList<LibraryEntry> Refresh(
        IEnumerable<string> folders,
        IReadOnlyDictionary<string, LibraryEntry> cached,
        IProgress<ScanProgress>? progress = null)
    {
        var files = ListFiles(folders);
        var entries = new List<LibraryEntry>(files.Count);

        for (var index = 0; index < files.Count; index++)
        {
            var info = new FileInfo(files[index]);
            if (!cached.TryGetValue(info.FullName, out var entry) || !IsUnchanged(entry, info))
                entry = ReadEntry(info);

            entries.Add(entry);

            // Reporting every file would flood the UI thread on a large library.
            if (progress is not null && ((index + 1) % 25 == 0 || index + 1 == files.Count))
                progress.Report(new ScanProgress(index + 1, files.Count));
        }

        return entries;
    }

    private static bool IsUnchanged(LibraryEntry entry, FileInfo info) =>
        entry.SizeBytes == info.Length && entry.LastWriteUtcTicks == info.LastWriteTimeUtc.Ticks;

    // Subfolders are part of the chosen folder: a music collection is rarely flat.
    // The files are listed first, so the caller knows the total before the slow
    // part (reading tags) starts and can show a real percentage.
    private static List<string> ListFiles(IEnumerable<string> folders)
    {
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var files = new List<string>();

        foreach (var folder in folders)
        {
            if (!visited.Add(Path.GetFullPath(folder))) continue;
            foreach (var file in EnumerateFiles(folder))
            {
                if (!AudioExtensions.Contains(Path.GetExtension(file))) continue;
                files.Add(file);
            }
        }

        return files;
    }

    private static LibraryEntry ReadEntry(FileInfo info)
    {
        var file = info.FullName;
        var title = Path.GetFileNameWithoutExtension(file);
        var artist = string.Empty;
        int? year = null;
        TimeSpan? duration = null;
        var unreadable = false;

        try
        {
            using var tagged = TagLibFile.Create(file);

            if (!string.IsNullOrWhiteSpace(tagged.Tag.Title)) title = tagged.Tag.Title;
            artist = tagged.Tag.FirstPerformer ?? string.Empty;
            if (tagged.Tag.Year > 0) year = (int)tagged.Tag.Year;

            // A broken or unsupported file still belongs to the library, with no duration.
            if (tagged.Properties is { Duration.Ticks: > 0 } properties) duration = properties.Duration;
        }
        catch (Exception exception) when (exception is TagLib.CorruptFileException
                                              or TagLib.UnsupportedFormatException
                                              or IOException
                                              or UnauthorizedAccessException)
        {
            // The row stays in the list, but flagged: the user must see that the
            // file was not read, not a normal row with empty tags.
            unreadable = true;
        }

        return new LibraryEntry(
            file,
            title.Trim(),
            artist.Trim(),
            year,
            duration?.Ticks ?? 0,
            info.Length,
            info.LastWriteTimeUtc.Ticks,
            unreadable);
    }

    private static IEnumerable<string> EnumerateFiles(string root)
    {
        var pending = new Stack<string>();
        pending.Push(root);

        while (pending.Count > 0)
        {
            var current = pending.Pop();

            // A single unreadable folder must not abort the whole import.
            string[] files;
            try { files = Directory.GetFiles(current); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { continue; }

            foreach (var file in files) yield return file;

            string[] children;
            try { children = Directory.GetDirectories(current); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { continue; }

            foreach (var child in children) pending.Push(child);
        }
    }
}
