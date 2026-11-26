namespace FullDPI.Models;

public static class EngineProfiles
{
    public static void ValidateEngine(string path)
    {
        var bytes = File.ReadAllBytes(path);
        if (bytes.AsSpan().IndexOf("tcp.Payload[0] == 0x16 and tcp.Payload[1] == 0x03 and tcp.Payload[2] <= 0x03"u8) < 0)
            throw new InvalidDataException("Bu motor büyük TLS paketleri için güvenli filtreyi desteklemiyor. Paketle gelen GoodbyeDPI 0.2.3rc3-2 motorunu kullanın.");
    }
    public static string[] Candidates(string profile) => profile == "Auto"
        ? ["SniAutoTtl", "SniFragment", "Fragment", "AutoTtl", "SniCombined", "WrongSequence", "Checksum", "AutoTtlCombined"]
        : Known.Contains(profile) ? [profile] : throw new ArgumentException("Geçersiz DPI profili.");
    public static string[] Known => ["Auto", "SniAutoTtl", "SniCombined", "AutoTtlCombined", "SniFragment", "WrongSequence", "Fragment", "Checksum", "AutoTtl", "FixedTtl"];
    public static string Name(string profile) => profile switch {
        "Auto" => "Otomatik profil seçimi", "WrongSequence" => "Ters bölme + sıra numarası",
        "Fragment" => "Yalnızca TCP bölme", "Checksum" => "Ters bölme + sağlama toplamı",
        "AutoTtl" => "Otomatik TTL", "FixedTtl" => "Sabit TTL", "SniAutoTtl" => "SNI bölme + otomatik TTL",
        "SniCombined" => "SNI bölme + çift sahte paket", "AutoTtlCombined" => "Otomatik TTL + çift sahte paket",
        "SniFragment" => "SNI üzerinden TCP bölme", "Native" => "C# WinDivert · tam SNI ortası", _ => profile
    };
    public static string[] Arguments(string profile, int ttl, string blacklist)
    {
        if (ttl is < 1 or > 64) throw new ArgumentException("TTL 1–64 aralığında olmalıdır.");
        // Pinned 0.2.3rc3-2 explicitly exempts TLS handshake records and HTTP
        // GET/POST from this kernel filter, even above 1200 bytes. Bulk encrypted
        // application data can stay in the kernel instead of crossing into userspace.
        var args = new List<string> { "-f", "2", "-e", "2", "--native-frag", "--reverse-frag", "--max-payload", "1200" };
        // No global passive/QUIC blocking, DNS redirection, or allow-no-sni.
        switch (profile)
        {
            case "Fragment": break;
            case "WrongSequence": args.Add("--wrong-seq"); break;
            case "Checksum": args.Add("--wrong-chksum"); break;
            case "AutoTtl": args.Add("--auto-ttl"); break;
            case "FixedTtl": args.AddRange(["--set-ttl", ttl.ToString(System.Globalization.CultureInfo.InvariantCulture)]); break;
            case "SniAutoTtl": args.AddRange(["--frag-by-sni", "--auto-ttl"]); break;
            case "SniCombined": args.AddRange(["--frag-by-sni", "--wrong-seq", "--wrong-chksum"]); break;
            case "AutoTtlCombined": args.AddRange(["--auto-ttl", "--wrong-seq", "--wrong-chksum"]); break;
            case "SniFragment": args.Add("--frag-by-sni"); break;
            default: throw new ArgumentException("Geçersiz DPI profili.");
        }
        args.AddRange(["--blacklist", blacklist]);
        return args.ToArray();
    }
}
