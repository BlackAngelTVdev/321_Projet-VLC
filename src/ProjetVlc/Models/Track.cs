namespace ProjetVlc.Models;

// Immutable snapshot of an imported file: the library list is rebuilt on every
// import or search, so a record is enough and no change notification is needed.
public sealed record Track(
    string FilePath,
    string Title,
    string Artist,
    int? Year,
    TimeSpan? Duration,
    long SizeBytes,
    bool Unreadable = false)
{
    // No column may stay empty: an unreadable file is flagged in its row, a
    // missing tag gets the wording the acceptance criteria ask for.
    public string ArtistText => Unreadable
        ? "Illisible"
        : string.IsNullOrWhiteSpace(Artist) ? "Artiste inconnu" : Artist;

    public string YearText => Year is > 0 ? Year.Value.ToString() : "—";

    // mm:ss as requested; above an hour the hour cannot be dropped, so h:mm:ss.
    public string DurationText => Duration is { Ticks: > 0 } duration
        ? Format(TimeSpan.FromSeconds(Math.Round(duration.TotalSeconds)))
        : "—";

    private static string Format(TimeSpan value) => value.TotalHours >= 1
        ? value.ToString(@"h\:mm\:ss")
        : value.ToString(@"mm\:ss");

    // Whole megabytes keep the column readable; kilobytes below one megabyte.
    public string SizeText => SizeBytes switch
    {
        >= 1024 * 1024 => $"{Math.Round(SizeBytes / 1024.0 / 1024.0):0} Mo",
        _ => $"{Math.Max(1, SizeBytes / 1024)} Ko",
    };
}
