using System.Buffers;
using System.Buffers.Binary;
using System.Net;
using System.Runtime.InteropServices;

namespace FullDPI.Services;

internal sealed record PacketOptions
{
    public bool BlockQuic { get; init; }
    public bool Reverse { get; init; } = true;
    public bool FakeTcp { get; init; }
    public bool BadChecksum { get; init; } = true;
    public byte FakeTtl { get; init; } = 5;
    public bool FakeVoice { get; init; }
    public string[] VoiceServerAddresses { get; init; } = [];
    public void Validate()
    {
        if (FakeTtl is < 1 or > 64) throw new ArgumentException("Sahte paket TTL 1–64 olmalı.");
        if (VoiceServerAddresses.Length > 64 || (FakeVoice && VoiceServerAddresses.Length == 0))
            throw new ArgumentException("Ses denemesi için 1–64 açık Discord ses sunucusu IP'si belirtin.");
        foreach (var text in VoiceServerAddresses)
            if (!IPAddress.TryParse(text, out var ip) || IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any))
                throw new ArgumentException("Geçersiz ses sunucusu IP'si.");
    }
}

/// <summary>Single blocking receive thread; pooled/pinned buffers; no Task or byte[] per packet.
/// Owned by the existing watchdog, mutually exclusive with GoodbyeDPI.</summary>
internal sealed class DpiBypassWorker : IAsyncDisposable
{
    internal const string RequestedFilter = "outbound and !loopback and ((tcp and (tcp.DstPort == 80 or tcp.DstPort == 443) and tcp.PayloadLength > 0) or (udp and udp.DstPort == 443))";
    private readonly IntPtr handle;
    private readonly PacketOptions options;
    private readonly SniFilterEngine sni;
    private readonly byte[][] voiceAddresses;
    private readonly VoiceSlot[] voiceSlots = new VoiceSlot[256];
    private readonly Task loop;
    private readonly object handleGate = new();
    private bool handleClosed;
    private int stopping, disposed;
    private long received, split, quicDropped, fakeSent, sendErrors;
    private struct VoiceSlot { public ulong Key; public long Last; }
    public bool IsHealthy => !loop.IsCompleted;

