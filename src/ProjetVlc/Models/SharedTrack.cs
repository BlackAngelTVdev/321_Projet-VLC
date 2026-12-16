namespace ProjetVlc.Models;

// A local track offered to peers: the catalog metadata sent on the wire plus
// the local path kept private on this side. The path never leaves the process.
public sealed record SharedTrack(RemoteTrack Track, string FilePath);
