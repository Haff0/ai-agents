using ConnectAI.Abstractions;
using Hrm.Application.Abstractions.Chat;
using Hrm.Application.Abstractions.Sandbox;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.Chat;

public static class ChatServiceCollectionExtensions
{
    public static IServiceCollection AddRocketChat(
        this IServiceCollection services,
        IConfiguration config
    )
    {
        services
            .AddOptions<RocketChatOptions>()
            .Bind(config.GetSection(RocketChatOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<RocketChatOptions>, ChatOptionsValidator>();
        services
            .AddHttpClient(RocketChatClient.ClientName, c => c.Timeout = Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler(() =>
                new HttpClientHandler { AllowAutoRedirect = false }
            );
        var ai = config["RocketChat:AiConnection"];
        if (!string.IsNullOrWhiteSpace(ai))
            services
                .AddHttpClient("ConnectAI:" + ai, c => c.MaxResponseContentBufferSize = 2_000_000)
                .ConfigurePrimaryHttpMessageHandler(() =>
                    new HttpClientHandler { AllowAutoRedirect = false }
                );
        services.AddScoped<IRocketChatClient, RocketChatClient>();
        services.AddScoped<IChatChannel, RocketChannelAdapter>();
        services.AddScoped<IChatChannelRegistry, ChatChannelRegistry>();
        services.AddScoped<IChatInboundGateway, ChatInboundGateway>();
        services.AddScoped<HttpSupporterResponder>();
        services.AddScoped<CliSupporterResponder>();
        services.AddScoped<ISupporterResponder, ConfiguredSupporterResponder>();
        services.AddSingleton<ChatCliBackendGuard>();
        services.AddHostedService<ChatCliStartupCheck>();
        services.AddSingleton<ChatContentProtector>();
        services.AddScoped<ChatSafety>();
        services.AddScoped<ChatStore>();
        services.AddScoped<ChatAccess>();
        services.AddSingleton<WorkRequestLinks>();
        services.AddScoped<ChatOrchestrator>();
        services.AddScoped<ChatAdminService>();
        services.AddChatChannels(config);
        return services;
    }
}

public sealed class ChatOptionsValidator(IConfiguration config)
    : IValidateOptions<RocketChatOptions>
{
    public ValidateOptionsResult Validate(string? name, RocketChatOptions o)
    {
        if (!o.Enabled)
            return ValidateOptionsResult.Success;
        if (
            o.PollSeconds is < 1 or > 3600
            || o.TimeoutSeconds is < 1 or > 300
            || o.MaxContextMessages is < 1 or > 30
            || o.MaxContextTokens is < 2000 or > 12000
            || o.MaxOutputTokens is < 1 or > 4000
            || o.MaxInputChars is < 1 or > 12000
            || o.MaxQueue is < 1 or > 1000
            || o.RequestsPerWindow is < 1 or > 100
            || o.RefusalNoticeMinutes is < 1 or > 1440
            || o.RetentionDays is < 1 or > 7
            || o.ReceiptDays < 30
            || o.ReceiptDays > 365
            || o.DailyBudgetUsd <= 0
            || o.MaxTurnUsd <= 0
            || o.DailyBudgetUsd < o.MaxTurnUsd
            || o.Connections.Count > 10
            || (o.Connections.Count == 0 && !HasOtherChannelConnections(config))
            || o.Connections.Select(c => c.Id).Distinct(StringComparer.Ordinal).Count()
                != o.Connections.Count
        )
            return ValidateOptionsResult.Fail("RocketChat limits/budget/connections are invalid.");
        try
        {
            if (Convert.FromBase64String(o.ContentKey).Length != 32)
                throw new FormatException();
        }
        catch (FormatException)
        {
            return ValidateOptionsResult.Fail(
                "RocketChat:ContentKey requires a 32-byte base64 key."
            );
        }
        if (
            !Enum.TryParse<AiConnectionKind>(
                config[$"AiConnections:{o.AiConnection}:Kind"] ?? "Http",
                true,
                out var kind
            ) || !Enum.IsDefined(kind)
        )
            return ValidateOptionsResult.Fail(
                "RocketChat requires a configured Http or Cli text connection."
            );
        if (
            kind == AiConnectionKind.Http
            && string.IsNullOrWhiteSpace(config[$"AiConnections:{o.AiConnection}:Provider"])
        )
            return ValidateOptionsResult.Fail(
                "RocketChat requires a configured HTTP text connection."
            );
        if (kind == AiConnectionKind.Cli)
        {
            var connection = config
                .GetSection($"AiConnections:{o.AiConnection}")
                .Get<AiConnectionOptions>()!;
            var clis = config.GetSection(AiCliOptions.SectionName).Get<AiCliOptions>() ?? new();
            var sandbox =
                config.GetSection(SandboxOptions.SectionName).Get<SandboxOptions>() ?? new();
            if (ChatCliBackendGuard.ConfigurationError(o, connection, clis, sandbox) is { } error)
                return ValidateOptionsResult.Fail(error);
        }
        foreach (var c in o.Connections)
        {
            try
            {
                RocketChatClient.RequireProfile(c);
            }
            catch (ChatTransportException)
            {
                return ValidateOptionsResult.Fail(
                    "RocketChat connection capability/origin verification is incomplete."
                );
            }
            if (
                c.TenantId == Guid.Empty
                || !RocketChatClient.ValidId(c.Id)
                || c.Id.Length > 64
                || c.MaxPages is < 1 or > 100
                || c.MaxMessageChars is < 128 or > 10000
                || c.RoomIds.Count is < 1 or > 100
                || c.RoomIds.Any(r => !RocketChatClient.ValidId(r))
            )
                return ValidateOptionsResult.Fail(
                    "RocketChat room/page/message limits are invalid."
                );
        }
        if (o.CodeTasksEnabled && !o.PilotAccepted)
            return ValidateOptionsResult.Fail(
                "RocketChat code tasks require accepted chat pilot evidence."
            );
        return ValidateOptionsResult.Success;
    }

    /// <summary>Haff may run on Slack or Teams only; Rocket.Chat then needs no connection of its own.</summary>
    private static bool HasOtherChannelConnections(IConfiguration config) =>
        (
            config.GetValue<bool>("Slack:Enabled")
            && config.GetSection("Slack:Connections").GetChildren().Any()
        )
        || (
            config.GetValue<bool>("Teams:Enabled")
            && config.GetSection("Teams:Connections").GetChildren().Any()
        );
}
