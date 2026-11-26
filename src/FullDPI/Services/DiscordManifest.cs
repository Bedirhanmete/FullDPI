using System.Text.Json;

namespace FullDPI.Services;

internal static class DiscordManifest
{
    internal static void Validate(JsonElement manifest)
    {
        if (manifest.ValueKind != JsonValueKind.Object ||
            !manifest.TryGetProperty("full", out _) ||
            !manifest.TryGetProperty("modules", out var modules) || modules.ValueKind != JsonValueKind.Object ||
            !manifest.TryGetProperty("required_modules", out var required) || required.ValueKind != JsonValueKind.Array ||
            !manifest.TryGetProperty("metadata_version", out var version) || version.ValueKind != JsonValueKind.Number)
            throw new InvalidDataException("Güncelleme yanıtı Discord manifest şemasıyla eşleşmiyor.");
    }
}