    public DpiBypassWorker(IEnumerable<string> effectiveDomains, PacketOptions options)
    {
        options.Validate(); this.options = options; sni = new SniFilterEngine(effectiveDomains);
        voiceAddresses = options.VoiceServerAddresses.Select(x => IPAddress.Parse(x).GetAddressBytes()).ToArray();
        var filter = BuildFilter(options);
        for (var attempt = 0; ; attempt++)
        {
            handle = WinDivertNative.Open(filter, 0, 0, 0);
            if (handle != new IntPtr(-1)) break;
            if (attempt >= 5) throw WinDivertNative.Error("WinDivertOpen");
            Thread.Sleep(200);
        }
        try
        {
            Set(0, 8192); Set(1, 2048); Set(2, 4194304);
            loop = Task.Factory.StartNew(Run, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }
        catch { WinDivertNative.Close(handle); throw; }
    }
    private void Set(int key, ulong value) { if (!WinDivertNative.SetParam(handle, key, value)) throw WinDivertNative.Error("WinDivertSetParam " + key); }

    internal static string BuildFilter(PacketOptions options)
    {
        // Only ClientHello starts cross the boundary. Bulk TLS, ACKs, SYNs and non-TLS
        // TCP remain in the kernel. Exact SNI allowlist is checked in managed code.
        var filter = "outbound and !loopback and !impostor and ((tcp and tcp.DstPort == 443 and tcp.PayloadLength >= 6 and tcp.Payload[0] == 22 and tcp.Payload[1] == 3 and tcp.Payload[5] == 1)";
        if (options.BlockQuic) filter += " or (udp and udp.DstPort == 443)";
        if (options.FakeVoice)
        {
            var ips = options.VoiceServerAddresses.Select(IPAddress.Parse).Select(ip =>
                (ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? "ip.DstAddr == " : "ipv6.DstAddr == ") + ip);
            filter += " or (udp and udp.DstPort >= 50000 and udp.PayloadLength <= 1500 and (" + string.Join(" or ", ips) + "))";
        }
        return filter + ")";
    }

    private unsafe void Run()
    {
        const int capacity = 65575;
        var original = ArrayPool<byte>.Shared.Rent(capacity);
        var first = ArrayPool<byte>.Shared.Rent(capacity);
        var second = ArrayPool<byte>.Shared.Rent(capacity);
        var fake = ArrayPool<byte>.Shared.Rent(capacity);
        try
        {
            fixed (byte* input = original, a = first, b = second, f = fake)
            {
                while (true)
                {
                    if (!WinDivertNative.Recv(handle, input, capacity, out var size, out var address))
                    {
                        var error = Marshal.GetLastWin32Error();
                        if (error is 232 or 6 or 995 && Volatile.Read(ref stopping) != 0) break;
                        if (error is 122 or 995 && Volatile.Read(ref stopping) == 0) continue;
                        throw new System.ComponentModel.Win32Exception(error, "WinDivertRecv");
                    }
                    received++;
                    var packet = original.AsSpan(0, checked((int)size));
                    // Drain queued originals on shutdown; don't introduce new fragments/fakes.
                    if (Volatile.Read(ref stopping) != 0) { SendOriginal(input, size, ref address); continue; }
                    if (!PacketLayout.TryParse(packet, out var layout)) { SendOriginal(input, size, ref address); continue; }
                    if (layout.Protocol == 17)
                    {
                        if (options.BlockQuic && layout.DestinationPort(packet) == 443) { quicDropped++; continue; }
                        if (options.FakeVoice && IsVoiceServer(packet, layout) && PacketManipulator.IsVoiceHandshake(packet, layout) && FirstVoice(packet, layout))
                        {
                            var length = PacketManipulator.FakeUdp(packet, layout, fake, options.FakeTtl);
                            var fakeAddress = address;
                            if (Prepare(f, length, ref fakeAddress))
                            {
                                // Invalid UDP checksum plus low TTL: never corrupt the real handshake.
                                var checksum = BinaryPrimitives.ReadUInt16BigEndian(fake.AsSpan(layout.Transport + 6));
                                var invalid = (ushort)(checksum ^ 0x8000);
                                BinaryPrimitives.WriteUInt16BigEndian(fake.AsSpan(layout.Transport + 6), invalid == 0 ? (ushort)1 : invalid);
                                fakeAddress.Flags |= 1u << 23;
                                if (TrySend(f, (uint)length, ref fakeAddress)) fakeSent++;
                            }
                        }
                        SendOriginal(input, size, ref address); continue;
                    }
                    var flags = packet[layout.Transport + 13];
                    if ((flags & 0x26) != 0 || !sni.TryMatch(packet[layout.Payload..], out var start, out var end))
                    { SendOriginal(input, size, ref address); continue; }
                    var splitAt = start + (end - start) / 2;
                    var lenA = PacketManipulator.Split(packet, layout, splitAt, first, second, out var lenB);
                    var addrA = address; var addrB = address;
                    if (!Prepare(a, lenA, ref addrA) || !Prepare(b, lenB, ref addrB))
                    { SendOriginal(input, size, ref address); continue; }
                    if (options.FakeTcp)
                    {
                        var length = PacketManipulator.FakeTcp(packet, layout, fake, options.FakeTtl);
                        var fakeAddress = address;
                        if (Prepare(f, length, ref fakeAddress))
                        {
                            if (options.BadChecksum)
                            {
                                fake[layout.Transport + 16] ^= 0x80;
                                // Mark checksum complete to prevent checksum offload from repairing it.
                                fakeAddress.Flags |= 1u << 22;
                            }
                            if (TrySend(f, (uint)length, ref fakeAddress)) fakeSent++;
                        }
                    }
                    var okFirst = options.Reverse ? TrySend(b, (uint)lenB, ref addrB) : TrySend(a, (uint)lenA, ref addrA);
                    var okSecond = options.Reverse ? TrySend(a, (uint)lenA, ref addrA) : TrySend(b, (uint)lenB, ref addrB);
                    if (!okFirst || !okSecond) SendOriginal(input, size, ref address); // intact TCP overlap is preferable to a missing segment
                    else split++;
                }
            }
        }
        finally
        {
            // Close even on loop failure: new connections must never remain diverted into a dead consumer.
            lock (handleGate) { if (!handleClosed) { WinDivertNative.Close(handle); handleClosed = true; } }
            ArrayPool<byte>.Shared.Return(original, true); ArrayPool<byte>.Shared.Return(first, true);
            ArrayPool<byte>.Shared.Return(second, true); ArrayPool<byte>.Shared.Return(fake, true);
        }
    }
    private bool IsVoiceServer(ReadOnlySpan<byte> packet, PacketLayout layout)
    {
        var ip = packet.Slice(layout.V6 ? 24 : 16, layout.V6 ? 16 : 4);
        foreach (var allowed in voiceAddresses) if (ip.SequenceEqual(allowed)) return true;
        return false;
    }
    private bool FirstVoice(ReadOnlySpan<byte> packet, PacketLayout layout)
    {
        // Fixed-size direct-mapped limiter: collisions suppress injection, never amplify it.
        ulong hash = 14695981039346656037;
        foreach (var b in packet.Slice(layout.V6 ? 8 : 12, layout.V6 ? 32 : 8)) hash = unchecked((hash ^ b) * 1099511628211);
        foreach (var b in packet.Slice(layout.Transport, 4)) hash = unchecked((hash ^ b) * 1099511628211);
        ref var slot = ref voiceSlots[(int)(hash & 255)]; var now = Environment.TickCount64;
        if (slot.Last != 0 && now - slot.Last < 60000) return false;
        slot.Key = hash; slot.Last = now; return true;
    }
    private static unsafe bool Prepare(byte* packet, int length, ref WinDivertNative.Address address) =>
        WinDivertNative.Checksums(packet, (uint)length, ref address, 0);
    private unsafe bool TrySend(byte* packet, uint size, ref WinDivertNative.Address address)
    {
        if (WinDivertNative.Send(handle, packet, size, out var sent, ref address) && sent == size) return true;
        sendErrors++; return false;
    }
    private unsafe void SendOriginal(byte* packet, uint size, ref WinDivertNative.Address address)
    {
        // Normalize checksum-offloaded captures before reinjection; do not tear down the engine on a single rejected packet.
        _ = Prepare(packet, (int)size, ref address);
        _ = TrySend(packet, size, ref address);
    }
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        if (!loop.IsCompleted)
        {
            Volatile.Write(ref stopping, 1);
            // Recv shutdown releases blocking read, allows existing queue to drain with Send still enabled.
            lock (handleGate)
            {
                if (!handleClosed && !WinDivertNative.Shutdown(handle, 1))
                { WinDivertNative.Close(handle); handleClosed = true; }
            }
        }
        try { await loop; }
        finally { SystemPolicy.Log($"C# WinDivert: {received} alındı; {split} SNI bölündü; {quicDropped} QUIC düşürüldü; {fakeSent} sahte gönderildi; {sendErrors} gönderim hatası."); }
    }
}
