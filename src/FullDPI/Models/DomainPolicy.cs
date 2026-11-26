using System.Globalization;

namespace FullDPI.Models;

public static class DomainPolicy
{
    public static string Normalize(string input)
    {
        var value = input.Trim().TrimEnd('.');
        if (value.StartsWith("*.")) value = value[2..];
        value = new IdnMapping().GetAscii(value).ToLowerInvariant();
        if (value.Length is < 1 or > 253 || value.Split('.').Any(l =>
                l.Length is < 1 or > 63 || l[0] == '-' || l[^1] == '-' ||
                l.Any(c => !(c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-')))
            || System.Net.IPAddress.TryParse(value, out _))
            throw new ArgumentException("Yalnızca alan adı girin; URL, port veya IP adresi kullanmayın.");
        return value;
    }

    public static bool IsWithin(string domain, string parent) =>
        domain == parent || domain.EndsWith("." + parent, StringComparison.Ordinal);

    // GoodbyeDPI has no negative hostname rules. Drop a parent target when even
    // one excluded descendant exists, otherwise that descendant would still match.
    public static string[] Effective(IEnumerable<string> targets, IEnumerable<string> exclusions)
    {
        var deny = exclusions.Select(Normalize).Distinct().ToArray();
        var candidates = targets.Select(Normalize).Distinct()
            .Where(t => !deny.Any(e => IsWithin(t, e) || IsWithin(e, t))).ToArray();
        return candidates.Where(t => !candidates.Any(p => p != t && IsWithin(t, p)))
            .Order(StringComparer.Ordinal).ToArray();
    }
}
