namespace FullDPI.Services;

/// <summary>Persistent UI options; unchanged installations keep the verified CLI engine.</summary>
public sealed class PacketSettings
{
    public bool BlockQuic { get; set; }
    public bool Reverse { get; set; } = true;
    public bool FakeTcp { get; set; } = true;
    public bool BadChecksum { get; set; } = true;
    public bool FakeVoice { get; set; }
    public string VoiceServerAddresses { get; set; } = "";
    internal PacketOptions Options(int ttl) => new() {
        BlockQuic = BlockQuic, Reverse = Reverse, FakeTcp = FakeTcp, BadChecksum = BadChecksum,
        FakeTtl = checked((byte)ttl), FakeVoice = FakeVoice,
        VoiceServerAddresses = VoiceServerAddresses.Split([',', ';', ' ', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Distinct().ToArray()
    };
}
