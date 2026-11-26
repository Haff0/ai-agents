using ConnectAI.Abstractions;

namespace AgentGateway;

public static class GatewayCli
{
    private const string Usage = """
        agent-gateway <command> [options]

        Commands:
          run       --combo <name> --prompt <text|-> [--prompt-file <path>] [--system <text>] [--model <id>] [--max-tokens <n>] [--sensitivity public|internal|secret]
          fanout    --jobs <file.json> [--max-parallel <1-4>] [--sensitivity ...]   Run independent jobs at once; each job names its own combo.
          serve     [--port <n>]   Stay running on 127.0.0.1 (default 8765) so agents call it over HTTP; token file under %LOCALAPPDATA%/AgentGateway.
          route     --combo <name> [--sensitivity ...]   Preview order, policy and health of the steps; calls no provider.
          validate                     Check connections, combos and policy.
          status                       List open circuits and today's call counts.

        --sensitivity says what the prompt contains. Default comes from Gateway:Policy:DefaultSensitivity (Internal).
        A prompt that looks like it carries a credential is raised to Secret automatically.
        Common option: --config <path> (else AGENT_GATEWAY_CONFIG, ./gateway.json, next to the executable).
        Output is one JSON document on stdout.
        Exit codes: 0 ok, 1 every step failed, 2 bad config or arguments, 3 blocked by policy (nothing was sent).
        """;

    public static async Task<int> RunAsync(string[] args)
    {
        var parsed = ParsedArgs.Parse(args);
        if (parsed.Command is null or "help")
        {
            Console.Out.WriteLine(Usage);
            return Commands.ExitOk;
        }

        using var cancel = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cancel.Cancel();
        };

        try
        {
            using var host = GatewayHost.Build(parsed.Get("config"));
            return await DispatchAsync(parsed, host, cancel.Token);
        }
        catch (GatewayConfigException ex)
        {
            return Output.Error(Commands.ExitBadConfig, ex.Message);
        }
    }

    private static async Task<int> DispatchAsync(
        ParsedArgs parsed,
        GatewayHost host,
        CancellationToken ct
    )
    {
        switch (parsed.Command)
        {
            case "validate":
                return Commands.Validate(host);
            case "status":
                return Commands.Status(host);
            case "route":
                return Commands.Route(host, Require(parsed, "combo"), SensitivityOf(parsed, host));
            case "fanout":
                return await Fanout.RunAsync(
                    host,
                    Require(parsed, "jobs"),
                    int.TryParse(parsed.Get("max-parallel"), out var parallel) ? parallel : null,
                    SensitivityOf(parsed, host),
                    ct
                );
            case "serve":
                return await Server.RunAsync(
                    host,
                    int.TryParse(
                        parsed.Get("port") ?? Environment.GetEnvironmentVariable("AGENT_GATEWAY_PORT"),
                        out var port
                    )
                        ? port
                        : Server.DefaultPort,
                    SensitivityOf(parsed, host),
                    ct
                );
            case "run":
                return await Commands.RunAsync(
                    host,
                    Require(parsed, "combo"),
                    await BuildRequestAsync(parsed),
                    SensitivityOf(parsed, host),
                    ct
                );
            default:
                return Output.Error(Commands.ExitBadConfig, $"Unknown command '{parsed.Command}'.");
        }
    }

    private static Sensitivity SensitivityOf(ParsedArgs parsed, GatewayHost host)
    {
        var text = parsed.Get("sensitivity");
        if (text is null)
            return host.Options.Policy.DefaultSensitivity;
        return Enum.TryParse<Sensitivity>(text, ignoreCase: true, out var value)
            ? value
            : throw new GatewayConfigException(
                $"--sensitivity must be public, internal or secret, not '{text}'."
            );
    }

    private static string Require(ParsedArgs parsed, string name) =>
        parsed.Get(name) ?? throw new GatewayConfigException($"Missing --{name}.");

    private static async Task<AiTextRequest> BuildRequestAsync(ParsedArgs parsed)
    {
        var prompt = await ReadPromptAsync(parsed);
        return new AiTextRequest(
            prompt,
            parsed.Get("system"),
            parsed.Get("model"),
            int.TryParse(parsed.Get("max-tokens"), out var max) ? max : null
        );
    }

    private static async Task<string> ReadPromptAsync(ParsedArgs parsed)
    {
        if (parsed.Get("prompt-file") is { } path)
            return await File.ReadAllTextAsync(path);
        var prompt = Require(parsed, "prompt");
        return prompt == "-" ? await Console.In.ReadToEndAsync() : prompt;
    }
}
