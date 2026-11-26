using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Buffers.Binary;
using FullDPI.Models;

namespace FullDPI.Services;

internal sealed class SelectiveDnsProxy : IAsyncDisposable
{
    private readonly string[] domains;
    private readonly string[] servers;
    private readonly Uri? endpoint;
    private readonly HttpClient? http;
    private readonly bool filterHttpsRecords;
    private readonly DnsResponseCache cache = new();
    private long forwardedQueries, cacheHits;
    internal long ForwardedQueries => Interlocked.Read(ref forwardedQueries);
    internal long CacheHits => Interlocked.Read(ref cacheHits);
    private readonly UdpClient udp;
    private readonly TcpListener tcp;
    private readonly CancellationTokenSource lifetime = new();
    private readonly SemaphoreSlim slots = new(32);
    private readonly List<Task> requests = [];
    private readonly Task udpLoop, tcpLoop;
    public bool IsHealthy => !udpLoop.IsCompleted && !tcpLoop.IsCompleted;
    public int Port => ((IPEndPoint)udp.Client.LocalEndPoint!).Port;

    public SelectiveDnsProxy(string[] targets, string provider, string[] addresses, int port = 53, bool filterHttpsRecords = true)
    {
        this.filterHttpsRecords = filterHttpsRecords;
        domains = targets; servers = addresses;
        endpoint = provider switch {
            "Cloudflare" => new Uri("https://cloudflare-dns.com/dns-query"),
            "Google" => new Uri("https://dns.google/dns-query"),
            "Quad9" => new Uri("https://dns.quad9.net/dns-query"),
            "Özel" => null,
            _ => throw new ArgumentException("Geçersiz DNS sağlayıcısı.")
        };
        if (endpoint != null)
        {
            var next = 0;
            var handler = new SocketsHttpHandler {
                UseProxy = false, AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(3),
                PooledConnectionLifetime = TimeSpan.FromMinutes(3), MaxConnectionsPerServer = 8,
                ConnectCallback = async (_, token) => {
                    // Connect to known provider IPs while retaining the HTTPS hostname for certificate validation/SNI.
                    Exception? last = null;
                    var start = (uint)Interlocked.Increment(ref next);
                    for (var i = 0; i < servers.Length; i++)
                    {
                        var ip = IPAddress.Parse(servers[(int)((start + i) % servers.Length)]);
                        var socket = new Socket(ip.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                        try {
                            using var attempt = CancellationTokenSource.CreateLinkedTokenSource(token);
                            attempt.CancelAfter(TimeSpan.FromSeconds(3));
                            await socket.ConnectAsync(new IPEndPoint(ip, 443), attempt.Token);
                            return new NetworkStream(socket, ownsSocket: true);
                        } catch (Exception ex) { socket.Dispose(); last = ex; token.ThrowIfCancellationRequested(); }
                    }
                    throw new HttpRequestException("Şifreli DNS sunucusuna ulaşılamadı.", last);
                }
            };
            http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(9), MaxResponseContentBufferSize = 65535 };
        }
        udp = new UdpClient(AddressFamily.InterNetwork);
        tcp = new TcpListener(IPAddress.Loopback, port);
        try
        {
            if (OperatingSystem.IsWindows())
            {
                // Prevent ICMP Port Unreachable from a closed local client socket from throwing WSAECONNRESET (10054) on subsequent ReceiveAsync calls.
                const int SioUdpConnReset = -1744830452;
                udp.Client.IOControl((IOControlCode)SioUdpConnReset, [0, 0, 0, 0], null);
            }
            udp.ExclusiveAddressUse = true;
            udp.Client.Bind(new IPEndPoint(IPAddress.Loopback, port));
            if (port == 0) tcp = new TcpListener(IPAddress.Loopback, Port);
            tcp.Server.ExclusiveAddressUse = true; tcp.Start(32);
        }
        catch { udp.Dispose(); tcp.Stop(); http?.Dispose(); throw new IOException($"Yerel DNS portu ({port}) kullanılamıyor. Başka bir DNS sunucusu çalışıyor olabilir."); }
        udpLoop = ListenUdpAsync(lifetime.Token); tcpLoop = ListenTcpAsync(lifetime.Token);
    }

