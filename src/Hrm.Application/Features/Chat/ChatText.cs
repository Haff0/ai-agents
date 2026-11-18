using System.Text;
using Hrm.Application.Abstractions.Chat;

namespace Hrm.Application.Features.Chat;

public static class ChatText
{
    public const string Identity = "Haff · trợ lý AI";

    public static IReadOnlyList<RocketMessage> Context(
        IEnumerable<RocketMessage> messages,
        string room,
        string root,
        DateTime anchor,
        DateTime reset,
        int maxMessages,
        int maxTokens
    )
    {
        // One UTF-8 byte per token is deliberately conservative for the bounded HTTP text request.
        var budget = maxTokens;
        var result = new List<RocketMessage>();
        foreach (
            var message in messages
                .Where(m =>
                    m.RoomId == room
                    && m.RootId == root
                    && !m.System
                    && m.CreatedUtc <= anchor
                    && m.UpdatedUtc <= anchor
                    && m.CreatedUtc >= reset
                )
                .OrderByDescending(m => m.CreatedUtc)
                .ThenByDescending(m => m.Id, StringComparer.Ordinal)
        )
        {
            var size = Encoding.UTF8.GetByteCount(message.Text) + 128;
            if (result.Count >= maxMessages || size > budget)
                break;
            result.Add(message);
            budget -= size;
        }
        result.Reverse();
        return result;
    }

    public static IReadOnlyList<string> Parts(string text, int maximum)
    {
        if (maximum < 128)
            throw new ArgumentOutOfRangeException(nameof(maximum));
        var chunks = new List<string>();
        var available = maximum - Identity.Length - 80;
        var remaining = text.AsSpan();
        while (!remaining.IsEmpty)
        {
            var length = Math.Min(available, remaining.Length);
            if (length < remaining.Length && char.IsHighSurrogate(remaining[length - 1]))
                length--;
            chunks.Add(remaining[..length].ToString());
            remaining = remaining[length..];
        }
        if (chunks.Count == 0)
            chunks.Add(ChatMessages.AskWhatYouNeed);
        return chunks;
    }
}
