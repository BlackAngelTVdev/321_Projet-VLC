using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;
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

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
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
    }

    private readonly string _id = Guid.NewGuid().ToString("N");
    private readonly string _name;
    private readonly object _lock = new();
    private readonly object _sendLock = new();
    private readonly Dictionary<string, PeerRecord> _peers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IPEndPoint> _manualPeers = new(StringComparer.OrdinalIgnoreCase);

    private UdpClient? _udp;
    private CancellationTokenSource? _cts;
    private int _trackCount;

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

        _cts?.Cancel();
        udp.Dispose();
        _cts?.Dispose();
        _cts = null;
    }

    public void Dispose() => Stop();

    public void SetTrackCount(int count) => Volatile.Write(ref _trackCount, Math.Max(0, count));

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
        if (type == "query")
        {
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

    private WireMessage BuildMessage(string type) => new()
    {
        Protocol = ProtocolName,
        Version = ProtocolVersion,
        Type = type,
        Id = _id,
        Name = _name,
        Tracks = Volatile.Read(ref _trackCount),
    };

    private void SendAnnounce(UdpClient udp)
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

        SendQueryToManualPeers(udp);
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
