namespace ProjetVlc.Models;

// One entry of a remote peer catalog: the four columns asked by US5, plus the
// stable id that a later import (#15) will use to request the file.
public sealed record RemoteTrack(
    string Id,
    string Title,
    string Artist,
    string Format,
    long SizeBytes)
{
    public string TitleText => string.IsNullOrWhiteSpace(Title) ? "Sans titre" : Title;

    public string ArtistText => string.IsNullOrWhiteSpace(Artist) ? "Artiste inconnu" : Artist;

    public string FormatText => string.IsNullOrWhiteSpace(Format) ? "—" : Format.ToUpperInvariant();

    // Same readable units as the local library (Track.SizeText).
    public string SizeText => SizeBytes switch
    {
        >= 1024 * 1024 => $"{Math.Round(SizeBytes / 1024.0 / 1024.0):0} Mo",
        _ => $"{Math.Max(1, SizeBytes / 1024)} Ko",
    };
}
