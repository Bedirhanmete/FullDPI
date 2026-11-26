using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using FullDPI.Services;

internal static class PacketTests
{
    internal static byte[] Hello(string host)
    {
        var name = Encoding.ASCII.GetBytes(host);
        var bytes = new byte[61 + name.Length];
        bytes[0] = 22; bytes[1] = 3; bytes[2] = 3;
        U16(bytes, 3, bytes.Length - 5); bytes[5] = 1;
        bytes[8] = (byte)(bytes.Length - 9); bytes[9] = 3; bytes[10] = 3;
        bytes[43] = 0; U16(bytes, 44, 2); bytes[46] = 0x13; bytes[47] = 1;
        bytes[48] = 1; bytes[49] = 0;
        U16(bytes, 50, 9 + name.Length); U16(bytes, 52, 0); U16(bytes, 54, 5 + name.Length);
        U16(bytes, 56, 3 + name.Length); bytes[58] = 0; U16(bytes, 59, name.Length); name.CopyTo(bytes, 61);
        return bytes;
    }
    internal static byte[] Packet(byte[] payload, bool v6 = false, bool udp = false, ushort port = 443, bool ext = false)
    {
        var transport = v6 ? (ext ? 48 : 40) : 24; // exercise IPv4 options
        var data = transport + (udp ? 8 : 24); // TCP options too
        var bytes = new byte[data + payload.Length];
        bytes[0] = v6 ? (byte)0x60 : (byte)0x46;
        U16(bytes, v6 ? 4 : 2, v6 ? bytes.Length - 40 : bytes.Length);
        bytes[v6 ? 7 : 8] = 64; bytes[v6 ? 6 : 9] = udp ? (byte)17 : (byte)6;
        if (ext) { bytes[6] = 60; bytes[40] = udp ? (byte)17 : (byte)6; }
        if (v6) { bytes[8] = 0x20; bytes[9] = 1; bytes[24] = 0x20; bytes[25] = 1; bytes[39] = 1; }
        else { bytes[12] = 192; bytes[13] = 0; bytes[14] = 2; bytes[15] = 1; bytes[16] = 203; bytes[17] = 0; bytes[18] = 113; bytes[19] = 1; }
        U16(bytes, transport, 12345); U16(bytes, transport + 2, port);
        if (udp) U16(bytes, transport + 4, bytes.Length - transport);
        else { BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(transport + 4), uint.MaxValue - 10); bytes[transport + 12] = 0x60; bytes[transport + 13] = 0x19; }
        payload.CopyTo(bytes, data); return bytes;
    }
    private static void U16(byte[] data, int p, int n) => BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(p), checked((ushort)n));

    internal static unsafe void Run(Action<bool, string> check)
    {
        var tls = Hello("updates.discord.com"); var sni = new SniFilterEngine(["discord.com"]);
        check(sni.TryMatch(tls, out var start, out var end) && Encoding.ASCII.GetString(tls[start..end]) == "updates.discord.com", "Exact SNI start/end indices");
        check(sni.TryMatch(Hello("UPDATES.DISCORD.COM"), out _, out _), "SNI case-insensitive target");
        check(!sni.TryMatch(Hello("notdiscord.com"), out _, out _) && !sni.TryMatch(Hello("discord.com.evil"), out _, out _), "SNI domain boundary isolation");
        check(!new SniFilterEngine(FullDPI.Models.DomainPolicy.Effective(["discord.com"], ["bank.discord.com"])).TryMatch(tls, out _, out _), "Excluded descendant cannot be manipulated");
        var rejects = true;
        for (var i = 0; i < tls.Length; i++) rejects &= !SniFilterEngine.TryGetSni(tls.AsSpan(0, i), out _, out _);
        check(rejects, "Every truncated ClientHello passes through without split or exception");
        var broken = (byte[])tls.Clone(); broken[57]++;
        check(!SniFilterEngine.TryGetSni(broken, out _, out _), "Malformed SNI list rejected");
        broken = (byte[])tls.Clone(); broken[55]++;
        check(!SniFilterEngine.TryGetSni(broken, out _, out _), "Extension overrun rejected");
        check(!SniFilterEngine.TryGetSni(Hello("a..discord.com"), out _, out _), "Malformed hostname rejected");
        check(Marshal.SizeOf<WinDivertNative.Address>() == 80 && Marshal.OffsetOf<WinDivertNative.Address>("IfIdx").ToInt32() == 16, "WinDivert x64 address ABI");

        foreach (var v6 in new[] { false, true })
        foreach (var ext in v6 ? new[] { false, true } : new[] { false })
        {
            var input = Packet(tls, v6, ext: ext);
            check(PacketLayout.TryParse(input, out var layout), $"Parse TCP options / IPv6 extensions {v6}/{ext}");
            var split = start + (end - start) / 2;
            var first = new byte[input.Length]; var second = new byte[input.Length];
            var lenA = PacketManipulator.Split(input, layout, split, first, second, out var lenB);
            check(first.AsSpan(layout.Payload, split).ToArray().Concat(second.AsSpan(layout.Payload, lenB - layout.Payload).ToArray()).SequenceEqual(tls), $"Split reassembles byte-exact original TLS {v6}/{ext}");
            check((first[layout.Transport + 13] & 9) == 0 && (second[layout.Transport + 13] & 9) == 9, "PSH/FIN only on final segment");
            check(BinaryPrimitives.ReadUInt32BigEndian(second.AsSpan(layout.Transport + 4)) == unchecked(uint.MaxValue - 10 + (uint)split), "TCP sequence wraparound and second-segment position");
            check(PacketLayout.TryParse(first.AsSpan(0, lenA), out _) && PacketLayout.TryParse(second.AsSpan(0, lenB), out _), "Split IP packet lengths consistent");
            var fake = new byte[input.Length]; var fakeLength = PacketManipulator.FakeTcp(input, layout, fake, 5);
            check(fake[v6 ? 7 : 8] == 5 && input[v6 ? 7 : 8] == 64 && PacketLayout.TryParse(fake.AsSpan(0, fakeLength), out _), "Fake TCP low TTL leaves original intact");
            check(BinaryPrimitives.ReadUInt32BigEndian(fake.AsSpan(layout.Transport + 4)) == uint.MaxValue - 10, "Fake TLS preserves original sequence");
            var address = new WinDivertNative.Address { Flags = (1u << 17) | (v6 ? 1u << 20 : 0) };
            fixed (byte* a = first, b = second, f = fake, raw = input)
            {
                check(WinDivertNative.Checksums(a, (uint)lenA, ref address, 0) && WinDivertNative.Checksums(b, (uint)lenB, ref address, 0), "Native checksum helper accepts real segments");
                check(ValidTcp(first.AsSpan(0, lenA), layout) && ValidTcp(second.AsSpan(0, lenB), layout), "Independent checksum verification of IPv4/IPv6 real segments");
                check(WinDivertNative.Checksums(f, (uint)fakeLength, ref address, 0) && ValidTcp(fake.AsSpan(0, fakeLength), layout), "Fake checksum valid before intentional corruption");
                fake[layout.Transport + 16] ^= 0x80;
                check(!ValidTcp(fake.AsSpan(0, fakeLength), layout), "Bad checksum fake is actually invalid");
                check(WinDivertNative.EvalFilter(DpiBypassWorker.BuildFilter(new()), raw, (uint)input.Length, ref address), "Native kernel filter accepts ClientHello including options");
            }
        }
        var ipv4frag = Packet(tls); ipv4frag[6] = 0x20;
        check(!PacketLayout.TryParse(ipv4frag, out _), "IPv4 fragments never split");
        var ipv6frag = Packet(tls, true); ipv6frag[6] = 44;
        check(!PacketLayout.TryParse(ipv6frag, out _), "IPv6 fragment headers never split");
        var audio = Packet(new byte[100], udp: true, port: 50001);
        PacketLayout.TryParse(audio, out var udpLayout);
        check(!PacketManipulator.IsVoiceHandshake(audio, udpLayout), "RTP/audio UDP not treated as handshake");
        var discovery = new byte[74]; discovery[1] = 1; discovery[3] = 70;
        var voice = Packet(discovery, udp: true, port: 65535);
        PacketLayout.TryParse(voice, out var voiceLayout);
        check(PacketManipulator.IsVoiceHandshake(voice, voiceLayout), "Recognize explicit Discord discovery handshake");
        var fakeUdp = new byte[voice.Length]; var udpLength = PacketManipulator.FakeUdp(voice, voiceLayout, fakeUdp, 3);
        check(fakeUdp[8] == 3 && PacketLayout.TryParse(fakeUdp.AsSpan(0, udpLength), out _), "Fake UDP IP/UDP lengths and TTL consistent");
        foreach (var enabled in new[] { false, true })
        {
            var quic = Packet(new byte[1200], udp: true);
            var address = new WinDivertNative.Address { Flags = 1u << 17 };
            fixed (byte* raw = quic)
                check(WinDivertNative.EvalFilter(DpiBypassWorker.BuildFilter(new() { BlockQuic = enabled }), raw, (uint)quic.Length, ref address) == enabled, "QUIC capture obeys enabled setting " + enabled);
        }
        var bulk = Packet(Enumerable.Repeat((byte)23, 1460).ToArray());
        var bulkAddress = new WinDivertNative.Address { Flags = 1u << 17 };
        fixed (byte* raw = bulk)
            check(!WinDivertNative.EvalFilter(DpiBypassWorker.BuildFilter(new()), raw, (uint)bulk.Length, ref bulkAddress), "Bulk TLS stays in kernel");
        var voiceOptions = new PacketOptions { FakeVoice = true, VoiceServerAddresses = ["203.0.113.1"] };
        fixed (byte* raw = voice)
            check(WinDivertNative.EvalFilter(DpiBypassWorker.BuildFilter(voiceOptions), raw, (uint)voice.Length, ref bulkAddress), "Voice filter accepts explicit server and high port");
        voice[19] = 2;
        fixed (byte* raw = voice)
            check(!WinDivertNative.EvalFilter(DpiBypassWorker.BuildFilter(voiceOptions), raw, (uint)voice.Length, ref bulkAddress), "Voice filter excludes other servers");
        try { new PacketOptions { FakeVoice = true }.Validate(); check(false, "Voice requires IP scope"); }
        catch (ArgumentException) { check(true, "Voice requires explicit IP scope"); }

        var packet = Packet(tls); PacketLayout.TryParse(packet, out var info);
        var one = new byte[packet.Length]; var two = new byte[packet.Length];
        for (var i = 0; i < 100; i++) { sni.TryMatch(tls, out start, out end); PacketManipulator.Split(packet, info, start + (end - start) / 2, one, two, out _); }
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 10000; i++) { sni.TryMatch(tls, out start, out end); PacketManipulator.Split(packet, info, start + (end - start) / 2, one, two, out _); }
        check(GC.GetAllocatedBytesForCurrentThread() == before, "10000 SNI parse + split operations allocate zero managed bytes after warmup");
    }

    private static bool ValidTcp(ReadOnlySpan<byte> packet, PacketLayout layout)
    {
        uint sum = 0;
        void Add(ReadOnlySpan<byte> part) { for (var p = 0; p < part.Length; p += 2) sum += (uint)(part[p] << 8 | (p + 1 < part.Length ? part[p + 1] : 0)); }
        Add(packet.Slice(layout.V6 ? 8 : 12, layout.V6 ? 32 : 8));
        sum += (uint)(packet.Length - layout.Transport) + 6;
        Add(packet[layout.Transport..]);
        while (sum >> 16 != 0) sum = (sum & 0xFFFF) + (sum >> 16);
        return sum == 0xFFFF;
    }
}
