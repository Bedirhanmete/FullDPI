using FullDPI.Models;
using FullDPI.Services;
using System.Net;
using System.Net.Sockets;
using System.Buffers.Binary;

var passed = 0;
try {
void Check(bool condition, string name)
{
    if (!condition) throw new Exception("FAIL: " + name);
    Console.WriteLine("PASS: " + name); passed++;
}
void Reject(Action action, string name)
{
    try { action(); } catch (ArgumentException) { Check(true, name); return; }
    throw new Exception("FAIL: " + name);
}
Check(DomainPolicy.Normalize(" *.DISCORD.COM. ") == "discord.com", "Canonical hostname");
Check(DomainPolicy.Normalize("örnek.com").StartsWith("xn--"), "IDN encoding");
foreach (var input in new[] { "", "https://discord.com", "x.com:443", "a..com", "-a.com", "a-.com", "a.com/path", "127.0.0.1", "a.com\n--allow-no-sni", "a_b.com" })
    Reject(() => DomainPolicy.Normalize(input), "Reject invalid hostname: " + input);
Check(DomainPolicy.Effective(["discord.com", "cdn.discord.com", "roblox.com"], ["discord.com"]).SequenceEqual(["roblox.com"]), "Exclude domain and descendants");
Check(DomainPolicy.Effective(["discord.com"], ["bank.discord.com"]).Length == 0, "Excluded descendant disables ancestor target");
Check(DomainPolicy.Effective(["notdiscord.com", "discord.com.evil"], ["discord.com"]).Length == 2, "Suffix boundary avoids false matches");
Check(DomainPolicy.Effective(["DISCORD.com", "discord.com", "cdn.discord.com"], []).SequenceEqual(["discord.com"]), "Deduplicate and collapse covered children");
Check(DomainPolicy.Effective(["test.bank", "a.gov.tr", "example.com"], new Settings().Exclusions).SequenceEqual(["example.com"]), "Default public and bank suffix exclusions");
Check(new Settings { Provider = "Özel", CustomDns = "1.1.1.1,2606:4700:4700::1111" }.DnsServers().Length == 2, "Custom IPv4 and IPv6");
Reject(() => new Settings { Provider = "Özel", CustomDns = "1.1.1.1; Write-Host bad" }.DnsServers(), "Reject custom DNS injection");
Reject(() => new Settings { Provider = "Özel", CustomDns = "127.0.0.1" }.DnsServers(), "Reject resolver loop");
Check(DiscordUpdateRequest.ClientVersion("client_version=12&x=1\nclient_version=97793\"") == "97793", "Use latest updater version without installation ID");
Check(DiscordUpdateRequest.ClientVersion("client_version=bad&install_id=secret") == "0", "Reject non-numeric updater version");
Check(DiscordUpdateRequest.ClientVersion("client_version=1234567890123&") == "0", "Bound updater version input");
using (var manifest = System.Text.Json.JsonDocument.Parse("{\"full\":{},\"modules\":{},\"required_modules\":[],\"metadata_version\":1}"))
{ DiscordManifest.Validate(manifest.RootElement); Check(true, "Recognize Discord update manifest schema"); }
foreach (var json in new[] { "{\"error\":\"blocked\"}", "{\"full\":{},\"modules\":[],\"required_modules\":[],\"metadata_version\":1}" })
{
    using var manifest = System.Text.Json.JsonDocument.Parse(json);
    try { DiscordManifest.Validate(manifest.RootElement); throw new Exception("FAIL: Invalid manifest accepted"); }
    catch (InvalidDataException) { Check(true, "Reject success-status response with invalid manifest"); }
}
Check(EngineProfiles.Candidates("Auto").SequenceEqual(["SniAutoTtl", "SniFragment", "Fragment", "AutoTtl", "SniCombined", "WrongSequence", "Checksum", "AutoTtlCombined"]), "Auto candidate order starts with verified SniAutoTtl");
foreach (var profile in EngineProfiles.Candidates("Auto"))
{
    var options = EngineProfiles.Arguments(profile, 5, "C:\\A B\\list.txt");
    Check(options[^1] == "C:\\A B\\list.txt" && options[^2] == "--blacklist", "Preserve selective blacklist: " + profile);
    var cutoff = Array.IndexOf(options, "--max-payload");
    Check(cutoff >= 0 && options[cutoff + 1] == "1200" && !options.Contains("--set-ttl"), "Bulk-data bypass with pinned TLS-safe engine: " + profile);
    Check(!options.Contains("-p") && !options.Contains("-q") && !options.Contains("--allow-no-sni") && !options.Contains("--dns-addr"), "No global packet changes: " + profile);
}
byte[] Query(string name)
{
    var bytes = new List<byte> { 0x12, 0x34, 1, 0, 0, 1, 0, 0, 0, 0, 0, 0 };
    foreach (var label in name.Split('.')) { bytes.Add((byte)label.Length); bytes.AddRange(System.Text.Encoding.ASCII.GetBytes(label)); }
    bytes.AddRange([0, 0, 1, 0, 1]); return bytes.ToArray();
}
var question = Query("updates.discord.com");
byte[] Positive(byte[] q, uint ttl = 30)
{
    var response = q.Concat(new byte[] { 0xC0, 0x0C, 0, 1, 0, 1, 0, 0, 0, 0, 0, 4, 1, 1, 1, 1 }).ToArray();
    response[2] = 0x81; response[3] = 0x80; response[7] = 1;
    BinaryPrimitives.WriteUInt32BigEndian(response.AsSpan(q.Length + 6), ttl);
    return response;
}
var clock = new ManualClock();
var responseCache = new DnsResponseCache(2, clock);
var positive = Positive(question);
responseCache.Store(question, positive);
positive[^1] = 99;
var newId = (byte[])question.Clone(); newId[0] = 0xAB; newId[1] = 0xCD;
clock.Advance(TimeSpan.FromSeconds(10));
Check(responseCache.TryGet(newId, out var cached) && cached[0] == 0xAB && cached[1] == 0xCD && cached[^1] == 1, "DNS cache isolates memory and rewrites transaction ID");
Check(BinaryPrimitives.ReadUInt32BigEndian(cached.AsSpan(question.Length + 6)) == 20, "Cached DNS TTL ages correctly");
clock.Advance(TimeSpan.FromSeconds(21));
Check(!responseCache.TryGet(question, out _), "Expired DNS is never served");
responseCache.Store(question, Positive(question, 0));
Check(!responseCache.TryGet(question, out _), "Zero-TTL records are not cached");
var negative = Positive(question); negative[3] = 0x83;
responseCache.Store(question, negative);
Check(!responseCache.TryGet(question, out _), "Negative DNS responses are not cached");
var cut = Positive(question); cut[2] |= 2;
responseCache.Store(question, cut);
Check(!responseCache.TryGet(question, out _), "Truncated DNS responses are not cached");
foreach (var host in new[] { "a.discord.com", "b.discord.com", "c.discord.com" }) { var q = Query(host); responseCache.Store(q, Positive(q)); }
Check(!responseCache.TryGet(Query("a.discord.com"), out _) && responseCache.TryGet(Query("c.discord.com"), out _), "DNS cache has bounded capacity");
Check(DnsWire.UdpPayloadLimit(question) == 512, "Non-EDNS client retains standard limit");
var edns = question.Concat(new byte[] { 0, 0, 41, 4, 0xD0, 0, 0, 0, 0, 0, 0 }).ToArray(); edns[11] = 1;
Check(DnsWire.UdpPayloadLimit(edns) == 1232, "EDNS payload size is honored");
edns[^8] = 0x20; edns[^7] = 0;
Check(DnsWire.UdpPayloadLimit(edns) == 4096, "Loopback EDNS response size is bounded");
Check(DnsWire.UdpPayloadLimit(edns[..^1]) == 512, "Malformed EDNS safely falls back");
var frame = DnsWire.Frame(question);
Check(BinaryPrimitives.ReadUInt16BigEndian(frame) == question.Length && frame.AsSpan(2).SequenceEqual(question), "TCP DNS prefix and payload share one frame");
var historyRoot = Path.Combine(Path.GetTempPath(), "FullDPI-profile-test-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(historyRoot);
try {
    var history = new EngineProfileHistory(Path.Combine(historyRoot, "history.json"), clock);
    history.Save("network-a", "SniFragment");
    Check(history.Find("network-a") == "SniFragment" && history.Find("network-b") == null, "Verified profile cache is network specific");
    history.Save("network-a", "Auto");
    Check(history.Find("network-a") == "SniFragment", "Automatic pseudo-profile cannot replace verified profile");
    clock.Advance(TimeSpan.FromDays(6));
    Check(history.Find("network-a") == "SniFragment", "Verified profile cache stays valid for 7 days");
    clock.Advance(TimeSpan.FromDays(2));
    Check(history.Find("network-a") == null, "Verified profile cache expires after 7 days");
} finally { File.Delete(Path.Combine(historyRoot, "history.json")); Directory.Delete(historyRoot); }
Check(DnsWire.Question(question, out var end) == "updates.discord.com" && end == question.Length, "DNS question parser");
var answer = (byte[])question.Clone(); answer[2] = 0x81; answer[3] = 0x80;
Check(DnsWire.ValidateResponse(question, answer)[0] == 0x12, "DNS response question and ID matching");
var mismatch = Query("blocked.example.com"); mismatch[2] = 0x81;
try { DnsWire.ValidateResponse(question, mismatch); throw new Exception("FAIL: DNS question mismatch"); }
catch (InvalidDataException) { Check(true, "Reject mismatched upstream answer"); }
foreach (var malformed in new[] { Array.Empty<byte>(), new byte[5], new byte[12], question[..^1], new byte[4097] })
    Check(DnsWire.Error(malformed, 1).Length >= 12, "Malformed queries yield safe DNS error");
await using (var proxy = new SelectiveDnsProxy(["discord.com"], "Cloudflare", ["1.1.1.1", "1.0.0.1"], 0))
{
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
    using var udp = new UdpClient(); udp.Connect(IPAddress.Loopback, proxy.Port);
    await udp.SendAsync(Query("turkiye.gov.tr"), timeout.Token);
    var denied = (await udp.ReceiveAsync(timeout.Token)).Buffer;
    Check((denied[3] & 15) == 5, "Loopback UDP rejects non-target without upstream forwarding");
    foreach (var type in new ushort[] { 64, 65 })
    {
        var https = Query("discord.com"); BinaryPrimitives.WriteUInt16BigEndian(https.AsSpan(https.Length - 4), type);
        await udp.SendAsync(https, timeout.Token);
        var filtered = (await udp.ReceiveAsync(timeout.Token)).Buffer;
        Check((filtered[3] & 15) == 0 && BinaryPrimitives.ReadUInt16BigEndian(filtered.AsSpan(6)) == 0, "Target HTTPS/SVCB discovery suppression: " + type);
    }
    using var tcp = new TcpClient(); await tcp.ConnectAsync(IPAddress.Loopback, proxy.Port, timeout.Token);
    var excluded = Query("notdiscord.com"); var prefix = new byte[2];
    BinaryPrimitives.WriteUInt16BigEndian(prefix, (ushort)excluded.Length);
    await tcp.GetStream().WriteAsync(prefix, timeout.Token); await tcp.GetStream().WriteAsync(excluded, timeout.Token);
    await tcp.GetStream().ReadExactlyAsync(prefix, timeout.Token);
    var response = new byte[BinaryPrimitives.ReadUInt16BigEndian(prefix)];
    await tcp.GetStream().ReadExactlyAsync(response, timeout.Token);
    Check((response[3] & 15) == 5, "Loopback TCP rejects non-target");
    await tcp.GetStream().WriteAsync(DnsWire.Frame(excluded), timeout.Token);
    await tcp.GetStream().ReadExactlyAsync(prefix, timeout.Token);
    var second = new byte[BinaryPrimitives.ReadUInt16BigEndian(prefix)]; await tcp.GetStream().ReadExactlyAsync(second, timeout.Token);
    Check((second[3] & 15) == 5, "TCP DNS connection handles multiple queries");
    for (var i = 0; i < 8; i++)
    {
        using var transient = new UdpClient();
        transient.Connect(IPAddress.Loopback, proxy.Port);
        await transient.SendAsync(Query("turkiye.gov.tr"), timeout.Token);
    }
    await Task.Delay(50, timeout.Token);
    await udp.SendAsync(Query("turkiye.gov.tr"), timeout.Token);
    var afterReset = (await udp.ReceiveAsync(timeout.Token)).Buffer;
    Check((afterReset[3] & 15) == 5 && proxy.IsHealthy, "UDP DNS listener survives closed client sockets (WSAECONNRESET)");
    Check(proxy.IsHealthy, "Both DNS listeners remain healthy");
}
if (args.Contains("--network"))
{
    foreach (var provider in new[] { "Cloudflare", "Google", "Quad9" })
    {
        var settings = new Settings { Provider = provider };
        await using var proxy = new SelectiveDnsProxy(Settings.DiscordDomains, provider, settings.DnsServers(), 0);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var udp = new UdpClient(); udp.Connect(IPAddress.Loopback, proxy.Port);
        foreach (var host in new[] { "discord.com", "updates.discord.com", "dl.discordapp.net" })
        {
            await udp.SendAsync(Query(host), timeout.Token);
            var response = (await udp.ReceiveAsync(timeout.Token)).Buffer;
            Check((response[3] & 15) == 0 && BinaryPrimitives.ReadUInt16BigEndian(response.AsSpan(6)) > 0, provider + " live DoH: " + host);
        }
        var sent = proxy.ForwardedQueries;
        var repeat = Query("discord.com"); repeat[0] = 0x77;
        await udp.SendAsync(repeat, timeout.Token);
        var reused = (await udp.ReceiveAsync(timeout.Token)).Buffer;
        Check(reused[0] == 0x77 && (reused[3] & 15) == 0 && proxy.ForwardedQueries == sent && proxy.CacheHits > 0, provider + " live cached DNS avoids another upstream request");
    }
}
if (OperatingSystem.IsWindows())
{
    using var child = new System.Diagnostics.Process { StartInfo = new System.Diagnostics.ProcessStartInfo(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe")) {
            UseShellExecute = false, CreateNoWindow = true
    }};
    foreach (var arg in new[] { "-NoProfile", "-NonInteractive", "-Command", "Start-Sleep -Seconds 60" }) child.StartInfo.ArgumentList.Add(arg);
    try
    {
        using (var job = new FullDPI.Services.NativeJob())
        {
            child.Start(); job.Assign(child);
            Check(!child.WaitForExit(300), "Job keeps child alive while handle is open");
        }
        Check(child.WaitForExit(5000), "Job kills child when handle closes");
    }
    finally { try { if (!child.HasExited) child.Kill(true); } catch (InvalidOperationException) { } }
}
PacketTests.Run(Check);
Console.WriteLine($"{passed} policy checks passed.");
}
catch (Exception ex) { Console.Error.WriteLine(ex.ToString()); Environment.ExitCode = 1; }
