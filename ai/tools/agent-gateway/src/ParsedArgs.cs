namespace AgentGateway;

/// <summary>Minimal parser: first token is the command, the rest are <c>--name value</c> pairs.</summary>
public sealed class ParsedArgs
{
    private readonly Dictionary<string, string> _options = new(StringComparer.OrdinalIgnoreCase);

    public string? Command { get; private init; }

    public string? Get(string name) => _options.GetValueOrDefault(name);

    public static ParsedArgs Parse(string[] args)
    {
        var parsed = new ParsedArgs { Command = args.FirstOrDefault(a => !a.StartsWith("--")) };
        for (var i = 0; i < args.Length; i++)
        {
            if (!args[i].StartsWith("--"))
                continue;
            var hasValue = i + 1 < args.Length && !args[i + 1].StartsWith("--");
            parsed._options[args[i][2..]] = hasValue ? args[++i] : "true";
        }
        return parsed;
    }
}
