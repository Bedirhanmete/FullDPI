using System.Buffers.Binary;

namespace FullDPI.Services;

internal sealed class DnsResponseCache
{
    private sealed record Entry(byte[] Response, DnsWire.Record[] Records, long Timestamp, uint Lifetime, LinkedListNode<string> Node);
    private readonly Dictionary<string, Entry> entries = new(StringComparer.Ordinal);
    private readonly LinkedList<string> order = new();
    private readonly TimeProvider clock;
    private readonly int capacity;
    private readonly object gate = new();
    private const int ByteBudget = 1024 * 1024;
    private int bytes;
    public DnsResponseCache(int capacity = 128, TimeProvider? clock = null)
    { this.capacity = Math.Max(1, capacity); this.clock = clock ?? TimeProvider.System; }
    private static string Key(byte[] query) => Convert.ToBase64String(query, 2, query.Length - 2);
    public bool TryGet(byte[] query, out byte[] response)
    {
        response = [];
        if (query.Length < 12) return false;
        lock (gate)
        {
            var key = Key(query);
            if (!entries.TryGetValue(key, out var entry)) return false;
            var age = (uint)Math.Max(0, clock.GetElapsedTime(entry.Timestamp).TotalSeconds);
            if (age >= entry.Lifetime) { Remove(key); return false; }
            response = (byte[])entry.Response.Clone();
            response[0] = query[0]; response[1] = query[1];
            foreach (var record in entry.Records)
                BinaryPrimitives.WriteUInt32BigEndian(response.AsSpan(record.TtlOffset), record.Ttl > age ? record.Ttl - age : 0);
            return true;
        }
    }
    public void Store(byte[] query, byte[] response)
    {
        if (query.Length < 12 || response.Length is < 12 or > 16384 ||
            (response[3] & 15) != 0 || (response[2] & 2) != 0 || BinaryPrimitives.ReadUInt16BigEndian(response.AsSpan(6)) == 0) return;
        try
        {
            var copy = DnsWire.ValidateResponse(query, (byte[])response.Clone());
            var records = DnsWire.Records(copy).Where(r => r.Type != 41).ToArray();
            if (records.Length == 0) return;
            var lifetime = Math.Min(records.Min(r => r.Ttl), 120u);
            if (lifetime == 0) return;
            lock (gate)
            {
                var key = Key(query);
                Remove(key);
                while (entries.Count >= capacity || bytes + copy.Length > ByteBudget)
                { if (order.First == null) return; Remove(order.First.Value); }
                var node = order.AddLast(key);
                entries[key] = new Entry(copy, records, clock.GetTimestamp(), lifetime, node);
                bytes += copy.Length;
            }
        }
        catch (InvalidDataException) { /* Uncacheable packets are still served by the resolver. */ }
    }
    private void Remove(string key)
    {
        if (!entries.Remove(key, out var entry)) return;
        order.Remove(entry.Node); bytes -= entry.Response.Length;
    }
}
