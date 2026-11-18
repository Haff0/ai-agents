using Hrm.Application.Abstractions.Chat;

namespace Hrm.Infrastructure.Chat;

/// <summary>Only channels that are enabled in configuration are visible; a binding for any other channel never runs.</summary>
public sealed class ChatChannelRegistry : IChatChannelRegistry
{
    private readonly IReadOnlyList<IChatChannel> _channels;

    public ChatChannelRegistry(IEnumerable<IChatChannel> channels)
    {
        _channels = channels.ToArray();
        if (
            _channels.Select(x => x.Kind).Distinct(StringComparer.Ordinal).Count()
            != _channels.Count
        )
            throw new InvalidOperationException("chat.duplicate_channel_adapter");
    }

    public IReadOnlyList<IChatChannel> All => _channels.Where(x => x.Enabled).ToArray();

    public IChatChannel? Find(string? kind) =>
        _channels.FirstOrDefault(x =>
            x.Enabled && string.Equals(x.Kind, kind, StringComparison.Ordinal)
        );
}

/// <summary>Plain text pass-through. Rocket renders markdown and the existing text is already cleaned.</summary>
public sealed class PlainChatFormatter : IChatFormatter
{
    public string Format(string cleanedText) => cleanedText;
}
