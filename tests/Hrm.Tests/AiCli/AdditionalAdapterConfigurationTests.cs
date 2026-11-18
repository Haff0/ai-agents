using Hrm.Application.Abstractions.AiCli;
using Hrm.Application.Abstractions.Sandbox;
using Microsoft.Extensions.Configuration;

namespace Hrm.Tests.AiCli;

/// <summary>
/// Plan 039: cấu hình mẫu trong appsettings phải đủ cho 4 adapter bổ sung và không tự vi phạm quy tắc của adapter
/// (ví dụ amazon-q cấm DefaultModel). Không chạy CLI thật.
/// </summary>
public class AdditionalAdapterConfigurationTests
{
    public static IEnumerable<object[]> SampleFiles() =>
        new[]
        {
            new object[] { Path.Combine("src", "Hrm.Api", "appsettings.Development.json") },
            new object[] { Path.Combine("src", "Hrm.Worker", "appsettings.json") },
        };

    public static IEnumerable<object[]> Adapters() =>
        new[]
        {
            new object[] { "aider", "aider" },
            new object[] { "amazon-q", "q" },
            new object[] { "ollama", "ollama" },
            new object[] { "llm", "llm" },
        };

    private static IAiCliAdapter AdapterFor(string cli) =>
        cli switch
        {
            "aider" => new AiderCliAdapter(),
            "amazon-q" => new AmazonQCliAdapter(),
            "ollama" => new OllamaCliAdapter(),
            "llm" => new LlmCliAdapter(),
            _ => throw new ArgumentOutOfRangeException(nameof(cli)),
        };

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (
            dir is not null && !File.Exists(Path.Combine(dir.FullName, "AI-Tool-Management.sln"))
        )
        {
            dir = dir.Parent;
        }

        return dir?.FullName
            ?? throw new InvalidOperationException("Repo root (AI-Tool-Management.sln) not found.");
    }

    private static AiCliOptions Load(string relativePath)
    {
        var configuration = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(RepoRoot(), relativePath), optional: false)
            .Build();
        return configuration.GetSection(AiCliOptions.SectionName).Get<AiCliOptions>()
            ?? new AiCliOptions();
    }

    [Theory]
    [MemberData(nameof(SampleFiles))]
    public void SampleConfig_DeclaresAllFourAdditionalProviders(string file)
    {
        var options = Load(file);

        foreach (var cli in new[] { "aider", "amazon-q", "ollama", "llm" })
        {
            Assert.True(options.Providers.ContainsKey(cli), $"{file} thiếu AiCli:Providers:{cli}");
        }
    }

    [Fact]
    public void WorkerSample_PreservesExistingProviders()
    {
        // appsettings.Development.json của Api chỉ bổ sung (gộp với appsettings.json lúc chạy); Worker thì tự đầy đủ.
        var options = Load(Path.Combine("src", "Hrm.Worker", "appsettings.json"));

        Assert.True(options.Providers.ContainsKey("claude"));
        Assert.True(options.Providers.ContainsKey("codex"));
        Assert.True(options.Providers.ContainsKey("gemini"));
    }

    [Theory]
    [MemberData(nameof(SampleFiles))]
    public void SampleConfig_AdapterBuildsWithSampleOptions_WithoutRequestModel(string file)
    {
        var options = Load(file);

        foreach (var cli in new[] { "aider", "amazon-q", "ollama", "llm" })
        {
            var provider = options.Providers[cli];
            var request = new AiCliRequest(
                cli,
                string.Empty,
                "prompt",
                "/work",
                TimeSpan.FromMinutes(1)
            );

            var invocation = AdapterFor(cli).Build(request, provider);

            Assert.Equal(provider.Executable, invocation.Executable);
        }
    }

    [Theory]
    [MemberData(nameof(Adapters))]
    public void SampleConfig_ExecutableMatchesAdapterDefault(string cli, string executable)
    {
        foreach (var file in SampleFiles().Select(f => (string)f[0]))
        {
            Assert.Equal(executable, Load(file).Providers[cli].Executable);
        }

        // Không cấu hình Executable thì adapter dùng đúng tên lệnh mặc định.
        var request = new AiCliRequest(
            cli,
            cli == "amazon-q" ? string.Empty : "some-model",
            "p",
            "/work",
            TimeSpan.FromMinutes(1)
        );
        Assert.Equal(
            executable,
            AdapterFor(cli).Build(request, new AiCliProviderOptions()).Executable
        );
    }

    [Fact]
    public void WorkerSample_EnvWhitelist_ContainsExpectedCredentials()
    {
        var providers = Load(Path.Combine("src", "Hrm.Worker", "appsettings.json")).Providers;

        Assert.Contains("OPENAI_API_KEY", providers["aider"].EnvWhitelist);
        Assert.Contains("ANTHROPIC_API_KEY", providers["aider"].EnvWhitelist);
        Assert.Contains("AWS_ACCESS_KEY_ID", providers["amazon-q"].EnvWhitelist);
        Assert.Contains("AWS_SECRET_ACCESS_KEY", providers["amazon-q"].EnvWhitelist);
        Assert.Contains("AWS_REGION", providers["amazon-q"].EnvWhitelist);
        Assert.DoesNotContain(
            providers["ollama"].EnvWhitelist,
            n => n.EndsWith("_KEY", StringComparison.Ordinal)
        );
        Assert.Contains("GEMINI_API_KEY", providers["llm"].EnvWhitelist);
        Assert.Equal(string.Empty, providers["amazon-q"].DefaultModel);
    }

    [Fact]
    public void SandboxDefaults_AiderAndLlmReachProviderApis_AmazonQAndOllamaHaveNoDefaultNetwork()
    {
        var options = new SandboxOptions();

        Assert.Equal(new[] { "api.openai.com", "api.anthropic.com" }, options.DomainsFor("aider"));
        Assert.Contains("generativelanguage.googleapis.com", options.DomainsFor("llm"));
        Assert.Empty(options.DomainsFor("amazon-q"));
        Assert.Empty(options.DomainsFor("ollama"));
    }
}
