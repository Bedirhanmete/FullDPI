using System.Buffers.Binary;
using System.Security.Cryptography;

namespace FullDPI.Services;

internal readonly record struct PacketLayout(bool V6, byte Protocol, int Transport, int Payload, int Length)
{
    public static bool TryParse(ReadOnlySpan<byte> packet, out PacketLayout layout)
    {
        layout = default;
        if (packet.Length < 20) return false;
        var v6 = packet[0] >> 4 == 6;
        int p, length; byte protocol;
        if (v6)
        {
            if (packet.Length < 40) return false;
            length = 40 + BinaryPrimitives.ReadUInt16BigEndian(packet[4..]);
            if (length == 40 || length != packet.Length) return false; // no jumbograms
            p = 40; protocol = packet[6];
            for (var hops = 0; protocol is 0 or 43 or 60; hops++)
            {
                if (hops >= 8 || p + 2 > length) return false;
                var size = (packet[p + 1] + 1) * 8;
                protocol = packet[p]; p += size;
                if (p > length) return false;
            }
            // Fragment, AH and ESP are deliberately passed through unchanged.
        }
        else
        {
            if (packet[0] >> 4 != 4) return false;
            p = (packet[0] & 15) * 4; length = BinaryPrimitives.ReadUInt16BigEndian(packet[2..]);
            if (p < 20 || p > length || length != packet.Length || (BinaryPrimitives.ReadUInt16BigEndian(packet[6..]) & 0x3FFF) != 0) return false;
            protocol = packet[9];
        }
        if (protocol == 6)
        {
            if (p + 20 > length) return false;
            var header = (packet[p + 12] >> 4) * 4;
            if (header < 20 || p + header > length) return false;
            layout = new(v6, protocol, p, p + header, length); return true;
        }
        if (protocol == 17)
        {
            if (p + 8 > length || BinaryPrimitives.ReadUInt16BigEndian(packet[(p + 4)..]) != length - p) return false;
            layout = new(v6, protocol, p, p + 8, length); return true;
        }
        return false;
    }
    public ushort DestinationPort(ReadOnlySpan<byte> packet) => BinaryPrimitives.ReadUInt16BigEndian(packet[(Transport + 2)..]);
}

/// <summary>Pure bounded packet transforms. Caller owns buffers and recalculates checksums before sending.</summary>
internal static class PacketManipulator
{
    public static int Split(ReadOnlySpan<byte> packet, PacketLayout layout, int split,
        Span<byte> first, Span<byte> second, out int secondLength)
    {
        var payloadLength = layout.Length - layout.Payload;
        if (layout.Protocol != 6 || split <= 0 || split >= payloadLength) throw new ArgumentOutOfRangeException(nameof(split));
        var firstLength = layout.Payload + split;
        secondLength = layout.Payload + payloadLength - split;
        packet[..firstLength].CopyTo(first);
        packet[..layout.Payload].CopyTo(second);
        packet[(layout.Payload + split)..].CopyTo(second[layout.Payload..]);
        var seq = BinaryPrimitives.ReadUInt32BigEndian(packet[(layout.Transport + 4)..]);
        BinaryPrimitives.WriteUInt32BigEndian(second[(layout.Transport + 4)..], unchecked(seq + (uint)split));
        // FIN and PSH belong only to the final segment. SYN/RST/URG are rejected by the worker.
        first[layout.Transport + 13] &= 0xF6;
        SetLength(first, layout, firstLength); SetLength(second, layout, secondLength);
        if (!layout.V6)
        {
            var id = BinaryPrimitives.ReadUInt16BigEndian(packet[4..]);
            BinaryPrimitives.WriteUInt16BigEndian(second[4..], unchecked((ushort)(id + 1)));
        }
        return firstLength;
    }

    public static int FakeTcp(ReadOnlySpan<byte> packet, PacketLayout layout, Span<byte> output, byte ttl)
    {
        var size = Math.Min(64, layout.Length - layout.Payload);
        var length = layout.Payload + size;
        packet[..layout.Payload].CopyTo(output);
        RandomNumberGenerator.Fill(output.Slice(layout.Payload, size));
        if (size >= 5) { output[layout.Payload] = 22; output[layout.Payload + 1] = 3; output[layout.Payload + 2] = 3; }
        output[layout.Transport + 13] &= 0x18; // ACK/PSH only, no SYN/FIN/RST/URG
        output[layout.V6 ? 7 : 8] = ttl;
        SetLength(output, layout, length); return length;
    }

    public static bool IsVoiceHandshake(ReadOnlySpan<byte> packet, PacketLayout layout)
    {
        if (layout.Protocol != 17 || layout.DestinationPort(packet) < 50000) return false;
        var data = packet[layout.Payload..];
        // Discord IP discovery v2: type=1, length=70, 74 bytes total; not audio/RTP.
        if (data.Length == 74 && data[0] == 0 && data[1] == 1 && data[2] == 0 && data[3] == 70) return true;
        // DTLS record epoch 0, handshake ClientHello, complete record only.
        return data.Length >= 25 && data[0] == 22 && data[1] == 0xFE && data[2] is 0xFD or 0xFF &&
            data[3] == 0 && data[4] == 0 && BinaryPrimitives.ReadUInt16BigEndian(data[11..]) == data.Length - 13 && data[13] == 1;
    }

    public static int FakeUdp(ReadOnlySpan<byte> packet, PacketLayout layout, Span<byte> output, byte ttl)
    {
        if (!IsVoiceHandshake(packet, layout)) throw new ArgumentException("Ses el sıkışması değil.");
        packet[..layout.Payload].CopyTo(output);
        const int size = 24; var length = layout.Payload + size;
        RandomNumberGenerator.Fill(output.Slice(layout.Payload, size));
        output[layout.V6 ? 7 : 8] = ttl;
        BinaryPrimitives.WriteUInt16BigEndian(output[(layout.Transport + 4)..], (ushort)(size + 8));
        SetLength(output, layout, length); return length;
    }

    private static void SetLength(Span<byte> packet, PacketLayout layout, int length)
    {
        BinaryPrimitives.WriteUInt16BigEndian(packet[(layout.V6 ? 4 : 2)..], checked((ushort)(layout.V6 ? length - 40 : length)));
    }
}
