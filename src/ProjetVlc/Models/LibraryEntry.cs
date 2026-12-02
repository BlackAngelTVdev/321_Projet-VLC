namespace ProjetVlc.Models;

// What the library cache keeps per file: the track itself plus the two values
// used to detect a file changed since the last run, without opening it.
public sealed record LibraryEntry(
    string FilePath,
    string Title,
    string Artist,
    int? Year,
    long DurationTicks,
    long SizeBytes,
    long LastWriteUtcTicks,
    bool Unreadable = false)
{
    public Track ToTrack() => new(
        FilePath,
        Title,
        Artist,
        Year,
        DurationTicks > 0 ? TimeSpan.FromTicks(DurationTicks) : null,
        SizeBytes,
        Unreadable);
}
