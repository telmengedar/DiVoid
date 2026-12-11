using System.Net;
using System.Net.Sockets;

namespace Backend.Services.Teams;

/// <summary>Qualifies file destinations and connects directly to the checked public DNS address.</summary>
public static class TeamsAttachmentNetwork {
    /// <summary>Whether a URI has the permitted HTTPS DNS authority shape.</summary>
    /// <param name="uri">The supplied destination.</param>
    /// <returns>Whether the URI has an eligible public-cloud authority shape.</returns>
    public static bool IsHttpsDns(Uri uri) => uri is { IsAbsoluteUri: true, Scheme: "https", Port: 443, HostNameType: UriHostNameType.Dns } &&
        string.IsNullOrEmpty(uri.UserInfo) && string.IsNullOrEmpty(uri.Fragment) && !uri.IsLoopback;

    /// <summary>Whether a host is strictly beneath the given DNS suffix.</summary>
    /// <param name="host">The destination DNS host.</param>
    /// <param name="suffix">The qualified storage namespace.</param>
    /// <returns>Whether the host is strictly beneath the namespace.</returns>
    public static bool UnderHost(string host, string suffix) => host.EndsWith("." + suffix, StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether a URI remains within the signed service base, resolving dot segments first.</summary>
    /// <param name="uri">The supplied destination.</param>
    /// <param name="service">The authenticated service base.</param>
    /// <returns>Whether the destination remains under the service origin and base path.</returns>
    public static bool UnderService(Uri uri, Uri service) => IsHttpsDns(uri) && IsHttpsDns(service) &&
        uri.IdnHost.Equals(service.IdnHost, StringComparison.OrdinalIgnoreCase) &&
        uri.AbsolutePath.StartsWith(service.AbsolutePath.TrimEnd('/') + "/", StringComparison.Ordinal);

    /// <summary>Whether an IP address is globally routable for this public-cloud byte path.</summary>
    /// <param name="address">The resolved destination address.</param>
    /// <returns>Whether the address is eligible for the public-cloud connection.</returns>
    public static bool IsPublic(IPAddress address) {
        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();
        byte[] bytes = address.GetAddressBytes();
        if (address.AddressFamily == AddressFamily.InterNetwork)
            return bytes[0] != 0 && bytes[0] != 10 && bytes[0] != 127 && bytes[0] < 224 &&
                !(bytes[0] == 169 && bytes[1] == 254) && !(bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31) &&
                !(bytes[0] == 192 && (bytes[1] == 168 || bytes[1] == 0 || bytes[1] == 2)) &&
                !(bytes[0] == 100 && bytes[1] >= 64 && bytes[1] <= 127) &&
                !(bytes[0] == 198 && (bytes[1] == 18 || bytes[1] == 19 || bytes[1] == 51)) && !(bytes[0] == 203 && bytes[1] == 0 && bytes[2] == 113);
        return address.AddressFamily == AddressFamily.InterNetworkV6 && (bytes[0] & 0xe0) == 0x20 &&
            !(bytes[0] == 0x20 && bytes[1] == 0x01 && bytes[2] < 2) &&
            !(bytes[0] == 0x20 && bytes[1] == 0x02) &&
            !(bytes[0] == 0x20 && bytes[1] == 0x01 && bytes[2] == 0x0d && bytes[3] == 0xb8);
    }

    /// <summary>Creates a credential-free, nonredirecting handler with DNS pinning and ordinary TLS validation.</summary>
    /// <returns>The qualified socket handler.</returns>
    public static SocketsHttpHandler CreateHandler() => new() {
        AllowAutoRedirect = false, UseCookies = false, UseProxy = false,
        AutomaticDecompression = DecompressionMethods.None, ConnectTimeout = TimeSpan.FromSeconds(15),
        ConnectCallback = ConnectAsync
    };

    static async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken ct) {
        if (context.DnsEndPoint.Port != 443 || IPAddress.TryParse(context.DnsEndPoint.Host, out _))
            throw new HttpRequestException("unqualified-host");
        IPAddress[] addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, ct);
        if (addresses.Length == 0 || addresses.Any(address => !IsPublic(address)))
            throw new HttpRequestException("unqualified-host");
        Socket socket = new(addresses[0].AddressFamily, SocketType.Stream, ProtocolType.Tcp);
        try {
            await socket.ConnectAsync(new IPEndPoint(addresses[0], 443), ct);
            return new NetworkStream(socket, ownsSocket: true);
        } catch {
            socket.Dispose();
            throw;
        }
    }
}
