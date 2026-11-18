using Hrm.Application.Abstractions.Chat;

namespace Hrm.Infrastructure.Chat.Teams;

/// <summary>
/// Replies are sent with <c>textFormat: plain</c> and never carry a mention entity, so Teams has nothing active to
/// render. As a second line of defence a zero-width space breaks every <c>&lt;tag&gt;</c> (HTML, <c>&lt;at&gt;</c>
/// mention markup) that model output could contain.
/// </summary>
public sealed class TeamsFormatter : IChatFormatter
{
    private const char ZeroWidthSpace = '​';

    public string Format(string cleanedText) =>
        cleanedText
            .Replace("<", "<" + ZeroWidthSpace, StringComparison.Ordinal)
            .Replace(">", ZeroWidthSpace + ">", StringComparison.Ordinal);
}
