using ConnectAI.DependencyInjection;
using Hrm.Application.Abstractions.AiCli;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Hrm.Tests.AiCli;

public class AiCliServiceCollectionTests
{
    [Fact]
    public void AddAiCli_RegistersOptionsAdaptersAndRunner()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["AiCli:MaxOutputBytes"] = "2048",
                    ["AiCli:Providers:claude:Executable"] = "claude",
                    ["AiCli:Providers:claude:DefaultModel"] = "claude-sonnet-5-5",
                    ["AiCli:Providers:claude:EnvWhitelist:0"] = "ANTHROPIC_API_KEY",
                }
            )
            .Build();

        var services = new ServiceCollection();
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddAiCli(configuration);
        using var provider = services.BuildServiceProvider();

        var options = provider.GetRequiredService<IOptions<AiCliOptions>>().Value;
        Assert.Equal(2048, options.MaxOutputBytes);
        Assert.Equal("claude-sonnet-5-5", options.Providers["claude"].DefaultModel);
        Assert.Equal(new[] { "ANTHROPIC_API_KEY" }, options.Providers["claude"].EnvWhitelist);

        var adapters = provider.GetServices<IAiCliAdapter>().Select(a => a.Name).OrderBy(n => n);
        Assert.Equal(
            new[] { "aider", "amazon-q", "claude", "codex", "gemini", "llm", "ollama" },
            adapters
        );

        var runner = provider.GetRequiredService<IAiCliRunner>();
        Assert.IsType<ProcessAiCliRunner>(runner);
        Assert.Same(runner, provider.GetRequiredService<IAiCliRunner>());
    }
}
