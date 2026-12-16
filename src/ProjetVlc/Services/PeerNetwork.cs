using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ProjetVlc.Models;

namespace ProjetVlc.Services;

// P2P discovery: UDP broadcast heartbeats on the LAN plus a manual IP:port
// fallback. The protocol is specified and versioned in Doc/protocole-p2p.md.
public sealed class PeerNetworkService : IDisposable
{
    // Port from the settings mockup (Doc/maquettes/parametres.png).
    public const int Port = 51821;
    public const string ProtocolName = "bitruisseau-p2p";
    public const int ProtocolVersion = 1;
    public const int AnnounceIntervalMs = 2000;
    public const int OnlineTimeoutMs = 6000;
    public const int CatalogResponseTimeoutMs = 2000;
    public const int TransferChunkBytes = 512;
    private const int CatalogPageLimit = 40;
    private const int MaxCatalogDatagramBytes = 1300;
    private const int TransferWindow = 16;
    private const int ChunkReceiveTimeoutMs = 150;
    private const int ChunkRetryMs = 800;
    private const int MaxChunkAttempts = 10;
    private const long MaxTransferBytes = 512L * 1024 * 1024;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private sealed class PeerRecord
    {
        public required string Id { get; init; }
        public required string Name { get; set; }
        public required string Address { get; init; }
        public required int PeerPort { get; init; }
        public int TrackCount { get; set; }
        public DateTime LastSeenUtc { get; set; }
        public bool SaidBye { get; set; }
    }

    // Mutable DTO used only for JSON (de)serialization.
    private sealed class WireMessage
    {
        public string? Protocol { get; set; }
        public int? Version { get; set; }
        public string? Type { get; set; }
        public string? Id { get; set; }
        public string? Name { get; set; }
        public int? Tracks { get; set; }
        public string? Target { get; set; }
        public string? RequestId { get; set; }
        public int? Offset { get; set; }
        public int? Limit { get; set; }
        public int? Total { get; set; }
        public List<WireCatalogItem>? Items { get; set; }
        public string? FileId { get; set; }
        public long? Size { get; set; }
        public string? Sha256 { get; set; }
        public int? ChunkSize { get; set; }
        public int? ChunkCount { get; set; }
        public int? Index { get; set; }
        public string? Data { get; set; }
        public string? Error { get; set; }
    }

    private sealed class WireCatalogItem
    {
        public string? Id { get; set; }
        public string? Title { get; set; }
        public string? Artist { get; set; }
        public string? Format { get; set; }
        public long? SizeBytes { get; set; }
    }

    private readonly string _id = Guid.NewGuid().ToString("N");
    private readonly string _name;
    private readonly object _lock = new();
    private readonly object _sendLock = new();
    private readonly Dictionary<string, PeerRecord> _peers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IPEndPoint> _manualPeers = new(StringComparer.OrdinalIgnoreCase);
    private List<SharedTrack> _catalog = [];
    private List<string> _sharedFolders = [];

    private UdpClient? _udp;
    private CancellationTokenSource? _cts;
    private int _trackCount;
    private volatile bool _sharing;

    public PeerNetworkService(string? name = null)
    {
        _name = string.IsNullOrWhiteSpace(name) ? Environment.MachineName : name.Trim();
    }

    // Non-empty when the discovery socket could not be opened; the UI shows it
    // instead of crashing when the port is unavailable.
    public string Error { get; private set; } = string.Empty;

    public bool Start()
    {
        if (_udp is not null) return true;

        try
        {
            var udp = new UdpClient();
            // Two instances on the same PC must share the discovery port:
            // broadcast datagrams are delivered to every matching socket.
            udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            udp.EnableBroadcast = true;
            udp.Client.Bind(new IPEndPoint(IPAddress.Any, Port));
            _udp = udp;
            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            _ = Task.Run(() => ListenAsync(udp, token));
            _ = Task.Run(() => AnnounceAsync(udp, token));
            return true;
        }
        catch (Exception exception) when (exception is SocketException or UnauthorizedAccessException)
        {
            Error = $"Réseau indisponible : {exception.Message}";
            return false;
        }
    }

    public void Stop()
    {
        var udp = _udp;
        if (udp is null) return;
        _udp = null;

        // Tell the peers right away so they flip to offline without waiting
        // for the heartbeat timeout.
        SendBye(udp);

        _cts?.Cancel();
        udp.Dispose();
        _cts?.Dispose();
        _cts = null;
    }

