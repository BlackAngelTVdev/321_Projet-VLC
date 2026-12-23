using System.Net;
using System.Net.NetworkInformation;
using Makaretu.Dns;
using Multiformats.Address;
using Nethermind.Libp2p.Core;
using Nethermind.Libp2p.Core.Discovery;

namespace ProjetVlc.Services;

// mDNS discovery: advertises the peer listening addresses (dnsaddr=...) and
// the peer name (name=...) in a TXT record, and feeds discovered peers to the
// libp2p peer store so the list shows the nickname before any QUIC exchange.
// Loopback is added to Makaretu's interface list so two instances on the same
// machine discover each other even when the LAN interface does not loop
// multicast packets back to the host.
public sealed class LanDiscovery : IDisposable
{
    private const string ServiceType = "_p2p._udp";
    private const int QueryIntervalMs = 5000;

    private readonly IPeerStore _peerStore;
    private readonly string _name;
    private MulticastService? _mdns;
    private ServiceDiscovery? _discovery;
    private CancellationTokenSource? _cts;
    private string _localPeerId = string.Empty;

    public LanDiscovery(IPeerStore peerStore, string name)
    {
        _peerStore = peerStore;
        _name = name;
    }

    // Raised with the peer id and the name read from the TXT record.
    public event Action<string, string>? PeerNameDiscovered;

    public void Start(IReadOnlyList<Multiaddress> localAddresses, CancellationToken token)
    {
        _localPeerId = localAddresses
            .Select(address => address.GetPeerId()?.ToString())
            .FirstOrDefault(id => !string.IsNullOrEmpty(id)) ?? string.Empty;
        if (_localPeerId.Length == 0)
            throw new InvalidOperationException("Adresse d'écoute sans identifiant de pair.");

        NetworkInterface[] loopbacks = NetworkInterface.GetAllNetworkInterfaces()
            .Where(nic => nic.NetworkInterfaceType == NetworkInterfaceType.Loopback
                && nic.OperationalStatus == OperationalStatus.Up)
            .ToArray();

        var mdns = new MulticastService(nics => nics.Concat(loopbacks));
        mdns.Start();
        _mdns = mdns;

        var discovery = new ServiceDiscovery(mdns);
        _discovery = discovery;
        _cts = CancellationTokenSource.CreateLinkedTokenSource(token);

        var addresses = new List<IPAddress> { IPAddress.Loopback };
        foreach (Multiaddress address in localAddresses)
        {
            if (TryGetIP(address, out IPAddress? ip) && ip is not null) addresses.Add(ip);
        }

        var profile = new ServiceProfile(Guid.NewGuid().ToString("N"), ServiceType, 0, addresses.Distinct());
        profile.Resources.RemoveAll(record => record is TXTRecord);

        var entries = new List<string>();
        foreach (Multiaddress address in localAddresses)
        {
            // The TXT spec caps a single string at 255 characters.
            string entry = $"dnsaddr={address}";
            if (entry.Length <= 255 && !entries.Contains(entry)) entries.Add(entry);
        }

        if (!string.IsNullOrWhiteSpace(_name))
        {
            string nameEntry = $"name={_name}";
            if (nameEntry.Length <= 255) entries.Add(nameEntry);
        }

        profile.Resources.Add(new TXTRecord { Name = profile.FullyQualifiedName, Strings = entries });

        discovery.ServiceInstanceDiscovered += (_, args) => OnInstanceDiscovered(args);
        discovery.Advertise(profile);
        _ = RunAsync(discovery, _cts.Token);
    }

    private async Task RunAsync(ServiceDiscovery discovery, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                discovery.QueryServiceInstances(new DomainName(ServiceType));
            }
            catch (Exception)
            {
                // A failed query is retried on the next tick.
            }

            try
            {
                await Task.Delay(QueryIntervalMs, token);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private void OnInstanceDiscovered(ServiceInstanceDiscoveryEventArgs args)
    {
        string instance = args.ServiceInstanceName.ToString().TrimEnd('.');
        var addresses = new List<Multiaddress>();
        string? peerName = null;

        foreach (TXTRecord record in args.Message.Answers
                     .Concat(args.Message.AdditionalRecords)
                     .OfType<TXTRecord>())
        {
            if (!string.Equals(record.Name.ToString().TrimEnd('.'), instance, StringComparison.OrdinalIgnoreCase))
                continue;

            foreach (string text in record.Strings)
            {
                if (text.StartsWith("name=", StringComparison.Ordinal))
                {
                    string value = text["name=".Length..].Trim();
                    if (value.Length > 0) peerName = value;
                    continue;
                }

                if (!text.StartsWith("dnsaddr=", StringComparison.Ordinal)) continue;
                try
                {
                    Multiaddress address = Multiaddress.Decode(text["dnsaddr=".Length..]);
                    string? id = address.GetPeerId()?.ToString();
                    if (id is not null && id != _localPeerId) addresses.Add(address);
                }
                catch (Exception)
                {
                    // Malformed entry from another mDNS responder: ignore it.
                }
            }
        }

        if (addresses.Count == 0) return;

        if (peerName is not null)
        {
            string? peerId = addresses[0].GetPeerId()?.ToString();
            if (peerId is not null) PeerNameDiscovered?.Invoke(peerId, peerName);
        }

        _peerStore.Discover(addresses.ToArray(), isTrusted: false);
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

    public void Dispose()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;

        ServiceDiscovery? discovery = _discovery;
        _discovery = null;
        if (discovery is not null)
        {
            try { discovery.Unadvertise(); } catch (Exception) { /* closing anyway */ }
            discovery.Dispose();
        }

        _mdns?.Dispose();
        _mdns = null;
    }
}