    private void Track(Task task)
    {
        lock (requests) { requests.RemoveAll(t => t.IsCompleted); requests.Add(task); }
    }
    private async Task ListenUdpAsync(CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                await slots.WaitAsync(token);
                UdpReceiveResult request;
                try { request = await udp.ReceiveAsync(token); }
                catch (SocketException ex) when (!token.IsCancellationRequested)
                {
                    slots.Release();
                    SystemPolicy.Log("DNS UDP geçici soket uyarısı: " + ex.Message);
                    continue;
                }
                catch { slots.Release(); throw; }
                Track(HandleUdpAsync(request, token));
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException)
        { if (!token.IsCancellationRequested) SystemPolicy.Log("DNS UDP dinleyicisi: " + ex.Message); }
    }
    private async Task HandleUdpAsync(UdpReceiveResult request, CancellationToken token)
    {
        try {
            var response = await ResolveAsync(request.Buffer, token);
            // Respect the loopback client's EDNS limit; retain TCP fallback when needed.
            if (response.Length > DnsWire.UdpPayloadLimit(request.Buffer)) response = DnsWire.Error(request.Buffer, 0, true);
            await udp.SendAsync(response, request.RemoteEndPoint, token);
        } catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException) { }
        finally { slots.Release(); }
    }
    private async Task ListenTcpAsync(CancellationToken token)
    {
        try {
            while (!token.IsCancellationRequested) {
                await slots.WaitAsync(token);
                TcpClient client;
                try { client = await tcp.AcceptTcpClientAsync(token); }
                catch (SocketException ex) when (!token.IsCancellationRequested)
                {
                    slots.Release();
                    SystemPolicy.Log("DNS TCP geçici soket uyarısı: " + ex.Message);
                    continue;
                }
                catch { slots.Release(); throw; }
                Track(HandleTcpAsync(client, token));
            }
        } catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException)
        { if (!token.IsCancellationRequested) SystemPolicy.Log("DNS TCP dinleyicisi: " + ex.Message); }
    }
    private async Task HandleTcpAsync(TcpClient client, CancellationToken token)
    {
        using (client)
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            try {
                client.NoDelay = true;
                var stream = client.GetStream(); var prefix = new byte[2];
                for (var count = 0; count < 64; count++)
                {
                    var first = await stream.ReadAsync(prefix.AsMemory(0, 1), timeout.Token);
                    if (first == 0) break;
                    await stream.ReadExactlyAsync(prefix.AsMemory(1, 1), timeout.Token);
                    var length = BinaryPrimitives.ReadUInt16BigEndian(prefix);
                    if (length is < 12 or > 4096) return;
                    var query = new byte[length]; await stream.ReadExactlyAsync(query, timeout.Token);
                    var response = await ResolveAsync(query, timeout.Token);
                    await stream.WriteAsync(DnsWire.Frame(response), timeout.Token);
                }
            } catch (Exception ex) when (ex is IOException or OperationCanceledException or SocketException) { }
            finally { slots.Release(); }
        }
    }
    private async Task<byte[]> ResolveAsync(byte[] query, CancellationToken token)
    {
        try {
            var name = DnsWire.Question(query, out var questionEnd);
            if (!domains.Any(d => DomainPolicy.IsWithin(name, d))) return DnsWire.Error(query, 5);
            var questionType = BinaryPrimitives.ReadUInt16BigEndian(query.AsSpan(questionEnd - 4));
            // Host/SNI-based DPI cannot select encrypted SNI. Suppress only target
            // HTTPS/SVCB discovery records; leave A/AAAA and all exclusions intact.
            if (filterHttpsRecords && questionType is 64 or 65) return DnsWire.Error(query, 0);
            if (cache.TryGet(query, out var cached)) { Interlocked.Increment(ref cacheHits); return cached; }
            Interlocked.Increment(ref forwardedQueries);
            if (http != null)
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, endpoint) {
                    Content = new ByteArrayContent(query), Version = HttpVersion.Version20,
                    VersionPolicy = HttpVersionPolicy.RequestVersionOrLower
                };
                request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/dns-message");
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/dns-message"));
                using var response = await http.SendAsync(request, token);
                response.EnsureSuccessStatusCode();
                if (response.Content.Headers.ContentType?.MediaType != "application/dns-message") throw new InvalidDataException("DoH içerik türü geçersiz.");
                var answer = DnsWire.ValidateResponse(query, await response.Content.ReadAsByteArrayAsync(token));
                cache.Store(query, answer);
                return answer;
            }
            foreach (var server in servers)
            {
                using var attempt = CancellationTokenSource.CreateLinkedTokenSource(token); attempt.CancelAfter(TimeSpan.FromSeconds(3));
                try {
                    var ip = IPAddress.Parse(server);
                    using var upstream = new UdpClient(ip.AddressFamily); upstream.Connect(ip, 53);
                    await upstream.SendAsync(query, attempt.Token);
                    var result = (await upstream.ReceiveAsync(attempt.Token)).Buffer;
                    if (result.Length >= 12 && (result[2] & 2) != 0)
                    {
                        using var connection = new TcpClient(ip.AddressFamily) { NoDelay = true }; await connection.ConnectAsync(ip, 53, attempt.Token);
                        var stream = connection.GetStream(); var prefix = new byte[2];
                        await stream.WriteAsync(DnsWire.Frame(query), attempt.Token);
                        await stream.ReadExactlyAsync(prefix, attempt.Token);
                        result = new byte[BinaryPrimitives.ReadUInt16BigEndian(prefix)]; await stream.ReadExactlyAsync(result, attempt.Token);
                    }
                    var answer = DnsWire.ValidateResponse(query, result);
                    cache.Store(query, answer);
                    return answer;
                } catch (Exception ex) when (ex is SocketException or IOException or OperationCanceledException) { token.ThrowIfCancellationRequested(); }
            }
            throw new IOException("Özel DNS sunucuları yanıt vermedi.");
        }
        catch (InvalidDataException) { return DnsWire.Error(query, 1); }
        catch (Exception ex)
        { if (!token.IsCancellationRequested) SystemPolicy.Log("DNS çözümleme: " + ex.Message + " " + ex.GetBaseException().Message); return DnsWire.Error(query, 2); }
    }
    public async ValueTask DisposeAsync()
    {
        lifetime.Cancel(); udp.Dispose(); tcp.Stop();
        await Task.WhenAll(udpLoop, tcpLoop);
        Task[] pending; lock (requests) pending = requests.ToArray();
        await Task.WhenAll(pending);
        SystemPolicy.Log($"DNS oturumu: {ForwardedQueries} dış sorgu, {CacheHits} önbellek isabeti.");
        http?.Dispose(); slots.Dispose(); lifetime.Dispose();
    }
}