    public void Dispose() => Stop();

    public void SetTrackCount(int count) => Volatile.Write(ref _trackCount, Math.Max(0, count));

    // Sharing is off until the user turns it on (criterion F1). When off, this
    // instance no longer announces or answers any query; when switched off it
    // sends a bye so peers drop it without waiting for the timeout.
    public bool SharingEnabled => _sharing;

    public void SetSharing(bool enabled)
    {
        if (_sharing == enabled) return;
        _sharing = enabled;

        var udp = _udp;
        if (udp is null) return;

        if (enabled) SendAnnounce(udp);
        else SendBye(udp);
    }

    // Snapshot served to peers asking for this instance's catalog. It is read-only
    // for the remote side; no file content or local path is exposed.
    public void SetCatalog(IEnumerable<SharedTrack> tracks)
    {
        var snapshot = tracks.ToList();
        lock (_lock) _catalog = snapshot;
    }

    // Folders that file requests are confined to (criterion F4).
    public void SetSharedFolders(IEnumerable<string> folders)
    {
        var snapshot = folders.Where(folder => !string.IsNullOrWhiteSpace(folder)).ToList();
        lock (_lock) _sharedFolders = snapshot;
    }

    public bool AddManualPeer(string input, out string error)
    {
        if (!TryParseEndpoint(input, out var endpoint, out error)) return false;

        lock (_lock) _manualPeers[EndpointKey(endpoint)] = endpoint;
        SendQueryTo(endpoint);
        return true;
    }

    // Used by the "Actualiser" button: send an announce and probe manual peers
    // without waiting for the next heartbeat.
    public void RefreshNow()
    {
        var udp = _udp;
        if (udp is null) return;

        _ = Task.Run(() => SendAnnounce(udp));
    }

    public IReadOnlyList<PeerInfo> GetPeers()
    {
        var now = DateTime.UtcNow;

        lock (_lock)
        {
            var result = new List<PeerInfo>();
            var knownEndpoints = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var peer in _peers.Values)
            {
                var online = !peer.SaidBye
                    && (now - peer.LastSeenUtc).TotalMilliseconds <= OnlineTimeoutMs;
                knownEndpoints.Add(EndpointKey(peer.Address, peer.PeerPort));
                result.Add(new PeerInfo(
                    peer.Id,
                    peer.Name,
                    peer.Address,
                    peer.PeerPort,
                    // The mockup shows "0 morceau" on an offline row.
                    online ? peer.TrackCount : 0,
                    online));
            }

            // Manual endpoints that never answered still get a row so the user
            // sees what was typed and knows it is offline.
            foreach (var (key, endpoint) in _manualPeers)
            {
                if (knownEndpoints.Contains(key)) continue;
                result.Add(new PeerInfo(
                    $"manual:{key}",
                    "Pair manuel",
                    endpoint.Address.ToString(),
                    endpoint.Port,
                    0,
                    false));
            }

            return result
                .OrderByDescending(peer => peer.IsOnline)
                .ThenBy(peer => peer.Name, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(peer => peer.Address)
                .ToList();
        }
    }

