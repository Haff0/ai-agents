using System.Text;
using Hrm.Application.Abstractions.Diagnostics;
using Hrm.Application.Abstractions.Security;
using Hrm.Application.Features.Security;

namespace Hrm.Infrastructure.Diagnostics;

public sealed class SafeRunText(IOutputRedactor redactor, RunDiagnosticsOptions options)
{
    public (string Text, bool Truncated) Prepare(RunCaptureContext context, string text, int limit, bool json = false)
    {
        if (Encoding.UTF8.GetByteCount(text) > options.MaxInputBytes) return ("[content omitted: safe input limit reached]", true);
        var scoped = new ScopedRedactor(redactor, context.SensitiveValues);
        var trimmed = text.TrimStart();
        var structured = json || trimmed.StartsWith('{') || trimmed.StartsWith("[{") || trimmed.StartsWith("[\"") || trimmed.StartsWith("[\n");
        if (structured)
        {
            try { text = ScrubDocument(text, scoped); }
            catch (System.Text.Json.JsonException)
            {
                if (json) return ("[invalid JSON omitted]", true);
                try
                {
                    var output = new StringBuilder(); var count = 0;
                    foreach (var line in text.Split('\n'))
                    {
                        if (string.IsNullOrWhiteSpace(line)) continue;
                        if (++count > 4096) return ("[JSONL omitted: record limit reached]", true);
                        output.AppendLine(ScrubDocument(line, scoped));
                    }
                    text = output.ToString();
                }
                catch (System.Text.Json.JsonException) { return ("[invalid structured output omitted]", true); }
            }
        }
        else text = scoped.Redact(text);
        var bytes = Encoding.UTF8.GetByteCount(text);
        if (bytes <= limit) return (text, false);
        var marker = $"\n[truncated {bytes} bytes before size limit]\n";
        var room = Math.Max(0, (limit - Encoding.UTF8.GetByteCount(marker)) / 2);
        var runes = text.EnumerateRunes().ToArray();
        var head = new StringBuilder(); var tail = new StringBuilder(); var used = 0;
        foreach (var rune in runes) { if (used + rune.Utf8SequenceLength > room) break; head.Append(rune.ToString()); used += rune.Utf8SequenceLength; }
        used = 0;
        var start = runes.Length;
        while (start > 0 && used + runes[start - 1].Utf8SequenceLength <= room) { start--; used += runes[start].Utf8SequenceLength; }
        for (var i = start; i < runes.Length; i++) tail.Append(runes[i].ToString());
        return (head + marker + tail, true);
    }
    private static string ScrubDocument(string text, IOutputRedactor redactor)
    {
        using var document = System.Text.Json.JsonDocument.Parse(text, new() { MaxDepth = 32 });
        using var buffer = new MemoryStream();
        using (var writer = new System.Text.Json.Utf8JsonWriter(buffer)) Scrub(document.RootElement, writer, redactor);
        return Encoding.UTF8.GetString(buffer.ToArray());
    }
    private static void Scrub(System.Text.Json.JsonElement node, System.Text.Json.Utf8JsonWriter writer, IOutputRedactor redactor)
    {
        switch (node.ValueKind)
        {
            case System.Text.Json.JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (var property in node.EnumerateObject()) { writer.WritePropertyName(redactor.Redact(property.Name)); Scrub(property.Value, writer, redactor); }
                writer.WriteEndObject(); break;
            case System.Text.Json.JsonValueKind.Array:
                writer.WriteStartArray(); foreach (var item in node.EnumerateArray()) Scrub(item, writer, redactor); writer.WriteEndArray(); break;
            case System.Text.Json.JsonValueKind.String: writer.WriteStringValue(redactor.Redact(node.GetString())); break;
            default:
                var raw = node.GetRawText(); var redacted = redactor.Redact(raw);
                if (raw == redacted) node.WriteTo(writer); else writer.WriteStringValue(redacted);
                break;
        }
    }
    private sealed class ScopedRedactor(IOutputRedactor inner, IReadOnlyList<string> values) : IOutputRedactor
    {
        public string Redact(string? text)
        {
            text ??= "";
            foreach (var value in values.Where(v => v.Length > 0)) text = text.Replace(value, "[REDACTED]", StringComparison.Ordinal);
            return inner.Redact(text);
        }
    }
}
