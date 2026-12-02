using System.Net;
using System.Text.Json;

namespace FullDPI.Models;

public sealed class Settings
{
    public List<string> Targets { get; set; } = [.. DiscordDomains, "roblox.com", "rbxcdn.com"];
    public List<string> Exclusions { get; set; } = ["turkiye.gov.tr", "edevlet.gov.tr", "gov.tr", "banka", "bank", "ziraatbank.com.tr", "isbank.com.tr", "garantibbva.com.tr", "akbank.com", "yapikredi.com.tr", "halkbank.com.tr", "vakifbank.com.tr"];
    public string Provider { get; set; } = "Cloudflare";
    public string CustomDns { get; set; } = "";
    public string Theme { get; set; } = "Dark";
    public bool StartWithWindows { get; set; }
    public bool MinimizeToTray { get; set; } = true;
    public bool ConnectOnStartup { get; set; } = true;
    public int Ttl { get; set; } = 5;
    public string Profile { get; set; } = "Auto";
    public bool BrowserCompatibility { get; set; } = true;
    public string Backend { get; set; } = "GoodbyeDPI";
    public Services.PacketSettings Packets { get; set; } = new();
    public int SchemaVersion { get; set; } = 2;

    public static string[] DiscordDomains => ["discord.com", "discordapp.com", "discordapp.net", "discord.gg", "discord.media", "discordcdn.com"];

    public string[] DnsServers() => Provider switch
    {
        "Cloudflare" => ["1.1.1.1", "1.0.0.1"],
        "Quad9" => ["9.9.9.9", "149.112.112.112"],
        "Google" => ["8.8.8.8", "8.8.4.4"],
        "Özel" => ParseCustom(CustomDns),
        _ => throw new ArgumentException("Geçersiz DNS sağlayıcısı.")
    };

    private static string[] ParseCustom(string value)
    {
        var servers = value.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries);
        if (servers.Length is < 1 or > 4 || servers.Any(s => !IPAddress.TryParse(s, out var ip) || IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any)))
            throw new ArgumentException("Bir ila dört geçerli DNS IP adresi girin (virgülle ayırın).");
        return servers;
    }
}

public static class SettingsStore
{
    public static string Root => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FullDPI");
    public static Settings Load()
    {
        Directory.CreateDirectory(Root);
        var path = Path.Combine(Root, "settings.json");
        if (!File.Exists(path)) return new();
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        var settings = JsonSerializer.Deserialize<Settings>(document) ?? throw new InvalidDataException("Ayar dosyası boş.");
        if (!document.RootElement.TryGetProperty("SchemaVersion", out _) || settings.SchemaVersion < 2)
        {
            // Upgrade only installations that still target Discord. Never enable an explicitly excluded site.
            if (settings.Targets.Contains("discord.com"))
                settings.Targets = settings.Targets.Concat(Settings.DiscordDomains).Distinct().ToList();
            settings.Profile = "Auto";
            settings.SchemaVersion = 2;
            Save(settings);
        }
        return settings;
    }
    public static void Save(Settings settings)
    {
        Directory.CreateDirectory(Root);
        var path = Path.Combine(Root, "settings.json");
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(path + ".tmp", path, true);
    }
}