    // Fetches the selected peer catalog page by page. A temporary UDP socket
    // receives the unicast answers on an ephemeral port, so two instances on the
    // same PC cannot steal each other's responses.
    public async Task<IReadOnlyList<RemoteTrack>> FetchCatalogAsync(PeerInfo peer, CancellationToken cancellationToken)
    {
        if (_udp is null) throw new PeerUnavailableException("Réseau indisponible.");
        if (string.IsNullOrWhiteSpace(peer.Id) || peer.Id.StartsWith("manual:", StringComparison.Ordinal))
            throw new PeerUnavailableException("Pair hors ligne — impossible de charger le catalogue.");

        var live = GetPeers().FirstOrDefault(candidate => candidate.Id == peer.Id);
        if (live is null || !live.IsOnline)
            throw new PeerUnavailableException("Pair hors ligne — impossible de charger le catalogue.");

        if (!IPAddress.TryParse(peer.Address, out var address) || address.AddressFamily != AddressFamily.InterNetwork)
            throw new PeerUnavailableException("Adresse du pair invalide.");

        var endpoint = new IPEndPoint(address, peer.Port);
        var items = new List<RemoteTrack>();
        var offset = 0;
        var total = 0;
        var pages = 0;

        using var socket = new UdpClient(AddressFamily.InterNetwork);
        socket.EnableBroadcast = true;

        do
        {
            cancellationToken.ThrowIfCancellationRequested();

            // A peer that leaves between two pages is reported without waiting
            // for the full response timeout.
            live = GetPeers().FirstOrDefault(candidate => candidate.Id == peer.Id);
            if (live is null || !live.IsOnline)
                throw new PeerUnavailableException("Pair hors ligne — impossible de charger le catalogue.");

            var requestId = Guid.NewGuid().ToString("N");
            var request = BuildCatalogRequest(requestId, peer.Id, offset, CatalogPageLimit);
            var bytes = JsonSerializer.SerializeToUtf8Bytes(request, JsonOptions);

            SendBytes(socket, bytes, endpoint);
            foreach (var target in GetBroadcastTargets())
                SendBytes(socket, bytes, new IPEndPoint(target, Port));

            var response = await ReceiveCatalogResponseAsync(socket, requestId, peer.Id, cancellationToken);
            if (response is null) throw new TimeoutException("Le pair n'a pas répondu.");

            var responseOffset = response.Offset ?? offset;
            if (responseOffset != offset) throw new InvalidDataException("Réponse de catalogue incohérente.");

            total = Math.Max(0, response.Total ?? 0);
            var pageItems = response.Items ?? [];
            if (pageItems.Count == 0) break;

            foreach (var item in pageItems)
            {
                items.Add(new RemoteTrack(
                    item.Id?.Trim() ?? string.Empty,
                    item.Title?.Trim() ?? string.Empty,
                    item.Artist?.Trim() ?? string.Empty,
                    item.Format?.Trim() ?? string.Empty,
                    Math.Max(0, item.SizeBytes ?? 0)));
            }

            offset += pageItems.Count;
            pages++;
            if (total <= 0 || offset >= total) break;
            if (pages > 512) throw new InvalidDataException("Catalogue trop grand.");
        }
        while (true);

        items.Sort((left, right) =>
            string.Compare(left.TitleText, right.TitleText, StringComparison.CurrentCultureIgnoreCase));
        return items;
    }

