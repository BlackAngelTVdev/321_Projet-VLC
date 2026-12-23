using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using Google.Protobuf;
using Microsoft.Extensions.DependencyInjection;
using Multiformats.Address;
using Nethermind.Libp2p;
using Nethermind.Libp2p.Core;
using Nethermind.Libp2p.Core.Discovery;
using Nethermind.Libp2p.Protocols;
using ProjetVlc.Models;
using ProjetVlc.Protos;

namespace ProjetVlc.Services;

// P2P network based on libp2p as described by the Libp2p PDF:
// persistent Ed25519 identity, QUIC transport (/ip4/0.0.0.0/udp/0/quic-v1),
// mDNS discovery and the /bitruisseau/1.0.0 request-response protocol that
// carries the music.v1 protobuf messages (search and chunks).
public sealed class PeerNetworkService : IDisposable
{
    public const string ProtocolId = "/bitruisseau/1.0.0";
    public const int Port = 51821;
    public const int AnnounceIntervalMs = 2000;
    public const int OnlineTimeoutMs = 6000;
    public const int CatalogResponseTimeoutMs = 2000;
    public const int TransferChunkBytes = 64 * 1024;
    private const long MaxTransferBytes = 512L * 1024 * 1024;
    private const int MaxChunks = 16384;

    private sealed class PeerRecord
    {
        public required string Id { get; init; }
        public required string Name { get; set; }
        public string Address { get; set; } = string.Empty;
        public int PeerPort { get; set; }
        public int TrackCount { get; set; }
        public DateTime LastSeenUtc { get; set; }
        public Multiaddress? AddressMulti { get; set; }
        public List<Song> Songs { get; set; } = [];
    }

    private readonly string _name;
    private readonly object _lock = new();
    private readonly Dictionary<string, PeerRecord> _peers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, FileHashEntry> _hashCache = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ISession> _sessions = new(StringComparer.Ordinal);
    private List<SharedTrack> _catalog = [];
    private List<string> _sharedFolders = [];

    private ServiceProvider? _provider;
    private UdpClient? _beacon;
    private CancellationTokenSource? _hashCts;
    private ILocalPeer? _localPeer;
    private IPeerStore? _peerStore;
    private MDnsDiscoveryProtocol? _mdns;
    private CancellationTokenSource? _cts;
    private string _localPeerId = string.Empty;
    private volatile bool _sharing = true;

    public PeerNetworkService(string? name = null)
    {
        _name = string.IsNullOrWhiteSpace(name) ? Environment.MachineName : name.Trim();
        foreach (var pair in HashCacheStore.Load()) _hashCache[pair.Key] = pair.Value;
    }

    // Non-empty when the network could not be opened; the UI shows it instead
    // of crashing.
    public string Error { get; private set; } = string.Empty;

    public bool Start()
    {
        if (_localPeer is not null) return true;

        try
        {
            var provider = new ServiceCollection()
                .AddLibp2p(builder => builder.WithQuic()
                    .AddRequestResponseProtocol<Request, Response>(HandleRequestAsync, ProtocolId))
                .BuildServiceProvider();
            _provider = provider;

            var factory = provider.GetRequiredService<IPeerFactory>();
            _peerStore = provider.GetRequiredService<IPeerStore>();
            _mdns = provider.GetRequiredService<MDnsDiscoveryProtocol>();

            // The same key is reused on every launch, so the PeerId never changes.
            var identity = PeerIdentityStore.Load();
            var peer = identity is null ? factory.Create() : factory.Create(identity);
            if (identity is null) PeerIdentityStore.Save(peer.Identity);
            _localPeer = peer;
            _localPeerId = peer.Identity.PeerId.ToString();
            _cts = new CancellationTokenSource();
            var token = _cts.Token;

            _peerStore.OnNewPeer += OnNewPeer;
            peer.OnConnected += OnConnected;

            _ = Task.Run(() => RunAsync(peer, token));
            return true;
        }
        catch (Exception exception)
        {
            Error = $"Réseau indisponible : {exception.Message}";
            return false;
        }
    }

