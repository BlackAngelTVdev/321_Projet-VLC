namespace ProjetVlc.Models;

// Immutable snapshot of an imported file: the library list is rebuilt on every
// import or search, so a record is enough and no change notification is needed.
public sealed record Track(
    string FilePath,
    string Title,
    string Artist,
    int? Year,
    TimeSpan? Duration,
    long SizeBytes)
{
    public string ArtistText => string.IsNullOrWhiteSpace(Artist) ? "—" : Artist;

    public string YearText => Year is > 0 ? Year.Value.ToString() : "—";

    public string DurationText => Duration switch
    {
        null or { Ticks: 0 } => "—",
        { TotalHours: >= 1 } value => value.ToString(@"h\:mm\:ss"),
        { } value => value.ToString(@"m\:ss"),
    };

    public string SizeText => SizeBytes switch
    {
        >= 1024 * 1024 => $"{SizeBytes / 1024.0 / 1024.0:0.#} Mo",
        _ => $"{Math.Max(1, SizeBytes / 1024)} Ko",
    };
}
