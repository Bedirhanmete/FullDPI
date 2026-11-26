using System.Text;
using System.Text.RegularExpressions;

namespace FullDPI.Services;

internal static class DiscordUpdateRequest
{
    internal static string ClientVersion(string text)
    {
        var matches = Regex.Matches(text, @"client_version=(\d{1,10})(?=[&\s""']|$)", RegexOptions.CultureInvariant);
        return matches.Count > 0 ? matches[^1].Groups[1].Value : "0";
    }
    internal static Uri ManifestUri()
    {
        var version = "0";
        try {
            var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "discord", "logs", "Discord_updater_rCURRENT.log");
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (file.Length > 65536) file.Seek(-65536, SeekOrigin.End);
            using var reader = new StreamReader(file, Encoding.UTF8);
            version = ClientVersion(reader.ReadToEnd());
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        // Use a fresh diagnostic ID; never copy the user's Discord installation identifier.
        return new Uri("https://updates.discord.com/distributions/app/manifests/latest?channel=stable&platform=win&arch=x64&platform_version="
            + Environment.OSVersion.Version.ToString(3) + "&client_version=" + version + "&install_id=" + Guid.NewGuid().ToString());
    }
}