    // Downloads one shared file to destinationPath over the same UDP protocol.
    // Chunks are requested in a sliding window and the result is checked
    // against the SHA-256 announced by the peer before it is moved in place.
    public async Task<string> DownloadFileAsync(
        PeerInfo peer,
        RemoteTrack track,
        string destinationPath,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        if (_udp is null) throw new PeerUnavailableException("Réseau indisponible.");
        if (string.IsNullOrWhiteSpace(track.Id)) throw new InvalidDataException("Morceau distant invalide.");
        if (string.IsNullOrWhiteSpace(destinationPath)) throw new IOException("Destination invalide.");

        EnsurePeerOnline(peer);
        if (!IPAddress.TryParse(peer.Address, out var address) || address.AddressFamily != AddressFamily.InterNetwork)
            throw new PeerUnavailableException("Adresse du pair invalide.");

        var endpoint = new IPEndPoint(address, peer.Port);
        var requestId = Guid.NewGuid().ToString("N");

        using var socket = new UdpClient(AddressFamily.InterNetwork);
        socket.EnableBroadcast = true;

        SendRequest(socket, BuildFileRequest(requestId, peer.Id, track.Id), endpoint);

        WireMessage? meta;
        using (var metaTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            metaTimeout.CancelAfter(CatalogResponseTimeoutMs);
            meta = await ReceiveTransferMessageAsync(socket, requestId, peer.Id, metaTimeout.Token, cancellationToken);
        }

        if (meta is null) throw new TimeoutException("Le pair n'a pas répondu.");
        if (meta.Type == "file-error")
            throw new IOException(string.IsNullOrWhiteSpace(meta.Error) ? "Le pair a refusé le fichier." : meta.Error);

        var size = meta.Size ?? -1;
        var sha256 = meta.Sha256?.Trim().ToLowerInvariant() ?? string.Empty;
        var chunkSize = meta.ChunkSize ?? 0;
        var chunkCount = meta.ChunkCount ?? 0;
        if (size < 0 || size > MaxTransferBytes
            || chunkSize is < 1 or > TransferChunkBytes
            || sha256.Length != 64
            || chunkCount != (size + chunkSize - 1) / chunkSize)
            throw new InvalidDataException("Réponse de fichier incohérente.");

        var fullDestination = Path.GetFullPath(destinationPath);
        var directory = Path.GetDirectoryName(fullDestination);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

        var tempPath = fullDestination + ".part";
        var sentAt = new long[chunkCount];
        var attempts = new int[chunkCount];
        var pending = new HashSet<int>();
        var buffered = new Dictionary<int, byte[]>();
        var nextSend = 0;
        var nextWrite = 0;
        var clock = Stopwatch.StartNew();

        try
        {
            await using (var file = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 8192, useAsync: true))
            {
                while (nextWrite < chunkCount)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    while (nextSend < chunkCount && nextSend - nextWrite < TransferWindow)
                    {
                        SendChunkRequest(socket, peer.Id, requestId, track.Id, nextSend, endpoint);
                        sentAt[nextSend] = clock.ElapsedMilliseconds;
                        attempts[nextSend] = 1;
                        pending.Add(nextSend);
                        nextSend++;
                    }

                    using (var tick = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                    {
                        tick.CancelAfter(ChunkReceiveTimeoutMs);
                        try
                        {
                            while (true)
                            {
                                var message = await ReceiveTransferMessageAsync(socket, requestId, peer.Id, tick.Token, cancellationToken);
                                if (message is null) break;
                                if (message.Type == "file-error")
                                    throw new IOException(string.IsNullOrWhiteSpace(message.Error)
                                        ? "Le pair a interrompu le transfert."
                                        : message.Error);
                                if (message.Type != "chunk-response") continue;

                                var index = message.Index ?? -1;
                                if (index < 0 || index >= chunkCount) continue;
                                if (!pending.Remove(index)) continue;

                                var data = Convert.FromBase64String(message.Data ?? string.Empty);
                                var expected = (int)Math.Min(chunkSize, size - (long)index * chunkSize);
                                if (data.Length != expected) throw new InvalidDataException("Bloc reçu de taille incorrecte.");

                                // Chunks can arrive out of order: keep them until the gap closes.
                                if (index != nextWrite)
                                {
                                    buffered[index] = data;
                                }
                                else
                                {
                                    await file.WriteAsync(data, cancellationToken);
                                    nextWrite++;
                                    while (buffered.Remove(nextWrite, out var queued))
                                    {
                                        await file.WriteAsync(queued, cancellationToken);
                                        nextWrite++;
                                    }

                                    progress?.Report((double)nextWrite / chunkCount);
                                }

                                // The current window is complete: send the next blocks
                                // without waiting for the short tick to expire.
                                if (pending.Count == 0) break;
                            }
                        }
                        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                        {
                            // Short tick expired; stale chunks are resent below.
                        }
                    }

                    var now = clock.ElapsedMilliseconds;
                    foreach (var index in pending.OrderBy(index => index).ToList())
                    {
                        if (now - sentAt[index] < ChunkRetryMs) continue;
                        if (attempts[index] >= MaxChunkAttempts)
                            throw new TimeoutException("Le pair ne répond plus — téléchargement interrompu.");
                        attempts[index]++;
                        SendChunkRequest(socket, peer.Id, requestId, track.Id, index, endpoint);
                        sentAt[index] = now;
                    }
                }

                await file.FlushAsync(cancellationToken);
            }

            string hash;
            await using (var received = File.OpenRead(tempPath))
                hash = Convert.ToHexString(await SHA256.HashDataAsync(received, cancellationToken)).ToLowerInvariant();

            if (new FileInfo(tempPath).Length != size || !string.Equals(hash, sha256, StringComparison.Ordinal))
                throw new InvalidDataException("Le fichier reçu est altéré (taille ou SHA-256 différents).");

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

    private void EnsurePeerOnline(PeerInfo peer)
    {
        if (string.IsNullOrWhiteSpace(peer.Id) || peer.Id.StartsWith("manual:", StringComparison.Ordinal))
            throw new PeerUnavailableException("Pair hors ligne — impossible de télécharger.");

        var live = GetPeers().FirstOrDefault(candidate => candidate.Id == peer.Id);
        if (live is null || !live.IsOnline)
            throw new PeerUnavailableException("Pair hors ligne — impossible de télécharger.");
    }

    private void SendChunkRequest(UdpClient socket, string targetId, string requestId, string fileId, int index, IPEndPoint endpoint) =>
        SendRequest(socket, new WireMessage
        {
            Protocol = ProtocolName,
            Version = ProtocolVersion,
            Type = "chunk-request",
            Id = _id,
            Name = _name,
            Target = targetId,
            RequestId = requestId,
            FileId = fileId,
            Index = index,
            ChunkSize = TransferChunkBytes,
        }, endpoint);

    private static void SendRequest(UdpClient socket, WireMessage message, IPEndPoint endpoint)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(message, JsonOptions);
        SendBytes(socket, bytes, endpoint);
        foreach (var target in GetBroadcastTargets())
            SendBytes(socket, bytes, new IPEndPoint(target, Port));
    }

