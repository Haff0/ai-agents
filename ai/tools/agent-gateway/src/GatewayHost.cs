using ConnectAI.Abstractions;
using ConnectAI.Cli;
using ConnectAI.DependencyInjection;
using ConnectAI.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace AgentGateway;

public sealed class GatewayConfigException(string message) : Exception(message);

/// <summary>Loads the config file and builds the ConnectAI services the commands share.</summary>
public sealed class GatewayHost : IDisposable
{
    private const string ConfigEnvVar = "AGENT_GATEWAY_CONFIG";
    private const string DefaultConfigName = "gateway.json";

    private readonly ServiceProvider _services;
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(20) };

    private GatewayHost(ServiceProvider services, GatewayOptions options)
    {
        _services = services;
        Options = options;
    }

    public GatewayOptions Options { get; }

    public string StatePath =>
        Options.StateFile.Length > 0 ? Options.StateFile : StateStore.DefaultPath("state.json");

    public string UsagePath =>
        Options.UsageLogFile.Length > 0
            ? Options.UsageLogFile
            : StateStore.DefaultPath("usage.jsonl");

    public IReadOnlyDictionary<string, AiConnectionOptions> Connections =>
        _services.GetRequiredService<IOptions<AiConnectionsOptions>>().Value.Connections;

    public AiConnectionFactory ConnectionFactory =>
        _services.GetRequiredService<AiConnectionFactory>();

    public ComboExecutor Executor =>
        new(
            _services.GetRequiredService<IAiConnectionFactory>(),
            new FreeModelResolver(Connections, _http, TimeProvider.System),
            TimeProvider.System
        );

    public static GatewayHost Build(string? configPath)
    {
        var configuration = new ConfigurationBuilder()
            .AddJsonFile(ResolveConfigPath(configPath), optional: false)
            // ConnectAI reads API keys through IConfiguration, so the key variables must be part of it.
            .AddEnvironmentVariables()
            .Build();
        var options =
            configuration.GetSection("Gateway").Get<GatewayOptions>() ?? new GatewayOptions();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddConnectAI(configuration);
        services.AddAiCli(configuration);
        AddGatewayAdapters(services, options);
        return new GatewayHost(services.BuildServiceProvider(), options);
    }

    private static void AddGatewayAdapters(IServiceCollection services, GatewayOptions options)
    {
        services.AddSingleton<IAiCliAdapter, AgyCliAdapter>();
        services.AddSingleton<IAiCliAdapter, VibeCliAdapter>();
        foreach (var (name, alias) in options.CliAliases)
            services.AddSingleton(CliAliasFactory.Create(name, alias));
    }

    public ComboOptions GetCombo(string name)
    {
        if (Options.Combos.TryGetValue(name, out var combo))
            return combo;
        var known = Options.Combos.Count == 0 ? "none" : string.Join(", ", Options.Combos.Keys);
        throw new GatewayConfigException(
            $"Combo '{name}' is not configured. Known combos: {known}."
        );
    }

    public void Dispose()
    {
        _http.Dispose();
        _services.Dispose();
    }

    private static string ResolveConfigPath(string? explicitPath)
    {
        var candidates = new[]
        {
            explicitPath,
            Environment.GetEnvironmentVariable(ConfigEnvVar),
            Path.Combine(Directory.GetCurrentDirectory(), DefaultConfigName),
            Path.Combine(AppContext.BaseDirectory, DefaultConfigName),
        };
        var found = candidates.FirstOrDefault(p => !string.IsNullOrWhiteSpace(p) && File.Exists(p));
        return found is null
            ? throw new GatewayConfigException(
                $"No config file. Pass --config, set {ConfigEnvVar}, or create {DefaultConfigName}."
            )
            : Path.GetFullPath(found);
    }
}
