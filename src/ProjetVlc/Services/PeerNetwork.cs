using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Google.Protobuf;
using Microsoft.Extensions.DependencyInjection;
using Multiformats.Address;
using Nethermind.Libp2p;
using Nethermind.Libp2p.Core;
using Nethermind.Libp2p.Core.Discovery;
using ProjetVlc.Models;
using ProjetVlc.Protos;

namespace ProjetVlc.Services;

// P2P network based on libp2p as described by the Libp2p PDF and the class
// protocol: persistent Ed25519 identity, QUIC transport
// (/ip4/0.0.0.0/udp/51821/quic-v1), mDNS discovery and the
// /bitruisseau/1.0.0 request-response protocol carrying the music.v1
// protobuf messages (search and chunks).
public sealed class PeerNetworkService : IDisposable
{
    public const string ProtocolId = "/bitruisseau/1.0.0";
    // Fixed port: a firewall rule can be opened once on the other machine
    // instead of whitelisting a new random QUIC port on every launch.
    public const int QuicPort = 51821;
    public const string DefaultName = "BlackAngelTV";
    public const int AnnounceIntervalMs = 2000;
    public const int OnlineTimeoutMs = 6000;
    public const int CatalogResponseTimeoutMs = 2000;
    public const int TransferChunkBytes = 256 * 1024;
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
        public List<Multiaddress> Addresses { get; } = [];
        public List<Song> Songs { get; set; } = [];
    }

    private readonly string _name;
    private readonly object _lock = new();
    private readonly Dictionary<string, PeerRecord> _peers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, FileHashEntry> _hashCache = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _peerNames = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ISession> _sessions = new(StringComparer.Ordinal);
    private List<SharedTrack> _catalog = [];
    private List<string> _sharedFolders = [];

    private readonly MusicProtocol _protocol;

    private ServiceProvider? _provider;
    private CancellationTokenSource? _hashCts;
    private ILocalPeer? _localPeer;
    private IPeerStore? _peerStore;
    private LanDiscovery? _discovery;
    private CancellationTokenSource? _cts;
    private string _localPeerId = string.Empty;
    private volatile bool _sharing = true;

    public PeerNetworkService(string? name = null)
    {
        _name = string.IsNullOrWhiteSpace(name) ? DefaultName : name.Trim();
        _protocol = new MusicProtocol(ProtocolId, HandleRequestAsync);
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
                    .AddProtocol(_protocol, isExposed: true))
                .BuildServiceProvider();
            _provider = provider;

            var factory = provider.GetRequiredService<IPeerFactory>();
            _peerStore = provider.GetRequiredService<IPeerStore>();
            _discovery = new LanDiscovery(_peerStore, _name);
            _discovery.PeerNameDiscovered += OnPeerNameDiscovered;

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
        if (_discovery is not null) _discovery.PeerNameDiscovered -= OnPeerNameDiscovered;
        try { _discovery?.Dispose(); } catch (Exception) { /* closing anyway */ }
        _discovery = null;
        try { _hashCts?.Cancel(); } catch (Exception) { /* closing anyway */ }
        _hashCts = null;
        try { _cts?.Cancel(); } catch (Exception) { /* closing anyway */ }
        lock (_sessions) _sessions.Clear();
        SaveHashCache();

        var provider = _provider;
        _provider = null;
        _peerStore = null;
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
        if (!peer.IsOnline || GetCandidateAddresses(peer.Id).Count == 0)
            throw new PeerUnavailableException("Pair hors ligne — impossible de charger le catalogue.");

        Response response;
        try
        {
            response = await RequestAsync(peer.Id, new Request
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

        if (!peer.IsOnline || GetCandidateAddresses(peer.Id).Count == 0)
            throw new PeerUnavailableException("Pair hors ligne — impossible de télécharger.");

        var song = await ResolveSongAsync(peer.Id, track.Id, cancellationToken);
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
                        response = await RequestAsync(peer.Id, new Request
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

    private async Task<Song?> ResolveSongAsync(string peerId, string hash, CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            if (_peers.TryGetValue(peerId, out var record))
            {
                var cached = record.Songs.FirstOrDefault(song => string.Equals(song.Hash, hash, StringComparison.OrdinalIgnoreCase));
                if (cached is not null) return cached;
            }
        }

        var response = await RequestAsync(peerId, new Request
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

    // A peer advertises one address per interface (LAN, loopback, virtual
    // bridges). The dialable one depends on the caller's network, so try the
    // candidates in order: same-subnet LAN first, then the others, loopback
    // last.
    private async Task<Response> RequestAsync(string peerId, Request request, CancellationToken token)
    {
        var peer = _localPeer ?? throw new PeerUnavailableException("Réseau indisponible.");
        var addresses = GetCandidateAddresses(peerId);
        if (addresses.Count == 0) throw new PeerUnavailableException("Pair hors ligne.");

        // The session lives as long as the service: dialing it with a short
        // request timeout would leave a cached session dead after 2 seconds.
        var sessionToken = _cts?.Token ?? CancellationToken.None;
        Exception? lastError = null;
        foreach (Multiaddress address in addresses)
        {
            token.ThrowIfCancellationRequested();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(CatalogResponseTimeoutMs);
            var key = address.GetPeerId()?.ToString() ?? address.ToString();

            var watch = System.Diagnostics.Stopwatch.StartNew();
            Console.Error.WriteLine($"DEBUG req {DateTime.Now:HH:mm:ss.fff} {request.BodyCase} {address}");
            try
            {
                ISession session = await peer.DialAsync(address, sessionToken).WaitAsync(timeout.Token);
                Console.Error.WriteLine($"DEBUG dialed {watch.ElapsedMilliseconds}ms");
                var response = await session.DialAsync(_protocol, request, timeout.Token);
                Console.Error.WriteLine($"DEBUG ok {watch.ElapsedMilliseconds}ms");
                return response;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                Console.Error.WriteLine($"DEBUG fail {watch.ElapsedMilliseconds}ms {exception.GetType().Name}: {exception.Message}");
                lastError = exception;
            }
        }

        throw lastError ?? new TimeoutException("Le pair n'a pas répondu.");
    }

    private async Task RunAsync(ILocalPeer peer, CancellationToken token)
    {
        try
        {
            await peer.StartListenAsync([Multiaddress.Decode($"/ip4/0.0.0.0/udp/{QuicPort}/quic-v1")], token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception exception)
        {
            Error = $"Réseau indisponible : écoute QUIC impossible ({exception.Message}).";
            return;
        }

        if (peer.ListenAddresses.Count == 0)
        {
            Error = "Réseau indisponible : l'écoute QUIC n'a ouvert aucune adresse.";
            return;
        }

        // The listener binds to 0.0.0.0, which is not dialable: give mDNS the
        // concrete per-interface addresses plus loopback and /p2p/<peer id>.
        var advertised = GetAdvertisedAddresses(peer);
        if (_discovery is not null && advertised.Count > 0)
        {
            try
            {
                _discovery.Start(advertised, token);
            }
            catch (Exception exception)
            {
                Error = $"Découverte mDNS indisponible : {exception.Message}";
            }
        }

        while (!token.IsCancellationRequested)
        {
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

    // Lightweight heartbeat: a search with an empty query refreshes the peer
    // status and its song count over an existing or new libp2p session.
    private async Task ProbePeersAsync(CancellationToken token)
    {
        List<string> targets;
        lock (_lock)
        {
            targets = _peers.Values
                .Where(peer => peer.Addresses.Count > 0)
                .Select(peer => peer.Id)
                .ToList();
        }

        foreach (var id in targets)
        {
            if (token.IsCancellationRequested) break;
            try
            {
                var response = await RequestAsync(id, new Request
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

    private void OnPeerNameDiscovered(string peerId, string name)
    {
        if (peerId == _localPeerId) return;
        lock (_lock)
        {
            _peerNames[peerId] = name;
            if (_peers.TryGetValue(peerId, out var record)) record.Name = name;
        }
    }

    // Used until the peer's SearchResponse carries its name over QUIC.
    private string PeerNameFor(string id) =>
        _peerNames.TryGetValue(id, out var name) && !string.IsNullOrWhiteSpace(name)
            ? name
            : id.Length > 8 ? id[..8] : id;

    private void RegisterAddress(Multiaddress address)
    {
        var peerId = address.GetPeerId();
        if (peerId is null) return;
        var id = peerId.ToString();
        if (id == _localPeerId) return;
        // QUIC only: ignore non-QUIC variants the peer store may synthesize.
        if (!address.ToString().Contains("/quic-v1", StringComparison.Ordinal)) return;

        var (ip, port) = ParseEndPoint(address);
        if (ip.Length == 0 || port <= 0) return;
        lock (_lock)
        {
            if (!_peers.TryGetValue(id, out var existing))
            {
                existing = new PeerRecord
                {
                    Id = id,
                    Name = PeerNameFor(id),
                    Address = ip,
                    PeerPort = port,
                };
                _peers[id] = existing;
            }

            var text = address.ToString();
            if (!existing.Addresses.Any(candidate => candidate.ToString() == text))
                existing.Addresses.Add(address);
            existing.LastSeenUtc = DateTime.UtcNow;

            var preferred = OrderByReachability(existing.Addresses)[0];
            var (bestIp, bestPort) = ParseEndPoint(preferred);
            existing.Address = bestIp;
            existing.PeerPort = bestPort;
        }
    }

    private void OnConnected(ISession session)
    {
        var id = session.RemotePeerId.ToString();
        if (id == _localPeerId) return;

        // Never copy the remote endpoint here: on an inbound connection it is
        // an ephemeral source port, not the peer's listening port. The dialable
        // address only comes from mDNS.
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
                    Name = PeerNameFor(id),
                    LastSeenUtc = DateTime.UtcNow,
                };
            }
        }
    }

    // ————————————————————————— Request-response handler (server side)

    private async Task<Response> HandleRequestAsync(Request request, CancellationToken cancellationToken)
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

        var debugWatch = System.Diagnostics.Stopwatch.StartNew();
        if (!TryResolveSharedFile(song.Hash, out var path))
            return new Response();
        Console.Error.WriteLine($"DEBUG music resolve {debugWatch.ElapsedMilliseconds}ms {path}");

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

            Console.Error.WriteLine($"DEBUG music read {debugWatch.ElapsedMilliseconds}ms read={read}");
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

    private List<Multiaddress> GetCandidateAddresses(string peerId)
    {
        lock (_lock)
        {
            return _peers.TryGetValue(peerId, out var record)
                ? OrderByReachability(record.Addresses)
                : [];
        }
    }

    // Same-subnet IPv4 addresses are the only ones another machine on the LAN
    // can reach; loopback is useful only to two instances on the same PC.
    private static List<Multiaddress> OrderByReachability(IEnumerable<Multiaddress> addresses)
    {
        List<(IPAddress Network, IPAddress Mask)> localSubnets = GetLocalSubnets();
        return addresses
            .Select(address => (Address: address, Score: ReachabilityScore(address, localSubnets)))
            .OrderByDescending(item => item.Score)
            .Select(item => item.Address)
            .ToList();
    }

    private static int ReachabilityScore(Multiaddress address, List<(IPAddress Network, IPAddress Mask)> localSubnets)
    {
        if (!TryGetIP(address, out IPAddress? ip) || ip is null) return 0;
        if (IPAddress.IsLoopback(ip)) return 0;
        if (ip.AddressFamily != AddressFamily.InterNetwork) return 1;

        foreach (var (network, mask) in localSubnets)
        {
            if (IsSameSubnet(ip, network, mask)) return 2;
        }

        return 1;
    }

    private static bool IsSameSubnet(IPAddress address, IPAddress network, IPAddress mask)
    {
        byte[] a = address.GetAddressBytes();
        byte[] n = network.GetAddressBytes();
        byte[] m = mask.GetAddressBytes();
        if (a.Length != n.Length || a.Length != m.Length) return false;
        for (int index = 0; index < a.Length; index++)
        {
            if ((a[index] & m[index]) != (n[index] & m[index])) return false;
        }

        return true;
    }

    private static List<(IPAddress Network, IPAddress Mask)> GetLocalSubnets()
    {
        var result = new List<(IPAddress, IPAddress)>();
        try
        {
            foreach (var network in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (network.OperationalStatus != OperationalStatus.Up) continue;
                if (network.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                foreach (var unicast in network.GetIPProperties().UnicastAddresses)
                {
                    if (unicast.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    if (unicast.IPv4Mask is null) continue;
                    result.Add((unicast.Address, unicast.IPv4Mask));
                }
            }
        }
        catch (NetworkInformationException)
        {
            // No local subnet hint: non-loopback addresses keep the fallback order.
        }

        return result;
    }

    private static bool TryGetIP(Multiaddress address, out IPAddress? ip)
    {
        ip = null;
        string[] parts = address.ToString().Split('/', StringSplitOptions.RemoveEmptyEntries);
        for (int index = 0; index < parts.Length - 1; index++)
        {
            if (parts[index] is not ("ip4" or "ip6")) continue;
            return IPAddress.TryParse(parts[index + 1], out ip);
        }

        return false;
    }

    private static (string Address, int Port) ParseEndPoint(Multiaddress address)
    {
        var parts = address.ToString().Split('/', StringSplitOptions.RemoveEmptyEntries);
        var ip = string.Empty;
        var port = 0;
        for (var index = 0; index < parts.Length - 1; index++)
        {
            if (parts[index] is "ip4" or "ip6") ip = parts[index + 1];
            else if (parts[index] is "udp" && int.TryParse(parts[index + 1], out var parsed)) port = parsed;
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
