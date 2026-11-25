using ProjetVlc.Models;
using TagLibFile = TagLib.File;

namespace ProjetVlc.Services;

// Walks the folders picked by the user and returns the audio files they contain.
public static class MusicLibrary
{
    private static readonly HashSet<string> AudioExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp3", ".flac", ".ogg", ".oga", ".opus", ".wav", ".m4a", ".aac", ".wma", ".ape", ".aiff",
    };

    // Subfolders are part of the chosen folder: a music collection is rarely flat.
    public static IEnumerable<Track> Scan(IEnumerable<string> folders)
    {
        var visited = new HashSet<string>(StringComparer.Ordinal);

        foreach (var folder in folders)
        {
            if (!visited.Add(Path.GetFullPath(folder))) continue;
            foreach (var file in EnumerateFiles(folder))
            {
                if (!AudioExtensions.Contains(Path.GetExtension(file))) continue;
                yield return ReadTrack(file);
            }
        }
    }

    private static Track ReadTrack(string file)
    {
        var info = new FileInfo(file);
        var title = Path.GetFileNameWithoutExtension(file);
        var artist = string.Empty;
        int? year = null;
        TimeSpan? duration = null;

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
        }

        return new Track(info.FullName, title.Trim(), artist.Trim(), year, duration, info.Length);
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