    private static async Task<WireMessage?> ReceiveTransferMessageAsync(
        UdpClient socket, string requestId, string peerId, CancellationToken timeoutToken, CancellationToken cancellationToken)
    {
        try
        {
            while (true)
            {
                var result = await socket.ReceiveAsync(timeoutToken);
                if (result.Buffer.Length is 0 or > 1400) continue;

                WireMessage? message;
                try
                {
                    message = JsonSerializer.Deserialize<WireMessage>(result.Buffer, JsonOptions);
                }
                catch (JsonException)
                {
                    continue;
                }

                if (message is null) continue;
                if (!string.Equals(message.Protocol, ProtocolName, StringComparison.Ordinal)) continue;
                if (message.Version != ProtocolVersion) continue;
                if (message.Type is not ("chunk-response" or "file-error" or "file-response")) continue;
                if (!string.Equals(message.RequestId, requestId, StringComparison.Ordinal)) continue;
                if (message.Id != peerId) continue;
                return message;
            }
        }
        catch (OperationCanceledException) when (timeoutToken.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    private static async Task<WireMessage?> ReceiveCatalogResponseAsync(
        UdpClient socket, string requestId, string peerId, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(CatalogResponseTimeoutMs);

        try
        {
            while (true)
            {
                var result = await socket.ReceiveAsync(timeout.Token);
                if (result.Buffer.Length is 0 or > 1400) continue;

                WireMessage? message;
                try
                {
                    message = JsonSerializer.Deserialize<WireMessage>(result.Buffer, JsonOptions);
                }
                catch (JsonException)
                {
                    continue;
                }

                if (message is null) continue;
                if (!string.Equals(message.Protocol, ProtocolName, StringComparison.Ordinal)) continue;
                if (message.Version != ProtocolVersion) continue;
                if (!string.Equals(message.Type, "catalog-response", StringComparison.Ordinal)) continue;
                if (!string.Equals(message.RequestId, requestId, StringComparison.Ordinal)) continue;
                if (message.Id != peerId) continue;
                return message;
            }
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("Le pair n'a pas répondu.");
        }
    }

    private async Task ListenAsync(UdpClient udp, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                var result = await udp.ReceiveAsync(token);
                HandlePacket(result.Buffer, result.RemoteEndPoint);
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

    private async Task AnnounceAsync(UdpClient udp, CancellationToken token)
    {
        try
        {
            // First announce immediately: peers must see us well under 5 s.
            SendAnnounce(udp);

            while (!token.IsCancellationRequested)
            {
                await Task.Delay(AnnounceIntervalMs, token);
                SendAnnounce(udp);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void HandlePacket(byte[] buffer, IPEndPoint remote)
    {
        if (buffer.Length is 0 or > 1400) return;

        WireMessage? message;
        try
        {
            message = JsonSerializer.Deserialize<WireMessage>(buffer, JsonOptions);
        }
        catch (JsonException)
        {
            return;
        }

        if (message is null) return;
        if (!string.Equals(message.Protocol, ProtocolName, StringComparison.Ordinal)) return;
        if (message.Version != ProtocolVersion) return;
        if (string.IsNullOrWhiteSpace(message.Id) || message.Id == _id) return;

        var type = message.Type;
        // With sharing off, every request is refused silently: the peer must
        // not obtain the catalog or any file (criterion F1).
        if (type is "catalog-request" or "file-request" or "chunk-request")
        {
            if (!_sharing) return;
            if (type == "catalog-request")
            {
                HandleCatalogRequest(message, remote);
            }
            else
            {
                // File work runs off the receive loop so the listen socket keeps
                // reading and several transfers can progress in parallel (F5, F6).
                _ = Task.Run(() =>
                {
                    if (type == "file-request") HandleFileRequest(message, remote);
                    else HandleChunkRequest(message, remote);
                });
            }

            return;
        }

        if (type == "query")
        {
            if (!_sharing) return;

            // Unicast answer so a peer entered manually sees us even when
            // broadcast is blocked by the network.
            var udp = _udp;
            if (udp is null) return;
            var reply = JsonSerializer.SerializeToUtf8Bytes(BuildMessage("announce"), JsonOptions);
            SendBytes(udp, reply, remote);
            return;
        }

        if (type is not ("announce" or "bye")) return;

        var address = remote.Address.ToString();
        var name = string.IsNullOrWhiteSpace(message.Name) ? address : message.Name.Trim();
        var now = DateTime.UtcNow;

        lock (_lock)
        {
            if (type == "bye")
            {
                if (_peers.TryGetValue(message.Id, out var gone)) gone.SaidBye = true;
                return;
            }

            // A restarted instance gets a new id: drop its stale offline rows
            // so the same peer does not appear twice.
            var stale = _peers.Values
                .Where(peer => peer.Id != message.Id
                    && peer.Address == address
                    && peer.Name == name
                    && (peer.SaidBye || (now - peer.LastSeenUtc).TotalMilliseconds > OnlineTimeoutMs))
                .Select(peer => peer.Id)
                .ToList();
            foreach (var staleId in stale) _peers.Remove(staleId);

            if (_peers.TryGetValue(message.Id, out var existing))
            {
                existing.Name = name;
                existing.TrackCount = Math.Max(0, message.Tracks ?? 0);
                existing.LastSeenUtc = now;
                existing.SaidBye = false;
            }
            else
            {
                _peers[message.Id] = new PeerRecord
                {
                    Id = message.Id,
                    Name = name,
                    Address = address,
                    PeerPort = remote.Port,
                    TrackCount = Math.Max(0, message.Tracks ?? 0),
                    LastSeenUtc = now,
                };
            }
        }
    }

    private void HandleCatalogRequest(WireMessage request, IPEndPoint remote)
    {
        var udp = _udp;
        if (udp is null) return;
        if (!string.Equals(request.Target, _id, StringComparison.Ordinal)) return;
        if (string.IsNullOrWhiteSpace(request.RequestId)) return;

        var offset = request.Offset ?? 0;
        if (offset < 0) return;
        var limit = Math.Clamp(request.Limit ?? CatalogPageLimit, 1, 50);

        List<SharedTrack> catalog;
        lock (_lock) catalog = _catalog;

        if (offset > catalog.Count) offset = catalog.Count;

        var items = new List<WireCatalogItem>();
        var end = Math.Min(catalog.Count, offset + limit);
        for (var index = offset; index < end; index++)
        {
            var track = catalog[index].Track;
            items.Add(new WireCatalogItem
            {
                Id = track.Id,
                Title = Truncate(track.TitleText, 120),
                Artist = Truncate(track.ArtistText, 120),
                Format = Truncate(track.FormatText, 8),
                SizeBytes = Math.Max(0, track.SizeBytes),
            });

            // Keep each datagram below the 1400-byte protocol limit with margin.
            var candidate = BuildCatalogResponse(request.RequestId, offset, catalog.Count, items);
            if (JsonSerializer.SerializeToUtf8Bytes(candidate, JsonOptions).Length > MaxCatalogDatagramBytes)
            {
                items.RemoveAt(items.Count - 1);
                break;
            }
        }

        var response = BuildCatalogResponse(request.RequestId, offset, catalog.Count, items);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(response, JsonOptions);
        if (bytes.Length > 1400) return;
        SendBytes(udp, bytes, remote);
    }

    private WireMessage BuildMessage(string type) => new()
    {
        Protocol = ProtocolName,
        Version = ProtocolVersion,
        Type = type,
        Id = _id,
        Name = _name,
        Tracks = Volatile.Read(ref _trackCount),
    };

    private WireMessage BuildCatalogRequest(string requestId, string targetId, int offset, int limit) => new()
    {
        Protocol = ProtocolName,
        Version = ProtocolVersion,
        Type = "catalog-request",
        Id = _id,
        Name = _name,
        Target = targetId,
        RequestId = requestId,
        Offset = offset,
        Limit = limit,
    };

    private WireMessage BuildCatalogResponse(string requestId, int offset, int total, List<WireCatalogItem> items) => new()
    {
        Protocol = ProtocolName,
        Version = ProtocolVersion,
        Type = "catalog-response",
        Id = _id,
        Name = _name,
        RequestId = requestId,
        Offset = offset,
        Total = total,
        Items = items,
    };

    private WireMessage BuildFileRequest(string requestId, string targetId, string fileId) => new()
    {
        Protocol = ProtocolName,
        Version = ProtocolVersion,
        Type = "file-request",
        Id = _id,
        Name = _name,
        Target = targetId,
        RequestId = requestId,
        FileId = fileId,
    };

    // ————————————————————————— Partage de fichiers (service serveur)

    private void HandleFileRequest(WireMessage request, IPEndPoint remote)
    {
        var udp = _udp;
        if (udp is null || !_sharing) return;
        if (!string.Equals(request.Target, _id, StringComparison.Ordinal)) return;
        if (string.IsNullOrWhiteSpace(request.RequestId)) return;

        if (!TryResolveSharedFile(request.FileId, out var path))
        {
            SendTransferError(udp, remote, request.RequestId, "Fichier introuvable ou hors du dossier partagé.");
            return;
        }

        try
        {
            var info = new FileInfo(path);
            if (info.Length > MaxTransferBytes)
            {
                SendTransferError(udp, remote, request.RequestId, "Fichier trop volumineux pour le transfert.");
                return;
            }

            string hash;
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                hash = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();

            SendTo(udp, new WireMessage
            {
                Protocol = ProtocolName,
                Version = ProtocolVersion,
                Type = "file-response",
                Id = _id,
                Name = _name,
                RequestId = request.RequestId,
                FileId = request.FileId,
                Size = info.Length,
                Sha256 = hash,
                ChunkSize = TransferChunkBytes,
                ChunkCount = (int)((info.Length + TransferChunkBytes - 1) / TransferChunkBytes),
            }, remote);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            SendTransferError(udp, remote, request.RequestId, "Lecture du fichier impossible.");
        }
    }

    private void HandleChunkRequest(WireMessage request, IPEndPoint remote)
    {
        var udp = _udp;
        if (udp is null || !_sharing) return;
        if (!string.Equals(request.Target, _id, StringComparison.Ordinal)) return;
        if (string.IsNullOrWhiteSpace(request.RequestId)) return;

        var index = request.Index ?? -1;
        if (index < 0)
        {
            SendTransferError(udp, remote, request.RequestId, "Index de bloc invalide.");
            return;
        }

        if (!TryResolveSharedFile(request.FileId, out var path))
        {
            SendTransferError(udp, remote, request.RequestId, "Fichier introuvable ou hors du dossier partagé.");
            return;
        }

        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var offset = (long)index * TransferChunkBytes;
            if (offset > stream.Length)
            {
                SendTransferError(udp, remote, request.RequestId, "Bloc hors limites.");
                return;
            }

            var length = (int)Math.Min(TransferChunkBytes, stream.Length - offset);
            var buffer = new byte[length];
            stream.Seek(offset, SeekOrigin.Begin);
            var read = 0;
            while (read < length)
            {
                var count = stream.Read(buffer, read, length - read);
                if (count == 0) break;
                read += count;
            }

            if (read != length)
            {
                SendTransferError(udp, remote, request.RequestId, "Lecture du fichier impossible.");
                return;
            }

            SendTo(udp, new WireMessage
            {
                Protocol = ProtocolName,
                Version = ProtocolVersion,
                Type = "chunk-response",
                Id = _id,
                Name = _name,
                RequestId = request.RequestId,
                FileId = request.FileId,
                Index = index,
                Data = Convert.ToBase64String(buffer),
            }, remote);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            SendTransferError(udp, remote, request.RequestId, "Lecture du fichier impossible.");
        }
    }

    // The peer only sends a catalog id: the path is looked up locally and must
    // stay under a shared folder with no symbolic link (criterion F4).
    private bool TryResolveSharedFile(string? fileId, out string path)
    {
        path = string.Empty;
        if (string.IsNullOrWhiteSpace(fileId)) return false;

        SharedTrack? entry;
        List<string> roots;
        lock (_lock)
        {
            entry = _catalog.FirstOrDefault(candidate => string.Equals(candidate.Track.Id, fileId, StringComparison.Ordinal));
            roots = _sharedFolders;
        }

        if (entry is null) return false;
        return SharedFilePolicy.IsAllowed(roots, entry.FilePath, out path);
    }

    private void SendTransferError(UdpClient udp, IPEndPoint remote, string requestId, string message) =>
        SendTo(udp, new WireMessage
        {
            Protocol = ProtocolName,
            Version = ProtocolVersion,
            Type = "file-error",
            Id = _id,
            Name = _name,
            RequestId = requestId,
            Error = message,
        }, remote);

    private void SendTo(UdpClient udp, WireMessage message, IPEndPoint remote)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(message, JsonOptions);
        if (bytes.Length > 1400) return;
        lock (_sendLock)
        {
            SendBytes(udp, bytes, remote);
        }
    }

    private static string Truncate(string? value, int max) =>
        string.IsNullOrEmpty(value) ? string.Empty : value.Length <= max ? value : value[..max];

    private void SendAnnounce(UdpClient udp)
    {
        // A non-sharing instance stays silent on the network but can still
        // probe its manual peers to browse their catalogs.
        if (_sharing)
        {
            try
            {
                var bytes = JsonSerializer.SerializeToUtf8Bytes(BuildMessage("announce"), JsonOptions);
                lock (_sendLock)
                {
                    foreach (var target in GetBroadcastTargets())
                        SendBytes(udp, bytes, new IPEndPoint(target, Port));
                }
            }
            catch (ObjectDisposedException)
            {
                return;
            }
        }

        SendQueryToManualPeers(udp);
    }

    private void SendBye(UdpClient udp)
    {
        try
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(BuildMessage("bye"), JsonOptions);
            foreach (var target in GetBroadcastTargets())
                SendBytes(udp, bytes, new IPEndPoint(target, Port));
            foreach (var endpoint in SnapshotManualEndpoints())
                SendBytes(udp, bytes, endpoint);
        }
        catch (JsonException)
        {
            // The socket is going away anyway.
        }
    }

    private void SendQueryTo(IPEndPoint endpoint)
    {
        var udp = _udp;
        if (udp is null) return;

        var bytes = JsonSerializer.SerializeToUtf8Bytes(BuildMessage("query"), JsonOptions);
        SendBytes(udp, bytes, endpoint);
    }

    private void SendQueryToManualPeers(UdpClient udp)
    {
        var endpoints = SnapshotManualEndpoints();
        if (endpoints.Count == 0) return;

        var bytes = JsonSerializer.SerializeToUtf8Bytes(BuildMessage("query"), JsonOptions);
        foreach (var endpoint in endpoints) SendBytes(udp, bytes, endpoint);
    }

    private List<IPEndPoint> SnapshotManualEndpoints()
    {
        lock (_lock) return _manualPeers.Values.ToList();
    }

    private static void SendBytes(UdpClient udp, byte[] bytes, IPEndPoint endpoint)
    {
        try
        {
            udp.Send(bytes, bytes.Length, endpoint);
        }
        catch (Exception exception) when (exception is SocketException or ObjectDisposedException)
        {
            // One unreachable interface or a closing socket must not stop the others.
        }
    }

    // Broadcast targets cover the LAN (limited + per-interface directed
    // broadcast) and the loopback broadcast for two instances on the same PC.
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
                    if (unicast.IPv4Mask is null) continue;

                    var ip = unicast.Address.GetAddressBytes();
                    var mask = unicast.IPv4Mask.GetAddressBytes();
                    var broadcast = new byte[4];
                    for (var index = 0; index < 4; index++)
                        broadcast[index] = (byte)(ip[index] | ~mask[index]);

                    Add(new IPAddress(broadcast));
                }
            }
        }
        catch (NetworkInformationException)
        {
            // Without interface details the limited and loopback broadcasts remain.
        }

