using Google.Protobuf;
using Nethermind.Libp2p.Core;
using Nethermind.Libp2p.Core.Dto;

namespace ProjetVlc.Services;

// Keeps the libp2p Ed25519 identity in the user profile so the PeerId stays
// the same on every launch. The file is private and never shared on the wire.
public static class PeerIdentityStore
{
    private static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "BitRuisseau",
        "peer-identity.bin");

    public static Identity? Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return null;

            var key = PrivateKey.Parser.ParseFrom(File.ReadAllBytes(FilePath));
            if (key.Type != KeyType.Ed25519 || key.Data.Length != 32) return null;
            return new Identity(key);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidProtocolBufferException or ArgumentException)
        {
            // A damaged identity file is replaced by a fresh key in Save.
            return null;
        }
    }

    public static void Save(Identity identity)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllBytes(FilePath, identity.PrivateKey.ToByteArray());
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The session keeps its in-memory identity even if the disk write fails.
        }
    }
}
