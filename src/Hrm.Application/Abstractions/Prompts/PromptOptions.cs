namespace Hrm.Application.Abstractions.Prompts;

public sealed class PromptOptions
{
    public const string SectionName = "Prompts";
    public string Path { get; set; } = "prompts";
    public Dictionary<string, int> Active { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, AgentProfile> Profiles { get; set; } = new(StringComparer.Ordinal);
}

/// <summary>Restrictions applied after routing. Null values inherit existing execution policy.</summary>
public sealed class AgentProfile
{
    public string? Template { get; set; }
    public string? Model { get; set; }
    public int? TimeoutSeconds { get; set; }
    public List<string>? AllowedTools { get; set; }
}