        return targets;
    }

    private static bool TryParseEndpoint(string input, out IPEndPoint endpoint, out string error)
    {
        endpoint = default!;
        error = string.Empty;

        var text = input.Trim();
        if (text.Length == 0)
        {
            error = "Saisissez l'adresse d'un pair au format IP:port.";
            return false;
        }

        var colon = text.LastIndexOf(':');
        var host = text;
        var port = Port;

        if (colon >= 0)
        {
            host = text[..colon];
            if (!int.TryParse(text[(colon + 1)..], out port) || port is < 1 or > 65535)
            {
                error = "Port invalide — saisissez un nombre entre 1 et 65535.";
                return false;
            }
        }

        if (!IPAddress.TryParse(host, out var address) || address.AddressFamily != AddressFamily.InterNetwork)
        {
            error = "Adresse invalide — format attendu : IP:port (ex. 192.168.1.24:51821).";
            return false;
        }

        endpoint = new IPEndPoint(address, port);
        return true;
    }

    private static string EndpointKey(IPEndPoint endpoint) => EndpointKey(endpoint.Address.ToString(), endpoint.Port);

    private static string EndpointKey(string address, int port) => $"{address}:{port}";
}

// Raised when the selected peer cannot answer a catalog request because it is
// offline or its address is not usable.
public sealed class PeerUnavailableException : Exception
{
    public PeerUnavailableException(string message) : base(message)
    {
    }
}
