using Hrm.Application.Abstractions.AiCli;
using Hrm.Application.Abstractions.Prompts;
using Hrm.Application.Abstractions.Security;
using Hrm.Application.Features.Guardrails;
using Hrm.Application.Features.Security;
using Microsoft.Extensions.Options;

namespace Hrm.Application.Features.Prompts;

public sealed class AgentPrompts : IAgentPrompts
{
    private readonly IPromptTemplateProvider _provider;
    private readonly IPromptRenderer _renderer;
    private readonly IOutputRedactor _redactor;
    private readonly Dictionary<string, AgentProfile> _profiles;
    private readonly HashSet<string> _providersWithExtraArgs;
    public static IAgentPrompts Default { get; } =
        new AgentPrompts(new EmbeddedPromptTemplateProvider(), new PromptRenderer());

    public AgentPrompts(
        IPromptTemplateProvider provider,
        IPromptRenderer renderer,
        IOptions<PromptOptions>? options = null,
        IOutputRedactor? redactor = null,
        IOptions<AiCliOptions>? cliOptions = null
    )
    {
        _providersWithExtraArgs = (cliOptions?.Value.Providers ?? new())
            .Where(p => p.Value.ExtraArgs.Count > 0)
            .Select(p => p.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        _provider = provider;
        _renderer = renderer;
        _redactor = redactor ?? new DefaultOutputRedactor();
        _profiles = (options?.Value.Profiles ?? new()).ToDictionary(
            x => x.Key,
            x => new AgentProfile
            {
                Template = x.Value.Template,
                Model = x.Value.Model,
                TimeoutSeconds = x.Value.TimeoutSeconds,
                AllowedTools = x.Value.AllowedTools?.ToList(),
            },
            StringComparer.Ordinal
        );
    }

    public string EncodeData(string value) =>
        UntrustedData.Encode(_redactor.Redact(UntrustedData.Sanitize(value)));

    public PromptTemplate Get(string role) =>
        role == "context"
            ? _provider.Get("context", "code", 1)
            : _provider.Get(
                role,
                _profiles.GetValueOrDefault(role)?.Template ?? PromptCatalog.DefaultNames[role]
            );

    public RenderedPrompt Render(string role, IReadOnlyDictionary<string, string> variables)
    {
        var template = Get(role);
        var safe = variables.ToDictionary(
            x => x.Key,
            x => _redactor.Redact(UntrustedData.Sanitize(x.Value)),
            StringComparer.Ordinal
        );
        return new(_renderer.Render(template, safe), template.Id, template.Version);
    }

    public AiCliRequest ApplyProfile(string role, RenderedPrompt prompt, AiCliRequest request)
    {
        var profile = _profiles.GetValueOrDefault(role);
        if (
            (profile?.Model is not null || profile?.AllowedTools is not null)
            && _providersWithExtraArgs.Contains(request.Cli)
        )
            throw new InvalidOperationException(
                $"Agent profile {role}: provider ExtraArgs can override model/tool restrictions; remove ExtraArgs first."
            );
        if (
            profile?.Model is { } model
            && !string.Equals(model, request.Model, StringComparison.Ordinal)
        )
            throw new InvalidOperationException(
                $"Agent profile {role} requires a different model from the policy-approved routing decision."
            );
        IReadOnlyList<string>? tools = request.AllowedTools;
        if (profile?.AllowedTools is { } allowed)
        {
            // Only Claude's existing adapter maps AllowedTools. Never silently ignore a configured restriction.
            if (!string.Equals(request.Cli, "claude", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(
                    $"Agent profile {role}: tool allow-list is unsupported for this CLI."
                );
            tools = tools is null
                ? allowed.ToArray()
                : tools.Intersect(allowed, StringComparer.Ordinal).ToArray();
            if (tools.Count == 0)
                throw new InvalidOperationException(
                    $"Agent profile {role}: no allowed tools remain."
                );
        }
        var timeout = profile?.TimeoutSeconds is { } seconds
            ? TimeSpan.FromSeconds(seconds)
            : request.Timeout;
        return request with
        {
            Prompt = prompt.Text,
            Timeout = timeout < request.Timeout ? timeout : request.Timeout,
            AllowedTools = tools,
            PromptTemplateId = prompt.TemplateId,
            PromptTemplateVersion = prompt.TemplateVersion,
        };
    }
}
