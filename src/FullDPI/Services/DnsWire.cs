using System.Buffers.Binary;
using System.Text;

namespace FullDPI.Services;

internal static class DnsWire
{
    internal readonly record struct Record(ushort Type, ushort Class, int TtlOffset, uint Ttl);
    internal static Record[] Records(ReadOnlySpan<byte> packet)
    {
        if (packet.Length < 12 || BinaryPrimitives.ReadUInt16BigEndian(packet[4..]) != 1) throw new InvalidDataException("Geçersiz DNS kaydı.");
        var position = SkipName(packet, 12) + 4;
        var count = BinaryPrimitives.ReadUInt16BigEndian(packet[6..]) + BinaryPrimitives.ReadUInt16BigEndian(packet[8..]) + BinaryPrimitives.ReadUInt16BigEndian(packet[10..]);
        if (count > 256 || position > packet.Length) throw new InvalidDataException("DNS kayıt sınırı aşıldı.");
        var records = new Record[count];
        for (var i = 0; i < count; i++)
        {
            position = SkipName(packet, position);
            if (position + 10 > packet.Length) throw new InvalidDataException("Eksik DNS kaydı.");
            records[i] = new Record(BinaryPrimitives.ReadUInt16BigEndian(packet[position..]), BinaryPrimitives.ReadUInt16BigEndian(packet[(position + 2)..]), position + 4, BinaryPrimitives.ReadUInt32BigEndian(packet[(position + 4)..]));
            var length = BinaryPrimitives.ReadUInt16BigEndian(packet[(position + 8)..]);
            position += 10 + length;
            if (position > packet.Length) throw new InvalidDataException("Eksik DNS kayıt verisi.");
        }
        return records;
    }
    private static int SkipName(ReadOnlySpan<byte> packet, int position)
    {
        var labels = 0;
        while (position < packet.Length && labels++ < 128)
        {
            var size = packet[position++];
            if (size == 0) return position;
            if ((size & 0xC0) == 0xC0)
            {
                if (position >= packet.Length || (((size & 0x3F) << 8) | packet[position]) >= packet.Length) break;
                return position + 1;
            }
            if (size > 63 || position + size > packet.Length) break;
            position += size;
        }
        throw new InvalidDataException("Geçersiz DNS kayıt adı.");
    }
    internal static int UdpPayloadLimit(byte[] query)
    {
        try { return Records(query).Where(r => r.Type == 41).Select(r => Math.Clamp((int)r.Class, 512, 4096)).FirstOrDefault(512); }
        catch (InvalidDataException) { return 512; }
    }
    internal static byte[] Frame(byte[] payload)
    {
        if (payload.Length > ushort.MaxValue) throw new InvalidDataException("DNS çerçevesi çok büyük.");
        var frame = new byte[payload.Length + 2];
        BinaryPrimitives.WriteUInt16BigEndian(frame, (ushort)payload.Length);
        payload.CopyTo(frame, 2);
        return frame;
    }
    public static string Question(ReadOnlySpan<byte> packet, out int end)
    {
        end = 0;
        if (packet.Length < 17 || packet.Length > 4096 || (packet[2] & 0xF8) != 0 ||
            BinaryPrimitives.ReadUInt16BigEndian(packet[4..]) != 1)
            throw new InvalidDataException("Geçersiz DNS sorusu.");
        var labels = new List<string>();
        var position = 12;
        while (true)
        {
            if (position >= packet.Length) throw new InvalidDataException("Eksik DNS adı.");
            var length = packet[position++];
            if (length == 0) break;
            if (length > 63 || position + length >= packet.Length) throw new InvalidDataException("Geçersiz DNS etiketi.");
            var label = packet.Slice(position, length);
            foreach (var value in label)
                if (value < 33 || value > 126 || value == '.') throw new InvalidDataException("Geçersiz DNS karakteri.");
            labels.Add(Encoding.ASCII.GetString(label)); position += length;
        }
        if (labels.Count == 0 || position + 4 > packet.Length || BinaryPrimitives.ReadUInt16BigEndian(packet[(position + 2)..]) != 1)
            throw new InvalidDataException("Geçersiz DNS sınıfı.");
        var name = string.Join('.', labels).ToLowerInvariant();
        if (name.Length > 253) throw new InvalidDataException("DNS adı çok uzun.");
        end = position + 4;
        return name;
    }
    public static byte[] Error(ReadOnlySpan<byte> query, int code, bool truncated = false)
    {
        var length = 12;
        try { Question(query, out var questionEnd); length = questionEnd; } catch (InvalidDataException) { }
        var response = new byte[length];
        query[..Math.Min(query.Length, length)].CopyTo(response);
        response[2] = (byte)(0x80 | (query.Length > 2 ? query[2] & 1 : 0) | (truncated ? 2 : 0));
        response[3] = (byte)(0x80 | code);
        if (length == 12) { response[4] = 0; response[5] = 0; }
        Array.Clear(response, 6, 6);
        return response;
    }
    public static byte[] ValidateResponse(byte[] query, byte[] response)
    {
        if (response.Length is < 12 or > 65535 || (response[2] & 0x80) == 0 || response[4] != query[4] || response[5] != query[5])
            throw new InvalidDataException("Geçersiz DNS yanıtı.");
        // Require the same uncompressed question, ignoring only DNS letter case.
        var requestName = Question(query, out var requestEnd);
        var copy = (byte[])response.Clone(); copy[2] &= 0x07;
        var responseName = Question(copy.AsSpan(0, Math.Min(copy.Length, 4096)), out var responseEnd);
        if (requestName != responseName || !query.AsSpan(requestEnd - 4, 4).SequenceEqual(response.AsSpan(responseEnd - 4, 4)))
            throw new InvalidDataException("DNS yanıtı soruyla eşleşmiyor.");
        response[0] = query[0]; response[1] = query[1];
        return response;
    }
}
