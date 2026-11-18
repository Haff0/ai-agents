using System.Text.Json;
using System.Text.RegularExpressions;

namespace Hrm.Tests.Docker;

/// <summary>
/// Kiểm tra tĩnh hợp đồng của image/compose Worker (plan 017) khi không có Docker: version CLI ghim, user non-root,
/// không secret trong Dockerfile, volume workspace và secret theo từng CLI chỉ đi vào qua env của Worker.
/// Build image thật được kiểm chứng ở job `docker` trong CI.
/// </summary>
public class WorkerImageContractTests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (
            dir is not null && !File.Exists(Path.Combine(dir.FullName, "AI-Tool-Management.sln"))
        )
            dir = dir.Parent;
        return dir?.FullName
            ?? throw new InvalidOperationException(
                "Không tìm thấy gốc repo (AI-Tool-Management.sln)."
            );
    }

    private static string[] Dockerfile() =>
        File.ReadAllLines(Path.Combine(RepoRoot(), "src", "Hrm.Worker", "Dockerfile"));

    private static IEnumerable<string> Instructions() =>
        Dockerfile().Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith('#'));

    private static string ComposeText() =>
        File.ReadAllText(Path.Combine(RepoRoot(), "docker-compose.yml"));

    /// <summary>Khối của một service trong compose (từ "  name:" tới service/phần kế tiếp ở cùng cấp thụt lề).</summary>
    private static string ServiceBlock(string name)
    {
        var lines = ComposeText().Replace("\r\n", "\n").Split('\n');
        var start = Array.FindIndex(lines, l => l == $"  {name}:");
        Assert.True(start >= 0, $"Không thấy service {name} trong docker-compose.yml");
        var end = start + 1;
        while (end < lines.Length && !Regex.IsMatch(lines[end], @"^(\S|  \S)"))
            end++;
        return string.Join('\n', lines[start..end]);
    }

    [Theory]
    [InlineData("CLAUDE_CODE_VERSION")]
    [InlineData("CODEX_VERSION")]
    [InlineData("GEMINI_CLI_VERSION")]
    public void Dockerfile_CliVersionIsPinnedToExactSemver(string arg)
    {
        var line = Instructions()
            .SingleOrDefault(l => l.StartsWith($"ARG {arg}=", StringComparison.Ordinal));

        Assert.NotNull(line);
        Assert.Matches(@"^ARG \w+=\d+\.\d+\.\d+$", line);
    }

    [Fact]
    public void Dockerfile_InstallsGitAndAllThreeCliWithVersionArgs()
    {
        var text = string.Join('\n', Instructions());

        Assert.Contains("install -y --no-install-recommends git", text);
        Assert.Contains("@anthropic-ai/claude-code@${CLAUDE_CODE_VERSION}", text);
        Assert.Contains("@openai/codex@${CODEX_VERSION}", text);
        Assert.Contains("@google/gemini-cli@${GEMINI_CLI_VERSION}", text);
        Assert.Contains("npm install -g", text);
        Assert.Contains("INSTALL_CLAUDE", text);
        Assert.Contains("INSTALL_CODEX", text);
        Assert.Contains("INSTALL_GEMINI", text);
    }

    [Fact]
    public void Dockerfile_RunsAsNonRootUser()
    {
        var users = Instructions()
            .Where(l => l.StartsWith("USER ", StringComparison.Ordinal))
            .ToList();

        Assert.NotEmpty(users);
        var last = users[^1]["USER ".Length..].Trim();
        Assert.NotEqual("root", last);
        Assert.NotEqual("0", last);
    }

    [Fact]
    public void Dockerfile_ContainsNoSecretNamesOrValues()
    {
        foreach (var line in Instructions())
            Assert.DoesNotMatch(@"(?i)(api_?key|oauth|_token|secret|password)", line);
    }

    [Fact]
    public void Dockerfile_HasNoEntrypoint_SoDockerRunCanExecAnyCommand()
    {
        Assert.DoesNotContain(
            Instructions(),
            l => l.StartsWith("ENTRYPOINT", StringComparison.Ordinal)
        );
        Assert.Contains(
            Instructions(),
            l => l.StartsWith("CMD [\"dotnet\", \"Hrm.Worker.dll\"]", StringComparison.Ordinal)
        );
    }

    [Fact]
    public void Dockerfile_WorkspaceRootIsOwnedByRuntimeUser()
    {
        var text = string.Join('\n', Instructions());

        Assert.Contains("Workspace__RootPath=/workspaces", text);
        Assert.Contains("chown hrm:hrm /workspaces", text);
    }

    [Fact]
    public void Compose_WorkerMountsWorkspacesVolume()
    {
        var worker = ServiceBlock("hrm-worker");

        Assert.Contains("- workspaces:/workspaces", worker);
        Assert.Contains("Workspace__RootPath=/workspaces", worker);
        Assert.Contains("Workspace__RetentionHours=", worker);
        Assert.Matches(
            @"(?m)^volumes:\n(?:  .*\n)*?  workspaces:",
            ComposeText().Replace("\r\n", "\n") + "\n"
        );
    }

    [Theory]
    [InlineData("ANTHROPIC_API_KEY")]
    [InlineData("CLAUDE_CODE_OAUTH_TOKEN")]
    [InlineData("OPENAI_API_KEY")]
    [InlineData("GEMINI_API_KEY")]
    public void Compose_WorkerReceivesCliSecretFromHostEnvironmentOnly(string name)
    {
        var worker = ServiceBlock("hrm-worker");

        // Chỉ được tham chiếu biến môi trường của host/.env, không có giá trị viết cứng.
        Assert.Matches($@"- {name}=\$\{{{name}(:-)?\}}", worker);
    }

    [Theory]
    [InlineData("ANTHROPIC_API_KEY")]
    [InlineData("CLAUDE_CODE_OAUTH_TOKEN")]
    public void Compose_ApiDoesNotGetClaudeCliSecrets(string name)
    {
        Assert.DoesNotContain(name, ServiceBlock("hrm-api"));
    }

    [Fact]
    public void WorkerAppSettings_WhitelistsEachCliCredentialAndEnablesCleanup()
    {
        var path = Path.Combine(RepoRoot(), "src", "Hrm.Worker", "appsettings.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var providers = doc.RootElement.GetProperty("AiCli").GetProperty("Providers");

        string[] Whitelist(string cli) =>
            providers
                .GetProperty(cli)
                .GetProperty("EnvWhitelist")
                .EnumerateArray()
                .Select(e => e.GetString()!)
                .ToArray();

        Assert.Contains("ANTHROPIC_API_KEY", Whitelist("claude"));
        Assert.Contains("CLAUDE_CODE_OAUTH_TOKEN", Whitelist("claude"));
        Assert.Contains("OPENAI_API_KEY", Whitelist("codex"));
        Assert.Contains("GEMINI_API_KEY", Whitelist("gemini"));

        var workspace = doc.RootElement.GetProperty("Workspace");
        Assert.True(workspace.GetProperty("RetentionHours").GetInt32() > 0);
        Assert.True(workspace.GetProperty("CleanupIntervalMinutes").GetInt32() > 0);
    }
}
