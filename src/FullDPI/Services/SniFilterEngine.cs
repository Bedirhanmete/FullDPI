using System.Buffers.Binary;

namespace FullDPI.Services;

/// <summary>Allocation-free parser. Offsets are relative to the TCP payload, end is exclusive.
/// Incomplete/multi-record ClientHellos are passed through, never guessed or buffered.</summary>
internal sealed class SniFilterEngine
{
    private readonly byte[][] targets;
    public SniFilterEngine(IEnumerable<string> domains) => targets = domains
        .Select(Models.DomainPolicy.Normalize).Select(System.Text.Encoding.ASCII.GetBytes).ToArray();

    public bool TryMatch(ReadOnlySpan<byte> tls, out int start, out int end)
    {
        start = end = 0;
        if (!TryGetSni(tls, out var first, out var last)) return false;
        var host = tls[first..last];
        foreach (var target in targets)
        {
            if (host.Length < target.Length || (host.Length > target.Length && host[host.Length - target.Length - 1] != '.')) continue;
            var suffix = host[^target.Length..];
            var equal = true;
            for (var i = 0; i < suffix.Length; i++)
            {
                var b = suffix[i]; if (b is >= 65 and <= 90) b += 32;
                if (b != target[i]) { equal = false; break; }
            }
            if (equal) { start = first; end = last; return true; }
        }
        return false;
    }

    internal static bool TryGetSni(ReadOnlySpan<byte> tls, out int start, out int end)
    {
        start = end = 0;
        if (tls.Length < 44 || tls[0] != 22 || tls[1] != 3 || tls[2] > 3 || tls[5] != 1) return false;
        var recordEnd = 5 + U16(tls, 3);
        var helloEnd = 9 + (tls[6] << 16 | tls[7] << 8 | tls[8]);
        if (recordEnd > tls.Length || helloEnd > recordEnd || helloEnd < 44) return false;
        tls = tls[..helloEnd];
        var p = 43; // legacy_version + random after handshake header
        var sessionLength = tls[p++];
        if (sessionLength > 32 || p + sessionLength + 2 > tls.Length) return false;
        p += sessionLength;
        var ciphers = U16(tls, p); p += 2;
        if (ciphers < 2 || (ciphers & 1) != 0 || p + ciphers + 1 > tls.Length) return false;
        p += ciphers;
        var compression = tls[p++];
        if (compression == 0 || p + compression + 2 > tls.Length) return false;
        p += compression;
        var extEnd = p + 2 + U16(tls, p); p += 2;
        if (extEnd != tls.Length) return false;
        var found = false;
        while (p < extEnd)
        {
            if (p + 4 > extEnd) return false;
            var type = U16(tls, p); var length = U16(tls, p + 2); p += 4;
            if (p + length > extEnd) return false;
            if (type == 0)
            {
                if (found || length < 5 || U16(tls, p) != length - 2) return false;
                var cursor = p + 2; var namesEnd = p + length;
                while (cursor < namesEnd)
                {
                    if (cursor + 3 > namesEnd) return false;
                    var nameType = tls[cursor]; var size = U16(tls, cursor + 1); cursor += 3;
                    if (cursor + size > namesEnd || size == 0) return false;
                    if (nameType == 0)
                    {
                        if (found || size > 253) return false;
                        var labelLength = 0;
                        foreach (var b in tls.Slice(cursor, size))
                        {
                            if (b == '.') { if (labelLength == 0) return false; labelLength = 0; }
                            else if ((b is >= 65 and <= 90 or >= 97 and <= 122 or >= 48 and <= 57 || b == '-') && ++labelLength <= 63) { }
                            else return false;
                        }
                        if (labelLength == 0) return false;
                        start = cursor; end = cursor + size; found = true;
                    }
                    cursor += size;
                }
            }
            p += length;
        }
        return found;
    }
    private static int U16(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt16BigEndian(data[offset..]);
}
