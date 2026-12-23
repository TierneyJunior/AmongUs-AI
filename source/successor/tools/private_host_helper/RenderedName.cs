using System;
using System.Text.RegularExpressions;

namespace EHR.PrivateHost;

// Only consumes the label EHR rendered for this recipient. The number in
// front of a meeting name has its own color. Neither is a role assignment.
internal static class RenderedName
{
    private const RegexOptions Flags = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private static readonly Regex Hidden = new(@"<size=\s*0+(?:\.0+)?(?:%|em|px)?\s*>|<alpha=", Flags);
    private static readonly Regex Label = new(
        @"\A(?:<size=[^<>\r\n]{1,16}>[^\r\n]*</size>\r?\n)?" +
        @"<(?:color=)?(?<tone>#[0-9a-f]{6}(?:[0-9a-f]{2})?|black|red)>" +
        @"(?:<#[0-9a-f]{6}ff>(?:1[0-4]|[0-9])</color> )?" +
        // EHR removes a final </color> when nothing follows the name.
        @"(?<value>[^<>\r\n]{1,64})(?:</color>|\z)", Flags);

    internal static bool Readable(string raw) =>
        !string.IsNullOrWhiteSpace(raw) && raw.Length <= 4096 && !Hidden.IsMatch(raw);

    internal static string Tone(string raw, string expected)
    {
        if (!Readable(raw) || string.IsNullOrWhiteSpace(expected) ||
            expected.Length > 32 || expected.Contains('<')) return "";
        var m = Label.Match(raw);
        if (!m.Success || !string.Equals(m.Groups["value"].Value.Trim(), expected, StringComparison.Ordinal))
            return "";
        string tone = m.Groups["tone"].Value.TrimStart('#').ToLowerInvariant();
        if (tone.Length == 8 && !tone.EndsWith("ff", StringComparison.Ordinal)) return "";
        return tone switch { "black" => "000000", "red" => "ff0000", _ => tone[..6] };
    }
}
