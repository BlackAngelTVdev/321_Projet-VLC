using System.Text.Json;
using ProjetVlc.Models;

namespace ProjetVlc.Services;

// Library cache: tags are read once and kept in the user profile, so a normal
// launch shows the library without opening a single audio file.
public static class LibraryStore
{
    private static readonly JsonSerializerOptions Options = new();

    private static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "BitRuisseau",
        "library.json");

    public static IReadOnlyList<LibraryEntry> Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return [];

            return JsonSerializer.Deserialize<List<LibraryEntry>>(File.ReadAllText(FilePath), Options) ?? [];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            // A damaged cache only costs one full scan.
            return [];
        }
    }

    public static void Save(IEnumerable<LibraryEntry> entries)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(entries.ToList(), Options));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The cache is an optimisation: losing it means reading the tags again next time.
        }
    }
}
