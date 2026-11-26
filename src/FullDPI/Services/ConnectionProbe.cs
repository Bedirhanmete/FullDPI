using System.Net;
using System.Net.Http;
using System.Net.WebSockets;
using System.Text.Json;
using System.Text.Json.Serialization;
using FullDPI.Models;

namespace FullDPI.Services;

internal sealed class ConnectionReport
{
    public string Phase { get; set; } = "idle";
    public string Profile { get; set; } = "";
    public bool ApiVerified { get; set; }
    public bool GatewayVerified { get; set; }
    public bool UpdateTlsVerified { get; set; }
    public bool Http2Verified { get; set; }
    public bool UpdateManifestVerified { get; set; }
    public string[] ManifestSections { get; set; } = [];
    public string Detail { get; set; } = "Bağlantı testi henüz yapılmadı.";
    public DateTimeOffset CheckedAt { get; set; } = DateTimeOffset.Now;
    public bool Verified => ApiVerified && GatewayVerified && UpdateTlsVerified && Http2Verified && UpdateManifestVerified;
    // Minimum for real Discord use: HTTP/2 API plus Gateway. Manifest/update host failures do not disqualify a profile.
    public bool Usable => ApiVerified && GatewayVerified && Http2Verified;
    [JsonIgnore] public bool TimedOut { get; set; }

