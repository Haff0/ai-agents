using Hrm.Application.Abstractions.Chat;
using Hrm.Infrastructure.Chat.Slack;
using Hrm.Infrastructure.Chat.Teams;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.Chat;

/// <summary>Registers the optional Slack and Teams adapters. A channel that is not enabled gets no adapter at all.</summary>
public static class ChatChannelRegistration
{
    public static IServiceCollection AddChatChannels(
        this IServiceCollection services,
        IConfiguration config
    )
    {
        services
            .AddOptions<SlackChatOptions>()
            .Bind(config.GetSection(SlackChatOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<SlackChatOptions>, SlackOptionsValidator>();
        services
            .AddOptions<TeamsChatOptions>()
            .Bind(config.GetSection(TeamsChatOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<TeamsChatOptions>, TeamsOptionsValidator>();

        // Adapters are always registered; the registry hides any channel whose Enabled flag is off.
        // (Registration cannot read the final configuration: hosts add overrides after services are built.)
        {
            services
                .AddHttpClient(
                    SlackChannelAdapter.ClientName,
                    c => c.Timeout = Timeout.InfiniteTimeSpan
                )
                .ConfigurePrimaryHttpMessageHandler(() =>
                    new HttpClientHandler { AllowAutoRedirect = false }
                );
            services.AddScoped<SlackChannelAdapter>();
            services.AddScoped<IChatChannel>(sp => sp.GetRequiredService<SlackChannelAdapter>());
            services.AddScoped<IChatInboundVerifier>(sp =>
                sp.GetRequiredService<SlackChannelAdapter>()
            );
            services.AddScoped<IChatSecretSource>(sp =>
                sp.GetRequiredService<SlackChannelAdapter>()
            );
        }
        // Teams: same rule as Slack.
        {
            services
                .AddHttpClient(
                    TeamsChannelAdapter.ClientName,
                    c => c.Timeout = Timeout.InfiniteTimeSpan
                )
                .ConfigurePrimaryHttpMessageHandler(() =>
                    new HttpClientHandler { AllowAutoRedirect = false }
                );
            services.AddSingleton<TeamsTokenCache>();
            services.AddScoped<TeamsChannelAdapter>();
            services.AddScoped<IChatChannel>(sp => sp.GetRequiredService<TeamsChannelAdapter>());
            services.AddScoped<IChatInboundVerifier>(sp =>
                sp.GetRequiredService<TeamsChannelAdapter>()
            );
            services.AddScoped<IChatSecretSource>(sp =>
                sp.GetRequiredService<TeamsChannelAdapter>()
            );
        }
        return services;
    }
}

public sealed class SlackOptionsValidator(IConfiguration config)
    : IValidateOptions<SlackChatOptions>
{
    public ValidateOptionsResult Validate(string? name, SlackChatOptions o)
    {
        if (!o.Enabled)
            return ValidateOptionsResult.Success;
        if (!config.GetValue<bool>("RocketChat:Enabled"))
            return ValidateOptionsResult.Fail(
                "Slack requires RocketChat:Enabled because the common Haff settings live there."
            );
        if (
            o.Connections.Count is < 1 or > 10
            || o.Connections.Select(c => c.Id).Distinct(StringComparer.Ordinal).Count()
                != o.Connections.Count
        )
            return ValidateOptionsResult.Fail("Slack connections are invalid.");
        foreach (var c in o.Connections)
            try
            {
                SlackChannelAdapter.Profile(c);
            }
            catch (ChatTransportException ex)
            {
                return ValidateOptionsResult.Fail($"Slack connection '{c.Id}' invalid: {ex.Code}.");
            }
        return ValidateOptionsResult.Success;
    }
}

public sealed class TeamsOptionsValidator(IConfiguration config)
    : IValidateOptions<TeamsChatOptions>
{
    public ValidateOptionsResult Validate(string? name, TeamsChatOptions o)
    {
        if (!o.Enabled)
            return ValidateOptionsResult.Success;
        if (!config.GetValue<bool>("RocketChat:Enabled"))
            return ValidateOptionsResult.Fail(
                "Teams requires RocketChat:Enabled because the common Haff settings live there."
            );
        if (
            o.Connections.Count is < 1 or > 10
            || o.Connections.Select(c => c.Id).Distinct(StringComparer.Ordinal).Count()
                != o.Connections.Count
        )
            return ValidateOptionsResult.Fail("Teams connections are invalid.");
        foreach (var c in o.Connections)
            try
            {
                TeamsChannelAdapter.Profile(c);
            }
            catch (ChatTransportException ex)
            {
                return ValidateOptionsResult.Fail($"Teams connection '{c.Id}' invalid: {ex.Code}.");
            }
        return ValidateOptionsResult.Success;
    }
}