    public void Stop()
    {
        var peer = _localPeer;
        if (peer is null) return;
        _localPeer = null;

        if (_peerStore is not null) _peerStore.OnNewPeer -= OnNewPeer;
        try { _beacon?.Dispose(); } catch (Exception) { /* closing anyway */ }
        _beacon = null;
        try { _hashCts?.Cancel(); } catch (Exception) { /* closing anyway */ }
        _hashCts = null;
        try { _cts?.Cancel(); } catch (Exception) { /* closing anyway */ }
        lock (_sessions) _sessions.Clear();
        SaveHashCache();

        var provider = _provider;
        _provider = null;
        _peerStore = null;
        _mdns = null;
        var cts = _cts;
        _cts = null;

        _ = Task.Run(async () =>
        {
            try { await peer.DisposeAsync(); } catch (Exception) { /* best effort */ }
            try { if (provider is not null) await provider.DisposeAsync(); } catch (Exception) { /* best effort */ }
            cts?.Dispose();
        });
    }

    public void Dispose() => Stop();

    public void SetTrackCount(int count) => Volatile.Write(ref _trackCount, Math.Max(0, count));
    private int _trackCount;

    // Sharing is on by default; when off, this instance no longer answers
    // search or music requests.
    public bool SharingEnabled => _sharing;

    public void SetSharing(bool enabled) => _sharing = enabled;

    public void SetCatalog(IEnumerable<SharedTrack> tracks)
    {
        var snapshot = tracks.ToList();
        lock (_lock) _catalog = snapshot;
        StartHashing(snapshot);
    }