    public static string ReportPath => Path.Combine(SystemPolicy.Root, "connection.json");
    public void Save()
    {
        CheckedAt = DateTimeOffset.Now;
        try {
            File.WriteAllText(ReportPath + ".tmp", JsonSerializer.Serialize(this));
            File.Move(ReportPath + ".tmp", ReportPath, true);
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { SystemPolicy.Log("Durum kaydı: " + ex.Message); }
    }
    public static ConnectionReport Read()
    {
        try {
            using var file = new FileStream(ReportPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return JsonSerializer.Deserialize<ConnectionReport>(file) ?? new();
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return new(); }
    }
}

internal static class ConnectionProbe
{
    private static readonly IPAddress PoisonedAddress = IPAddress.Parse("195.175.254.2");

    // Fast pass used during profile selection: DNS, HTTP/2 API and Gateway Hello only, ~4s budget.
    public static async Task<ConnectionReport> QuickAsync(string profile, CancellationToken token)
    {
        var report = new ConnectionReport { Phase = "testing", Profile = profile };
        var stage = "DNS";
        try
        {
            using var budget = CancellationTokenSource.CreateLinkedTokenSource(token); budget.CancelAfter(TimeSpan.FromSeconds(4));
            await ResolveAsync(budget.Token);
            stage = "HTTPS / Discord API";
            using var http = CreateClient(TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(3));
            var gateway = await GatewayInfoAsync(http, report, budget.Token);
            stage = "Gateway / WebSocket";
            await HelloAsync(gateway, budget.Token);
            report.GatewayVerified = true;
            report.Detail = "Hızlı test: DNS, HTTP/2 API ve Gateway erişilebilir.";
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { report.TimedOut = true; report.Detail = $"{stage}: zaman aşımı."; }
        catch (Exception ex) when (IsProbeFailure(ex)) { report.Detail = $"{stage}: {Describe(ex)}"; }
        token.ThrowIfCancellationRequested();
        return report;
    }

    // Full report with every check. Partial failures are reported in Detail, not thrown.
    public static async Task<ConnectionReport> DiscordAsync(string profile, string[] domains, CancellationToken token)
    {
        var report = new ConnectionReport { Phase = "testing", Profile = profile };
        if (!domains.Any(d => DomainPolicy.IsWithin("discord.com", d)))
        { report.Detail = "Discord hedef listesinde değil. Discord erişim testi yapılmadı."; return report; }
        var stage = "DNS";
        try
        {
            using var budget = CancellationTokenSource.CreateLinkedTokenSource(token); budget.CancelAfter(TimeSpan.FromSeconds(15));
            await ResolveAsync(budget.Token);
            stage = "HTTPS / Discord API";
            using var http = CreateClient(TimeSpan.FromSeconds(6), TimeSpan.FromSeconds(4));
            var gateway = await GatewayInfoAsync(http, report, budget.Token);
            stage = "Güncelleme manifesti (HTTP/2)";
            await ManifestAsync(http, report, budget.Token);
            stage = "Güncelleme sunucusu / TLS";
            if (!domains.Any(d => DomainPolicy.IsWithin("updates.discord.com", d)) || !domains.Any(d => DomainPolicy.IsWithin("dl.discordapp.net", d)))
            { report.Detail = "Discord API erişilebilir. Güncelleme alan adları hedef dışında veya istisnada."; return report; }
            await UpdateTlsAsync(http, budget.Token);
            report.UpdateTlsVerified = true;
            if (!domains.Any(d => DomainPolicy.IsWithin(gateway.Host, d)))
            { report.Detail = "Discord API erişilebilir. Gateway alan adı hedef dışında/istisnada; WebSocket testi yapılmadı."; return report; }
            stage = "Gateway / WebSocket";
            await HelloAsync(gateway, budget.Token);
            report.GatewayVerified = true;
            report.Detail = "Discord HTTP/2 API, gerçek güncelleme manifesti ve Gateway doğrulandı. Güncellemenin kurulumu ve ses/UDP ayrı kontrol edilir.";
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { report.Detail = $"{stage}: zaman aşımı. Başka bir DPI profili veya DNS sağlayıcısı deneyin."; }
        catch (Exception ex) when (IsProbeFailure(ex)) { report.Detail = $"{stage}: {Describe(ex)}"; }
        token.ThrowIfCancellationRequested();
        return report;
    }

    private static bool IsProbeFailure(Exception ex) => ex is HttpRequestException or IOException or System.Net.Sockets.SocketException
        or WebSocketException or JsonException or InvalidDataException;

    private static HttpClient CreateClient(TimeSpan timeout, TimeSpan connectTimeout) =>
        new(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false, ConnectTimeout = connectTimeout }, disposeHandler: true)
        { Timeout = timeout, MaxResponseContentBufferSize = 4 * 1024 * 1024 };

    [System.Runtime.InteropServices.DllImport("dnsapi.dll")]
    private static extern bool DnsFlushResolverCache();

    private static string Describe(Exception ex) =>
        ex.InnerException == null ? ex.Message : ex.Message + " → " + ex.GetBaseException().Message;

    private static async Task ResolveAsync(CancellationToken token)
    {
        // NRPT rules can take a moment to apply and Windows may still hold the ISP's poisoned answer.
        for (var attempt = 0; ; attempt++)
        {
            var addresses = await Dns.GetHostAddressesAsync("discord.com", token);
            SystemPolicy.Log("discord.com DNS: " + string.Join(", ", addresses.Select(a => a.ToString())));
            var poisoned = addresses.Length == 0 || addresses.Any(IPAddress.IsLoopback) || addresses.Any(a => a.Equals(PoisonedAddress));
            if (!poisoned) return;
            if (attempt >= 3)
            {
                if (addresses.Any(a => a.Equals(PoisonedAddress))) throw new IOException("DNS yanıtı Discord'u 195.175.254.2 adresine yönlendiriyor (DNS zehirlenmesi). NRPT kuralı uygulanmadı.");
                throw new IOException("Discord için kullanılabilir IP adresi alınamadı.");
            }
            try { DnsFlushResolverCache(); } catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { }
            await Task.Delay(500, token);
        }
    }

    private static async Task<Uri> GatewayInfoAsync(HttpClient http, ConnectionReport report, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://discord.com/api/v10/gateway") {
            Version = HttpVersion.Version20, VersionPolicy = HttpVersionPolicy.RequestVersionOrLower
        };
        using var response = await http.SendAsync(request, token);
        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(token));
        if (!json.RootElement.TryGetProperty("url", out var url) || !Uri.TryCreate(url.GetString(), UriKind.Absolute, out var gateway)
            || gateway.Scheme != "wss" || !DomainPolicy.IsWithin(gateway.Host, "discord.gg"))
            throw new IOException("Discord API beklenen gateway yanıtını vermedi.");
        report.ApiVerified = true;
        report.Http2Verified = response.Version.Major == 2;
        if (!report.Http2Verified) throw new IOException("HTTP/2 doğrulanamadı; yalnızca HTTP/1.1 erişimi masaüstü güncelleyicisi için yeterli değil.");
        return gateway;
    }

    private static async Task ManifestAsync(HttpClient http, ConnectionReport report, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, DiscordUpdateRequest.ManifestUri()) {
            Version = HttpVersion.Version20, VersionPolicy = HttpVersionPolicy.RequestVersionOrLower
        };
        using var response = await http.SendAsync(request, token);
        response.EnsureSuccessStatusCode();
        using var manifest = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(token));
        DiscordManifest.Validate(manifest.RootElement);
        report.ManifestSections = manifest.RootElement.EnumerateObject().Select(p => p.Name).ToArray();
        report.UpdateManifestVerified = true;
    }

    private static async Task UpdateTlsAsync(HttpClient http, CancellationToken token)
    {
        // Root URLs may legitimately return 403/404; only authenticated TLS reachability is claimed here.
        foreach (var updateUri in new[] { "https://updates.discord.com/", "https://dl.discordapp.net/" })
        {
            using var update = new HttpRequestMessage(HttpMethod.Get, updateUri) { Version = HttpVersion.Version11, VersionPolicy = HttpVersionPolicy.RequestVersionExact };
            using var response = await http.SendAsync(update, HttpCompletionOption.ResponseHeadersRead, token);
            if ((int)response.StatusCode >= 500) throw new IOException("Güncelleme sunucusu geçici hata döndürdü: " + (int)response.StatusCode);
        }
    }

    private static async Task HelloAsync(Uri gateway, CancellationToken token)
    {
        using var socket = new ClientWebSocket(); socket.Options.Proxy = null;
        await socket.ConnectAsync(new UriBuilder(gateway) { Query = "v=10&encoding=json" }.Uri, token);
        var buffer = new byte[16384]; var offset = 0;
        while (true)
        {
            var received = await socket.ReceiveAsync(buffer.AsMemory(offset), token);
            if (received.MessageType != WebSocketMessageType.Text) throw new IOException("Gateway beklenen karşılama mesajını göndermedi.");
            offset += received.Count;
            if (received.EndOfMessage) break;
            if (offset == buffer.Length) throw new IOException("Gateway yanıtı çok büyük.");
        }
        using var hello = JsonDocument.Parse(buffer.AsMemory(0, offset));
        if (!hello.RootElement.TryGetProperty("op", out var opcode) || opcode.ValueKind != JsonValueKind.Number || opcode.GetInt32() != 10) throw new IOException("Gateway Hello doğrulanamadı.");
    }
}
