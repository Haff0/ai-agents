using ConnectAI.Cli;

namespace AgentGateway;

/// <summary>Reuses a ConnectAI adapter under another name and adds environment variables, e.g. another CODEX_HOME.</summary>
public sealed class EnvOverlayAdapter(
    string name,
    IAiCliAdapter inner,
    IReadOnlyDictionary<string, string> overlay
) : IAiCliAdapter
{
    public string Name => name;

    public AiCliInvocation Build(AiCliRequest request, AiCliProviderOptions options)
    {
        var invocation = inner.Build(request, options);
        var env = new Dictionary<string, string>(invocation.Env);
        foreach (var (key, value) in overlay)
            env[key] = ExpandPath(value);
        return invocation with { Env = env };
    }

    private static string ExpandPath(string value)
    {
        var expanded = Environment.ExpandEnvironmentVariables(value);
        return expanded.StartsWith("~")
            ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + expanded[1..]
            : expanded;
    }
}

/// <summary>
/// Antigravity CLI: <c>agy --mode plan [--model m] -p "prompt"</c>. The prompt is an argument, not stdin, so it is visible
/// to other local processes and limited by the command-line length. Plan mode keeps the agent from editing files.
/// </summary>
public sealed class AgyCliAdapter : IAiCliAdapter
{
    public string Name => "agy";

    public AiCliInvocation Build(AiCliRequest request, AiCliProviderOptions options)
    {
        if (request.ToolPolicy != AiCliToolPolicy.Default)
            throw new AiCliToolsCannotBeDisabledException(Name);

        var args = new List<string> { "--mode", "plan" };
        var model = string.IsNullOrWhiteSpace(request.Model) ? options.DefaultModel : request.Model;
        if (!string.IsNullOrWhiteSpace(model))
            args.AddRange(new[] { "--model", model });
        args.AddRange(options.ExtraArgs);
        args.AddRange(new[] { "-p", request.Prompt });

        var executable = string.IsNullOrWhiteSpace(options.Executable) ? "agy" : options.Executable;
        return new AiCliInvocation(executable, args, null, new Dictionary<string, string>());
    }
}

/// <summary>
/// Mistral Vibe CLI in headless mode, prompt on stdin. Headless Vibe can read and edit files by default, so every tool
/// is disabled on each run. <c>--max-price 0</c> stops the run once any call has cost money.
/// </summary>
public sealed class VibeCliAdapter : IAiCliAdapter
{
    private const string MaxTurns = "3";

    public string Name => "vibe";

    public AiCliInvocation Build(AiCliRequest request, AiCliProviderOptions options)
    {
        var args = new List<string> { "-p", "--output", "text", "--trust" };
        args.AddRange(new[] { "--max-turns", MaxTurns, "--max-price", "0" });
        var model = string.IsNullOrWhiteSpace(request.Model) ? options.DefaultModel : request.Model;
        if (!string.IsNullOrWhiteSpace(model))
            args.AddRange(new[] { "--model", model });
        args.AddRange(options.ExtraArgs);
        // Added after ExtraArgs so that configuration cannot loosen the tool lock.
        args.AddRange(new[] { "--disabled-tools", "*", "--approval-policy", "ask" });

        var executable = string.IsNullOrWhiteSpace(options.Executable)
            ? "vibe"
            : options.Executable;
        return new AiCliInvocation(
            executable,
            args,
            request.Prompt,
            new Dictionary<string, string>()
        );
    }
}

/// <summary>Builds the aliases declared in <c>Gateway:CliAliases</c> on top of the adapters ConnectAI ships.</summary>
public static class CliAliasFactory
{
    public static IAiCliAdapter Create(string name, CliAliasOptions alias) =>
        new EnvOverlayAdapter(name, CreateBase(name, alias.Base), alias.Env);

    private static IAiCliAdapter CreateBase(string alias, string baseName) =>
        baseName.ToLowerInvariant() switch
        {
            "codex" => new CodexCliAdapter(),
            "claude" => new ClaudeCliAdapter(),
            "gemini" => new GeminiCliAdapter(),
            _ => throw new GatewayConfigException(
                $"Alias '{alias}' has unsupported Base '{baseName}'. Use codex, claude or gemini."
            ),
        };
}
