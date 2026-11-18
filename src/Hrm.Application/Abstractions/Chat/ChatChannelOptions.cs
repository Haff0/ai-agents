namespace Hrm.Application.Abstractions.Chat;

/// <summary>
/// Slack settings. Everything here is off by default. Tokens and the signing secret are never configured
/// directly: only the name of the environment variable that holds them.
/// Common Haff settings (budget, quota, retention, AI connection) stay in <see cref="RocketChatOptions"/>.
/// </summary>
public sealed class SlackChatOptions
{
    public const string SectionName = "Slack";
    public bool Enabled { get; set; }
    public bool PilotAccepted { get; set; }
    public List<SlackConnection> Connections { get; set; } = [];
}

public sealed class SlackConnection
{
    public Guid TenantId { get; set; }
    public string Id { get; set; } = "";
    public string TeamId { get; set; } = "";

    /// <summary>Optional: the bot's Slack user id, used to drop its own messages before verification.</summary>
    public string BotUserId { get; set; } = "";
    public string BotTokenEnv { get; set; } = "";
    public string SigningSecretEnv { get; set; } = "";
    public string AppTokenEnv { get; set; } = "";

    /// <summary>Push (Events API over HTTP), Socket (Socket Mode held by the Worker) or Pull (history polling).</summary>
    public string Transport { get; set; } = "Push";
    public string ApiBaseUrl { get; set; } = "https://slack.com/api/";
    public bool AllowCustomApiHost { get; set; }
    public int MaxMessageChars { get; set; } = 3500;
    public int MaxPages { get; set; } = 20;
    public int ReplayWindowSeconds { get; set; } = 300;
    public bool CapabilitiesVerified { get; set; }
    public string CapabilityEvidence { get; set; } = "";
    public List<string> ChannelIds { get; set; } = [];
}

/// <summary>Microsoft Teams settings, off by default. Secrets are referenced by environment variable name only.</summary>
public sealed class TeamsChatOptions
{
    public const string SectionName = "Teams";
    public bool Enabled { get; set; }
    public bool PilotAccepted { get; set; }
    public List<TeamsConnection> Connections { get; set; } = [];
}

public sealed class TeamsConnection
{
    public Guid TenantId { get; set; }
    public string Id { get; set; } = "";

    /// <summary>Microsoft Entra tenant whose users may activate Haff.</summary>
    public string AadTenantId { get; set; } = "";
    public string AppIdEnv { get; set; } = "";
    public string SecretEnv { get; set; } = "";

    /// <summary>Team + channel pairs Haff may serve. A channel id looks like 19:...@thread.tacv2.</summary>
    public List<TeamsRoom> Rooms { get; set; } = [];

    /// <summary>Bot Connector service URL. Replies use the activity's own URL only when it is on the allow list.</summary>
    public string ServiceUrl { get; set; } = "https://smba.trafficmanager.net/teams/";
    public string LoginHost { get; set; } = "https://login.microsoftonline.com";
    public string GraphBaseUrl { get; set; } = "https://graph.microsoft.com/v1.0/";
    public bool AllowCustomHosts { get; set; }
    public int MaxMessageChars { get; set; } = 3500;
    public int MaxPages { get; set; } = 20;
    public bool CapabilitiesVerified { get; set; }
    public string CapabilityEvidence { get; set; } = "";
}

public sealed class TeamsRoom
{
    public string TeamId { get; set; } = "";
    public string ChannelId { get; set; } = "";
}
