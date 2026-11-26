using System.Net.NetworkInformation;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FullDPI.Models;

namespace FullDPI.Services;

internal sealed class EngineProfileHistory(string path, TimeProvider? clock = null)
{
    private sealed record Saved(string Network, string Profile, DateTimeOffset VerifiedAt);
    private readonly TimeProvider clock = clock ?? TimeProvider.System;
    internal static string NetworkKey(SessionState state)
    {
        // Gateways are the stable part of a network identity; NIC ids and DNS servers change too often to key on.
        var gateways = new List<string>();
        try {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up))
                gateways.AddRange(nic.GetIPProperties().GatewayAddresses.Select(g => g.Address.ToString()));
        } catch (NetworkInformationException) { }
        var input = "performance-v2|" + string.Join(',', gateways.Distinct().Order()) + "|" + state.Provider + "|" + string.Join(',', state.Domains.Order());
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(input)));
    }
    private List<Saved> Read()
    {
        try {
            if (new FileInfo(path).Length > 16384) return [];
            return JsonSerializer.Deserialize<List<Saved>>(File.ReadAllText(path)) ?? [];
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return []; }
    }
    internal string? Find(string key) => Read().FirstOrDefault(s => s.Network == key &&
        s.VerifiedAt <= clock.GetUtcNow() && clock.GetUtcNow() - s.VerifiedAt < TimeSpan.FromDays(7) &&
        EngineProfiles.Known.Contains(s.Profile) && s.Profile != "Auto")?.Profile;
    internal void Save(string key, string profile)
    {
        if (!EngineProfiles.Known.Contains(profile) || profile == "Auto") return;
        try {
            var list = Read().Where(s => s.Network != key).Prepend(new Saved(key, profile, clock.GetUtcNow())).Take(8).ToList();
            File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(list)); File.Move(path + ".tmp", path, true);
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { SystemPolicy.Log("Profil geçmişi: " + ex.Message); }
    }
}
