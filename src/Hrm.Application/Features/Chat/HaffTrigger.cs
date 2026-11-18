using System.Text.RegularExpressions;

namespace Hrm.Application.Features.Chat;

public static class HaffTrigger
{
    private static readonly Regex Trigger = new(
        @"\AHey\s+Haff(?:$|[\s,:!?.]+(.*))\z",
        RegexOptions.IgnoreCase
            | RegexOptions.CultureInvariant
            | RegexOptions.Singleline
            | RegexOptions.NonBacktracking
    );

    public static string? Parse(string? text, bool edited = false, bool system = false)
    {
        if (edited || system || string.IsNullOrWhiteSpace(text))
            return null;
        // Never search quoted/code/preview content for a trigger. Only the first user-authored text can activate it.
        var value = text.TrimStart();
        if (value.StartsWith('>') || value.StartsWith('`') || value.StartsWith('~'))
            return null;
        var match = Trigger.Match(value);
        return match.Success ? match.Groups[1].Value.Trim() : null;
    }
}
