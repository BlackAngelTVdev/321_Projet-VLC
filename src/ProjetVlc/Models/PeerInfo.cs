namespace ProjetVlc.Models;

// Snapshot of one BitRuisseau instance seen on the network. The service builds
// a fresh list on every read, so the UI can rebuild it without tracking change
// notifications on each peer.
public sealed record PeerInfo(
    string Id,
    string Name,
    string Address,
    int Port,
    int TrackCount,
    bool IsOnline)
{
    // Mockup wording: singular for 0 and 1, plural above.
    public string TrackCountText => TrackCount > 1 ? $"{TrackCount} morceaux" : $"{TrackCount} morceau";

    public string StatusText => IsOnline ? "en ligne" : "hors ligne";

    // Online rows show the count on top and the state below; offline rows show
    // the state first, as on the mockup.
    public string PrimaryRightText => IsOnline ? TrackCountText : StatusText;

    public string SecondaryRightText => IsOnline ? StatusText : TrackCountText;
}
