namespace Hrm.Application.Abstractions.Chat;

public sealed class RocketChatOptions
{
    public const string SectionName = "RocketChat";
    public bool Enabled { get; set; }
    public bool PilotAccepted { get; set; }
    public bool CodeTasksEnabled { get; set; }
    public string ContentKey { get; set; } = "";
    public string AiConnection { get; set; } = "";
    public bool AllowCliBackend { get; set; }
    public RocketChatCliOptions Cli { get; set; } = new();
    public int PollSeconds { get; set; } = 5;
    public int TimeoutSeconds { get; set; } = 60;
    public int MaxContextMessages { get; set; } = 30;
    public int MaxContextTokens { get; set; } = 12000;
    public int MaxOutputTokens { get; set; } = 1000;
    public int MaxInputChars { get; set; } = 12000;
    public int MaxQueue { get; set; } = 100;
    public int RequestsPerWindow { get; set; } = 10;

    /// <summary>Minimum minutes between two notices of the same reason in one thread (why a message was not answered).</summary>
    public int RefusalNoticeMinutes { get; set; } = 10;
    public int RetentionDays { get; set; } = 7;
    public int ReceiptDays { get; set; } = 30;
    public decimal DailyBudgetUsd { get; set; }
    public decimal MaxTurnUsd { get; set; }
    public List<RocketConnection> Connections { get; set; } = [];
}

public sealed class RocketChatCliOptions
{
    public List<string> AllowedClis { get; set; } = [];
    public bool RequireSandbox { get; set; } = true;
}

public sealed class RocketConnection
{
    public Guid TenantId { get; set; }
    public string Id { get; set; } = "";
    public string BaseUrl { get; set; } = "";
    public string AllowedOrigin { get; set; } = "";
    public string UserId { get; set; } = "";
    public string TokenEnv { get; set; } = "";
    public string VerifiedVersion { get; set; } = "";
    public string CapabilityEvidence { get; set; } = "";
    public bool CapabilitiesVerified { get; set; }
    public bool AllowPrivateHost { get; set; }
    public int MaxMessageChars { get; set; } = 2000;
    public int MaxPages { get; set; } = 50;
    public List<string> RoomIds { get; set; } = [];
}
