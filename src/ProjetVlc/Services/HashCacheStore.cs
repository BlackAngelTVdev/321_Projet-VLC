using System.Text.Json;

namespace ProjetVlc.Services;

public sealed record FileHashEntry(long Size, long ModifiedTicks, string Hash);

// Remembers BLAKE3 hashes between launches: hashing a whole music library takes
// minutes, so peers must never wait for it during a search request.
public static class HashCacheStore
{
    private static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "BitRuisseau",
        "hashes.json");

    public static Dictionary<string, FileHashEntry> Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return new(StringComparer.Ordinal);

            var stored = JsonSerializer.Deserialize<Dictionary<string, FileHashEntry>>(File.ReadAllText(FilePath));
            return stored is null
                ? new Dictionary<string, FileHashEntry>(StringComparer.Ordinal)
                : new Dictionary<string, FileHashEntry>(stored, StringComparer.Ordinal);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            // A damaged cache only costs a new background hash pass.
            return new Dictionary<string, FileHashEntry>(StringComparer.Ordinal);
        }
    }

    public static void Save(IReadOnlyDictionary<string, FileHashEntry> cache)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            var temp = FilePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(cache));
            File.Move(temp, FilePath, overwrite: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Losing the cache only means hashing again on the next launch.
        }
    }
}
