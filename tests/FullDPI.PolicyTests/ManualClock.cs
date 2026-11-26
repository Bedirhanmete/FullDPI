internal sealed class ManualClock : TimeProvider
{
    private long timestamp;
    private DateTimeOffset now = new(2026, 11, 7, 0, 0, 0, TimeSpan.Zero);
    public override DateTimeOffset GetUtcNow() => now;
    public override long GetTimestamp() => timestamp;
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    public void Advance(TimeSpan time) { now += time; timestamp += time.Ticks; }
}