    // Hashes shared files in the background and in parallel: a search request
    // only returns files whose hash is already cached, so it answers at once.
    private void StartHashing(List<SharedTrack> catalog)
    {
        _hashCts?.Cancel();
        var cts = CancellationTokenSource.CreateLinkedTokenSource(_cts?.Token ?? CancellationToken.None);
        _hashCts = cts;
        var token = cts.Token;
        _ = Task.Run(async () =>
        {
            var completed = 0;
            try
            {
                await Parallel.ForEachAsync(
                    catalog,
                    new ParallelOptions
                    {
                        MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 1, 8),
                        CancellationToken = token,
                    },
                    (entry, ct) =>
                    {
                        ct.ThrowIfCancellationRequested();
                        if (!TryGetCachedHash(entry.FilePath, out _))
                        {
                            try
                            {
                                HashOfFile(entry.FilePath);
                                if (Interlocked.Increment(ref completed) % 20 == 0) SaveHashCache();
                            }
                            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                            {
                                // Unreadable file: skipped until it becomes readable.
                            }
                        }

                        return ValueTask.CompletedTask;
                    });
            }
            catch (OperationCanceledException)
            {
                // Catalog changed or service stopped.
            }
            finally
            {
                SaveHashCache();
            }
        });
    }

    // Folders that file requests are confined to (criterion F4).
    public void SetSharedFolders(IEnumerable<string> folders)
    {
        var snapshot = folders.Where(folder => !string.IsNullOrWhiteSpace(folder)).ToList();
        lock (_lock) _sharedFolders = snapshot;
    }

    public bool AddManualPeer(string input, out string error)
    {
        error = "Saisie manuelle non prise en charge — la découverte libp2p (mDNS) est automatique.";
        return false;
    }

    // Used by the "Actualiser" button: probe discovered peers right away.
    public void RefreshNow()
    {
        var token = _cts?.Token ?? CancellationToken.None;
        _ = Task.Run(() => ProbePeersAsync(token));
    }

    public IReadOnlyList<PeerInfo> GetPeers()
    {
        var now = DateTime.UtcNow;
        lock (_lock)
        {
            return _peers.Values
                .Select(peer =>
                {
                    var online = (now - peer.LastSeenUtc).TotalMilliseconds <= OnlineTimeoutMs;
                    return new PeerInfo(
                        peer.Id,
                        peer.Name,
                        peer.Address,
                        peer.PeerPort,
                        online ? peer.TrackCount : 0,
                        online);
                })
                .OrderByDescending(peer => peer.IsOnline)
                .ThenBy(peer => peer.Name, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(peer => peer.Address)
                .ToList();
        }
    }

    // Searches the whole catalog of the selected peer (empty query).
    public async Task<IReadOnlyList<RemoteTrack>> FetchCatalogAsync(PeerInfo peer, CancellationToken cancellationToken)
    {
        if (_localPeer is null) throw new PeerUnavailableException("Réseau indisponible.");
        var address = FindAddress(peer.Id);
        if (address is null || !peer.IsOnline)
            throw new PeerUnavailableException("Pair hors ligne — impossible de charger le catalogue.");

        Response response;
        try
        {
            response = await RequestAsync(address, new Request
            {
                SearchRequest = new SearchRequest { Query = string.Empty },
            }, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            throw new TimeoutException("Le pair n'a pas répondu.");
        }

        var songs = response.SearchResponse?.Songs?.ToList() ?? [];
        lock (_lock)
        {
            if (_peers.TryGetValue(peer.Id, out var record))
            {
                record.Songs = songs;
                record.TrackCount = songs.Count;
                record.LastSeenUtc = DateTime.UtcNow;
                var remoteName = response.SearchResponse?.Name?.Trim();
                if (!string.IsNullOrEmpty(remoteName)) record.Name = remoteName;
            }
        }

        var items = songs.Select(ToRemoteTrack).ToList();
        items.Sort((left, right) =>
            string.Compare(left.TitleText, right.TitleText, StringComparison.CurrentCultureIgnoreCase));
        return items;
    }

    // Downloads one song chunk by chunk (MusicRequest/MusicResponse) and checks
    // the BLAKE3 hash announced by the peer before moving the file in place.
    public async Task<string> DownloadFileAsync(
        PeerInfo peer,
        RemoteTrack track,
        string destinationPath,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        if (_localPeer is null) throw new PeerUnavailableException("Réseau indisponible.");
        if (string.IsNullOrWhiteSpace(track.Id)) throw new InvalidDataException("Morceau distant invalide.");
        if (string.IsNullOrWhiteSpace(destinationPath)) throw new IOException("Destination invalide.");

        var address = FindAddress(peer.Id);
        if (address is null || !peer.IsOnline)
            throw new PeerUnavailableException("Pair hors ligne — impossible de télécharger.");

        var song = await ResolveSongAsync(peer.Id, address, track.Id, cancellationToken);
        if (song is null) throw new InvalidDataException("Morceau introuvable chez le pair.");
        if (song.SizeBytes > MaxTransferBytes) throw new InvalidDataException("Fichier trop volumineux pour le transfert.");

        var fullDestination = Path.GetFullPath(destinationPath);
        var directory = Path.GetDirectoryName(fullDestination);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        var tempPath = fullDestination + ".part";

        try
        {
            long written = 0;
            var chunkIndex = 0u;
            await using (var file = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 8192, useAsync: true))
            {
                while (true)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (chunkIndex >= MaxChunks) throw new InvalidDataException("Fichier trop grand pour le transfert.");

                    Response response;
                    try
                    {
                        response = await RequestAsync(address, new Request
                        {
                            MusicRequest = new MusicRequest { Song = song.Clone(), ChunkIndex = chunkIndex },
                        }, cancellationToken);
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception)
                    {
                        throw new TimeoutException("Le pair ne répond plus — téléchargement interrompu.");
                    }

                    var music = response.MusicResponse;
                    if (music is null) throw new InvalidDataException("Réponse de fichier invalide.");

                    var data = music.Data.ToByteArray();
                    if (data.Length > 0)
                    {
                        await file.WriteAsync(data, cancellationToken);
                        written += data.Length;
                        if (song.SizeBytes > 0) progress?.Report(Math.Min(1.0, (double)written / song.SizeBytes));
                    }

                    if (music.IsLast) break;
                    if (data.Length == 0) throw new InvalidDataException("Bloc vide reçu.");
                    chunkIndex++;
                }

                await file.FlushAsync(cancellationToken);
            }

            var hash = Blake3.HashHex(await File.ReadAllBytesAsync(tempPath, cancellationToken));
            if (song.SizeBytes > 0 && new FileInfo(tempPath).Length != (long)song.SizeBytes)
                throw new InvalidDataException("Le fichier reçu est altéré (taille différente).");
            if (!string.IsNullOrWhiteSpace(song.Hash) && !string.Equals(hash, song.Hash, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Le fichier reçu est altéré (BLAKE3 différent).");

            File.Move(tempPath, fullDestination, overwrite: true);
            progress?.Report(1);
            return hash;
        }
        catch
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch (Exception) { /* best effort */ }
            throw;
        }
    }

    private async Task<Song?> ResolveSongAsync(string peerId, Multiaddress address, string hash, CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            if (_peers.TryGetValue(peerId, out var record))
            {
                var cached = record.Songs.FirstOrDefault(song => string.Equals(song.Hash, hash, StringComparison.OrdinalIgnoreCase));
                if (cached is not null) return cached;
            }
        }

        var response = await RequestAsync(address, new Request
        {
            SearchRequest = new SearchRequest { Query = string.Empty },
        }, cancellationToken);
        var songs = response.SearchResponse?.Songs?.ToList() ?? [];
        lock (_lock)
        {
            if (_peers.TryGetValue(peerId, out var record)) record.Songs = songs;
        }

        return songs.FirstOrDefault(song => string.Equals(song.Hash, hash, StringComparison.OrdinalIgnoreCase));
    }

    private async Task<Response> RequestAsync(Multiaddress address, Request request, CancellationToken token)
    {
        var peer = _localPeer ?? throw new PeerUnavailableException("Réseau indisponible.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(CatalogResponseTimeoutMs);
        var key = address.GetPeerId()?.ToString() ?? address.ToString();

        ISession? session;
        lock (_sessions) _sessions.TryGetValue(key, out session);
        if (session is null || session.Closed.IsCancellationRequested)
        {
            session = await peer.DialAsync(address, timeout.Token);
            lock (_sessions) _sessions[key] = session;
        }

        try
        {
            return await session.DialAsync<RequestResponseProtocol<Request, Response>, Request, Response>(request, timeout.Token);
        }
        catch
        {
            lock (_sessions)
            {
                if (_sessions.TryGetValue(key, out var current) && ReferenceEquals(current, session))
                    _sessions.Remove(key);
            }
            throw;
        }
    }

    private async Task RunAsync(ILocalPeer peer, CancellationToken token)
    {
        // Listen on every IPv4 interface: QUIC first (transport from the PDF),
        // then TCP as fallback when QUIC is unavailable (no libmsquic). QUIC
        // listen can report success without opening any address: skip it unless
        // an address was actually added.
        string[] transports = ["/ip4/0.0.0.0/udp/0/quic-v1", "/ip4/0.0.0.0/tcp/0"];
        foreach (var transport in transports)
        {
            var before = peer.ListenAddresses.Count;
            try
            {
                await peer.StartListenAsync([Multiaddress.Decode(transport)], token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception)
            {
                // Transport unavailable on this machine: try the next one.
            }

            if (peer.ListenAddresses.Count > before) break;
        }

        if (peer.ListenAddresses.Count == 0)
        {
            Error = "Réseau indisponible : aucun transport libp2p n'a pu écouter.";
            return;
        }

        // mDNS ignores 0.0.0.0 listen addresses ("no routable address"): give it
        // the concrete per-interface addresses plus /p2p/<peer id>.
        var advertised = GetAdvertisedAddresses(peer);
        if (_mdns is not null && advertised.Count > 0)
        {
            try
            {
                _ = _mdns.StartDiscoveryAsync(advertised, token);
            }
            catch (Exception exception)
            {
                Error = $"Découverte mDNS indisponible : {exception.Message}";
            }
        }

        // Broadcast beacon on every IPv4 interface: mDNS alone can be blocked
        // or miss two instances on the same PC, this works on all networks.
        try
        {
            var beacon = new UdpClient();
            beacon.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            beacon.EnableBroadcast = true;
            beacon.Client.Bind(new IPEndPoint(IPAddress.Any, Port));
            _beacon = beacon;
            _ = Task.Run(() => ListenBeaconAsync(beacon, token));
        }
        catch (Exception exception) when (exception is SocketException or UnauthorizedAccessException)
        {
            _beacon = null;
        }

        while (!token.IsCancellationRequested)
        {
            SendBeacon(peer);
            await ProbePeersAsync(token);
            try
            {
                await Task.Delay(AnnounceIntervalMs, token);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private async Task ListenBeaconAsync(UdpClient beacon, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                var result = await beacon.ReceiveAsync(token);
                if (result.Buffer.Length is 0 or > 4000) continue;
                var text = Encoding.UTF8.GetString(result.Buffer);
                var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
                if (lines.Length < 2 || lines[0] != "bitruisseau-libp2p/1") continue;
                foreach (var line in lines.Skip(1))
                {
                    try
                    {
                        RegisterAddress(Multiaddress.Decode(line.Trim()));
                    }
                    catch (Exception)
                    {
                        // Malformed address in a beacon: ignore it.
                    }
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (SocketException)
            {
                if (token.IsCancellationRequested) break;
            }
        }
    }

    private void SendBeacon(ILocalPeer peer)
    {
        var beacon = _beacon;
        if (beacon is null) return;

        var addresses = GetAdvertisedAddresses(peer);
        if (addresses.Count == 0) return;

        var payload = Encoding.UTF8.GetBytes("bitruisseau-libp2p/1\n" + string.Join('\n', addresses));
        foreach (var target in GetBroadcastTargets())
        {
            try
            {
                beacon.Send(payload, payload.Length, new IPEndPoint(target, Port));
            }
            catch (Exception exception) when (exception is SocketException or ObjectDisposedException)
            {
                // One unreachable interface must not stop the others.
            }
        }
    }

    // The listener binds to 0.0.0.0, which is not dialable: advertise every
    // active IPv4 address plus loopback for two instances on the same PC.
    private static List<Multiaddress> GetAdvertisedAddresses(ILocalPeer peer)
    {
        var ips = new List<string> { "127.0.0.1" };
        try
        {
            foreach (var network in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (network.OperationalStatus != OperationalStatus.Up) continue;
                foreach (var unicast in network.GetIPProperties().UnicastAddresses)
                {
                    if (unicast.Address.AddressFamily == AddressFamily.InterNetwork)
                        ips.Add(unicast.Address.ToString());
                }
            }
        }
        catch (NetworkInformationException)
        {
            // Loopback remains available.
        }

        var result = new List<Multiaddress>();
        foreach (var listen in peer.ListenAddresses)
        {
            var text = listen.ToString();
            if (!text.Contains("/ip4/0.0.0.0/", StringComparison.Ordinal)) continue;
            foreach (var ip in ips.Distinct())
                result.Add(Multiaddress.Decode(text.Replace("/ip4/0.0.0.0/", $"/ip4/{ip}/")));
        }

        return result;
    }

    // Same targets as the former UDP discovery: LAN broadcast, per-interface
    // directed broadcast, plus loopback broadcast for the same PC.
    private static IReadOnlyList<IPAddress> GetBroadcastTargets()
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var targets = new List<IPAddress>();

        void Add(IPAddress address)
        {
            if (seen.Add(address.ToString())) targets.Add(address);
        }

        Add(IPAddress.Broadcast);
        Add(IPAddress.Parse("127.255.255.255"));

        try
        {
            foreach (var network in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (network.OperationalStatus != OperationalStatus.Up) continue;
                if (network.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;

                foreach (var unicast in network.GetIPProperties().UnicastAddresses)
                {
                    if (unicast.Address.AddressFamily != AddressFamily.InterNetwork) continue;

                    var maskBytes = unicast.IPv4Mask?.GetAddressBytes() ?? [255, 255, 255, 0];
                    var ip = unicast.Address.GetAddressBytes();
                    var broadcast = new byte[4];
                    for (var index = 0; index < 4; index++)
                        broadcast[index] = (byte)(ip[index] | ~maskBytes[index]);
                    Add(new IPAddress(broadcast));
                }
            }
        }
        catch (NetworkInformationException)
        {
            // Limited and loopback broadcasts remain.
        }

        return targets;
    }

    // Lightweight heartbeat: a search with an empty query refreshes the peer
    // status and its song count over an existing or new libp2p session.
    private async Task ProbePeersAsync(CancellationToken token)
    {
        List<(string Id, Multiaddress Address)> targets;
        lock (_lock)
        {
            targets = _peers.Values
                .Where(peer => peer.AddressMulti is not null)
                .Select(peer => (peer.Id, peer.AddressMulti!))
                .ToList();
        }

        foreach (var (id, address) in targets)
        {
            if (token.IsCancellationRequested) break;
            try
            {
                var response = await RequestAsync(address, new Request
                {
                    SearchRequest = new SearchRequest { Query = string.Empty },
                }, token);
                var songs = response.SearchResponse?.Songs?.ToList() ?? [];
                lock (_lock)
                {
                    if (_peers.TryGetValue(id, out var record))
                    {
                        record.Songs = songs;
                        record.TrackCount = songs.Count;
                        record.LastSeenUtc = DateTime.UtcNow;
                        var remoteName = response.SearchResponse?.Name?.Trim();
                        if (!string.IsNullOrEmpty(remoteName)) record.Name = remoteName;
                    }
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                break;
            }
            catch (Exception)
            {
                // Unreachable peer: LastSeenUtc stops moving and the peer flips
                // offline after OnlineTimeoutMs.
            }
        }
    }

    private void OnNewPeer(Multiaddress[] addresses)
    {
        foreach (var address in addresses) RegisterAddress(address);
    }

    private void RegisterAddress(Multiaddress address)
    {
        var peerId = address.GetPeerId();
        if (peerId is null) return;
        var id = peerId.ToString();
        if (id == _localPeerId) return;

        var (ip, port) = ParseEndPoint(address);
        if (ip.Length == 0 || port <= 0) return;
        lock (_lock)
        {
            if (_peers.TryGetValue(id, out var existing))
            {
                existing.Address = ip;
                existing.PeerPort = port;
                existing.AddressMulti = address;
                existing.LastSeenUtc = DateTime.UtcNow;
            }
            else
            {
                _peers[id] = new PeerRecord
                {
                    Id = id,
                    Name = id.Length > 8 ? id[..8] : id,
                    Address = ip,
                    PeerPort = port,
                    LastSeenUtc = DateTime.UtcNow,
                    AddressMulti = address,
                };
            }
        }
    }

    private void OnConnected(ISession session)
    {
        var id = session.RemotePeerId.ToString();
        if (id == _localPeerId) return;

        // Never copy the remote endpoint here: on an inbound connection it is
        // an ephemeral source port, not the peer's listening port. The dialable
        // address only comes from mDNS or from the discovery beacon.
        lock (_lock)
        {
            if (_peers.TryGetValue(id, out var existing))
            {
                existing.LastSeenUtc = DateTime.UtcNow;
            }
            else
            {
                _peers[id] = new PeerRecord
                {
                    Id = id,
                    Name = id.Length > 8 ? id[..8] : id,
                    LastSeenUtc = DateTime.UtcNow,
                };
            }
        }
    }

    // ————————————————————————— Request-response handler (server side)

    private async Task<Response> HandleRequestAsync(Request request, ISessionContext context, CancellationToken cancellationToken)
    {
        if (!_sharing) return new Response();

        switch (request.BodyCase)
        {
            case Request.BodyOneofCase.SearchRequest:
                return HandleSearch(request.SearchRequest);
            case Request.BodyOneofCase.MusicRequest:
                return await HandleMusicAsync(request.MusicRequest, cancellationToken);
            default:
                return new Response();
        }
    }

    private Response HandleSearch(SearchRequest request)
    {
        var query = (request.Query ?? string.Empty).Trim();
        List<SharedTrack> catalog;
        lock (_lock) catalog = _catalog;

        var response = new SearchResponse { Name = _name };
        foreach (var entry in catalog)
        {
            var title = entry.Track.TitleText;
            var artist = entry.Track.ArtistText;
            if (query.Length > 0
                && !title.Contains(query, StringComparison.OrdinalIgnoreCase)
                && !artist.Contains(query, StringComparison.OrdinalIgnoreCase)
                && !entry.Track.FormatText.Contains(query, StringComparison.OrdinalIgnoreCase))
                continue;

            // Only files whose hash is already cached: hashing on the request
            // thread would block the response for minutes on a big library.
            if (!TryGetCachedHash(entry.FilePath, out var hash)) continue;

            try
            {
                var file = new FileInfo(entry.FilePath);
                response.Songs.Add(new Song
                {
                    Hash = hash,
                    Title = title,
                    Artist = artist,
                    Album = string.Empty,
                    LengthSecs = 0,
                    FileName = file.Name,
                    SizeBytes = (ulong)Math.Max(0, file.Length),
                });
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // Unreadable file: skip it rather than failing the whole search.
            }
        }

        return new Response { SearchResponse = response };
    }

    private async Task<Response> HandleMusicAsync(MusicRequest request, CancellationToken cancellationToken)
    {
        var song = request.Song;
        if (song is null || string.IsNullOrWhiteSpace(song.Hash)) return new Response();

        if (!TryResolveSharedFile(song.Hash, out var path))
            return new Response();

        try
        {
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 8192, useAsync: true);
            var offset = (long)request.ChunkIndex * TransferChunkBytes;
            if (offset > stream.Length) return new Response();

            var length = (int)Math.Min(TransferChunkBytes, stream.Length - offset);
            var buffer = new byte[length];
            stream.Seek(offset, SeekOrigin.Begin);
            var read = 0;
            while (read < length)
            {
                var count = await stream.ReadAsync(buffer.AsMemory(read, length - read), cancellationToken);
                if (count == 0) break;
                read += count;
            }

            return new Response
            {
                MusicResponse = new MusicResponse
                {
                    FileName = Path.GetFileName(path),
                    Data = ByteString.CopyFrom(buffer, 0, read),
                    IsLast = offset + read >= stream.Length,
                },
            };
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return new Response();
        }
    }

    // The peer only sends a BLAKE3 hash: the path is looked up locally and must
    // stay under a shared folder with no symbolic link (criterion F4).
    private bool TryResolveSharedFile(string hash, out string path)
    {
        path = string.Empty;
        List<SharedTrack> catalog;
        List<string> roots;
        lock (_lock)
        {
            catalog = _catalog;
            roots = _sharedFolders;
        }

        foreach (var entry in catalog)
        {
            if (!TryGetCachedHash(entry.FilePath, out var entryHash)) continue;
            if (!string.Equals(entryHash, hash, StringComparison.OrdinalIgnoreCase)) continue;
            return SharedFilePolicy.IsAllowed(roots, entry.FilePath, out path);
        }

        return false;
    }

    private bool TryGetCachedHash(string path, out string hash)
    {
        hash = string.Empty;
        try
        {
            var info = new FileInfo(path);
            var size = info.Length;
            var modifiedTicks = info.LastWriteTimeUtc.Ticks;
            lock (_hashCache)
            {
                if (_hashCache.TryGetValue(path, out var cached)
                    && cached.Size == size
                    && cached.ModifiedTicks == modifiedTicks)
                {
                    hash = cached.Hash;
                    return true;
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Missing or unreadable file: no cached hash.
        }

        return false;
    }

    private string HashOfFile(string path)
    {
        var info = new FileInfo(path);
        var size = info.Length;
        var modifiedTicks = info.LastWriteTimeUtc.Ticks;
        lock (_hashCache)
        {
            if (_hashCache.TryGetValue(path, out var cached) && cached.Size == size && cached.ModifiedTicks == modifiedTicks)
                return cached.Hash;
        }

        var hash = Blake3.HashHex(File.ReadAllBytes(path));
        lock (_hashCache) _hashCache[path] = new FileHashEntry(size, modifiedTicks, hash);
        return hash;
    }

    private void SaveHashCache()
    {
        Dictionary<string, FileHashEntry> snapshot;
        lock (_hashCache) snapshot = new Dictionary<string, FileHashEntry>(_hashCache, StringComparer.Ordinal);
        HashCacheStore.Save(snapshot);
    }

    private static RemoteTrack ToRemoteTrack(Song song) =>
        new(
            song.Hash ?? string.Empty,
            song.Title ?? string.Empty,
            song.Artist ?? string.Empty,
            FormatFromFileName(song.FileName),
            (long)Math.Max(0, song.SizeBytes));

    private static string FormatFromFileName(string? fileName)
    {
        var extension = Path.GetExtension(fileName ?? string.Empty).TrimStart('.');
        return extension.Length > 8 ? extension[..8].ToUpperInvariant() : extension.ToUpperInvariant();
    }

    private Multiaddress? FindAddress(string peerId)
    {
        lock (_lock)
        {
            return _peers.TryGetValue(peerId, out var record) ? record.AddressMulti : null;
        }
    }

    private static (string Address, int Port) ParseEndPoint(Multiaddress address)
    {
        var parts = address.ToString().Split('/', StringSplitOptions.RemoveEmptyEntries);
        var ip = string.Empty;
        var port = 0;
        for (var index = 0; index < parts.Length - 1; index++)
        {
            if (parts[index] is "ip4" or "ip6") ip = parts[index + 1];
            else if (parts[index] is "udp" or "tcp" && int.TryParse(parts[index + 1], out var parsed)) port = parsed;
        }

        return (ip, port);
    }
}

// Raised when the selected peer cannot answer a catalog request because it is
// offline or its address is not usable.
public sealed class PeerUnavailableException : Exception
{
    public PeerUnavailableException(string message) : base(message)
    {
    }
}
