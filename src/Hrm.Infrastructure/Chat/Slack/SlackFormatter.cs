using System.Text.RegularExpressions;
using Hrm.Application.Abstractions.Chat;

namespace Hrm.Infrastructure.Chat.Slack;

/// <summary>
/// Slack mrkdwn treats <c>&amp; &lt; &gt;</c> as control characters and <c>&lt;!here&gt;</c>-style tokens as
/// broadcast mentions. Model output is untrusted, so all three are escaped and the plain-text broadcast words are
/// defused. The text is sent with <c>parse=none</c> as well.
/// </summary>
public sealed partial class SlackFormatter : IChatFormatter
{
    private const char ZeroWidthSpace = '​';

    public string Format(string cleanedText)
    {
        var escaped = cleanedText
            .Replace("&", "&amp;", StringComparison.Ordinal)
            .Replace("<", "&lt;", StringComparison.Ordinal)
            .Replace(">", "&gt;", StringComparison.Ordinal);
        return Broadcast().Replace(escaped, "@" + ZeroWidthSpace + "$1");
    }

    /// <summary>Inverse of the three entities Slack applies to inbound text.</summary>
    public static string Unescape(string text) =>
        text.Replace("&lt;", "<", StringComparison.Ordinal)
            .Replace("&gt;", ">", StringComparison.Ordinal)
            .Replace("&amp;", "&", StringComparison.Ordinal);

    [GeneratedRegex(
        @"@(here|channel|everyone)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
    )]
    private static partial Regex Broadcast();
}
