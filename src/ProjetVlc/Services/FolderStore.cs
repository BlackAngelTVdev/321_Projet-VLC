using System.Text.Json;

namespace ProjetVlc.Services;

// Only the folder paths are stored: the tracks are re-read at every start, so a
// tag edited outside the application is never shown from a stale cache.
public static class FolderStore
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    private static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "BitRuisseau",
        "folders.json");

    public static IReadOnlyList<string> Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return [];

            var stored = JsonSerializer.Deserialize<List<string>>(File.ReadAllText(FilePath), Options);
            return stored?.Where(path => !string.IsNullOrWhiteSpace(path)).ToList() ?? [];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            // A damaged settings file must not stop the application from starting.
            return [];
        }
    }

    public static void Save(IEnumerable<string> folders)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(folders.ToList(), Options));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Losing a preference is annoying, not fatal: the running session keeps working.
        }
    }
}
