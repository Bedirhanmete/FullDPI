namespace FullDPI.Services;

internal sealed class SessionState
{
    public string Tag { get; set; } = "FullDPI-" + Guid.NewGuid().ToString("N");
    public string[] Domains { get; set; } = [];
    public string[] Dns { get; set; } = [];
    public string[] PreexistingDrivers { get; set; } = [];
    public int Ttl { get; set; }
    public string Provider { get; set; } = "Cloudflare";
    public string Profile { get; set; } = "Auto";
    public bool BrowserCompatibility { get; set; } = true;
    public string Backend { get; set; } = "GoodbyeDPI";
    public PacketSettings Packets { get; set; } = new();
}
