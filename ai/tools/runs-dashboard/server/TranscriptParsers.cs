using System.Text.Json;

namespace RunsReader;

public sealed record ParsedTranscriptActivity(
    string Ts, string Ai, string Category, string Tool, string Target, string? Detail = null,
    string? CallId = null, string? SessionId = null, string? Model = null,
    string? HintPath = null, string? Cwd = null, string? Status = null);

/// <summary>Converts provider transcript lines into dashboard activity fields.</summary>
public static class TranscriptParsers
{
    public static IReadOnlyList<ParsedTranscriptActivity> ParseCodex(string line) => Parse(line, "codex", ParseCodexRoot);
    public static IReadOnlyList<ParsedTranscriptActivity> ParseClaude(string line) => Parse(line, "claude", ParseClaudeRoot);
    public static IReadOnlyList<ParsedTranscriptActivity> ParseAntigravity(string line) => Parse(line, "agy", ParseAntigravityRoot);

    private static IReadOnlyList<ParsedTranscriptActivity> Parse(string line, string ai, Func<JsonElement, string, List<ParsedTranscriptActivity>> parser)
    {
        try
        {
            using var document = JsonDocument.Parse(line);
            return parser(document.RootElement, ai);
        }
        catch (JsonException) { return []; }
    }

    private static List<ParsedTranscriptActivity> ParseCodexRoot(JsonElement root, string ai)
    {
        var type = Text(root, "type");
        var item = root.TryGetProperty("item", out var nested) ? nested : root;
        var kind = Text(item, "type");
        var mapped = kind switch
        {
            "command_execution" or "exec_command_begin" => ("shell", "command_execution", First(item, "command", "cmd")),
            "file_change" => ("write", "file_change", First(item, "path", "file_path")),
            "mcp_tool_call" => ("invoke", First(item, "tool", "name"), First(item, "arguments", "input")),
            "web_search" => ("search", "web_search", First(item, "query", "search_query")),
            "function_call" => LegacyCall(item),
            _ => ("", "", "")
        };
        if (mapped.Item1.Length == 0) return [];
        return [Make(root, ai, mapped.Item1, mapped.Item2, mapped.Item3, First(item, "call_id", "id"), null, First(root, "cwd"), First(root, "status"), First(root, "model"), type)];
    }

    private static (string, string, string) LegacyCall(JsonElement item)
    {
        var name = Text(item, "name");
        var input = First(item, "arguments", "input");
        var category = name.Contains("exec", StringComparison.OrdinalIgnoreCase) || name.Contains("command", StringComparison.OrdinalIgnoreCase) ? "shell" : "invoke";
        return (category, name.Length == 0 ? "function_call" : name, input);
    }

    private static List<ParsedTranscriptActivity> ParseClaudeRoot(JsonElement root, string ai)
    {
        if (Text(root, "type") != "assistant" || !root.TryGetProperty("message", out var message) || !message.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Array) return [];
        var result = new List<ParsedTranscriptActivity>();
        foreach (var item in content.EnumerateArray())
        {
            if (Text(item, "type") != "tool_use") continue;
            var tool = Text(item, "name");
            var input = item.TryGetProperty("input", out var inputElement) ? inputElement : item;
            var target = First(input, "file_path", "path", "pattern", "command", "description");
            result.Add(Make(root, ai, ClaudeCategory(tool), tool, target, Text(item, "id"), First(root, "sessionId", "session_id"), First(root, "cwd"), null, First(root, "model"), target));
        }
        return result;
    }

    private static string ClaudeCategory(string tool) => tool switch
    {
        "Read" => "read", "Grep" or "Glob" => "search", "Edit" or "Write" => "write",
        "Bash" or "PowerShell" => "shell", "Agent" => "invoke", _ => "tool"
    };

    private static List<ParsedTranscriptActivity> ParseAntigravityRoot(JsonElement root, string ai)
    {
        var name = First(root, "tool", "name", "tool_name", "toolName");
        if (name.Length == 0) return [];
        var parameters = root.TryGetProperty("parameters", out var p) ? p : root;
        var (category, target) = name.ToLowerInvariant() switch
        {
            "read_file" => ("read", First(parameters, "Path", "path")),
            "write_file" or "edit_file" => ("write", First(parameters, "Path", "path")),
            "run_command" => ("shell", First(parameters, "CommandLine", "commandLine", "command")),
            "invoke_subagent" => ("invoke", First(parameters, "Role", "TypeName", "role")),
            "grep_search" or "find_by_name" => ("search", First(parameters, "Path", "pattern", "query")),
            _ => ("tool", First(parameters, "Path", "CommandLine", "Role", "TypeName"))
        };
        var detail = First(parameters, "CommandLine", "Role", "TypeName", "pattern");
        return [Make(root, ai, category, name, target, First(root, "callId", "call_id", "id"), First(root, "sessionId", "session_id"), First(root, "cwd"), First(root, "status"), First(root, "model"), detail)];
    }

    private static ParsedTranscriptActivity Make(JsonElement root, string ai, string category, string tool, string target, string? callId, string? session, string? cwd, string? status, string? model, string? detail)
    {
        var ts = First(root, "ts", "timestamp", "created_at");
        if (!DateTimeOffset.TryParse(ts, out var parsed)) parsed = DateTimeOffset.UtcNow;
        return new(parsed.ToUniversalTime().ToString("O"), ai, category, tool, Short(target, 200), Short(SecretMasker.Hide(detail ?? ""), 160), Empty(callId), Empty(session), Empty(model), target, Empty(cwd), Empty(status));
    }

    private static string First(JsonElement element, params string[] names)
    {
        foreach (var name in names) if (element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value))
        {
            var text = value.ValueKind == JsonValueKind.String ? value.GetString() : value.ValueKind is JsonValueKind.Object or JsonValueKind.Array ? value.GetRawText() : value.ToString();
            if (!string.IsNullOrWhiteSpace(text)) return text;
        }
        return "";
    }

    private static string Text(JsonElement element, string name) => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) ? value.ToString() : "";
    private static string Short(string value, int length) { var masked = SecretMasker.Hide(value).Replace('\r', ' ').Replace('\n', ' '); return masked.Length <= length ? masked : masked[..length]; }

    private static string? Empty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}
