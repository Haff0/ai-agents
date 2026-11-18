using System.Text.Json;
using System.Text.Json.Nodes;
using Hrm.Application.Abstractions.Security;
using Hrm.Application.Abstractions.Validation;

namespace Hrm.Application.Features.Security;

public static class OutputSanitizer
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    public static string RedactJson(string text, IOutputRedactor redactor)
    {
        try
        {
            return Scrub(JsonNode.Parse(text))?.ToJsonString() ?? "null";
        }
        catch (JsonException)
        {
            return redactor.Redact(text);
        }

        JsonNode? Scrub(JsonNode? node)
        {
            if (node is JsonValue value && value.TryGetValue<string>(out var str))
                return JsonValue.Create(redactor.Redact(str));
            if (node is JsonObject obj)
            {
                foreach (var key in obj.Select(p => p.Key).ToArray())
                {
                    var original = obj[key];
                    var scrubbed = Scrub(original);
                    if (!ReferenceEquals(original, scrubbed))
                        obj[key] = scrubbed;
                }
            }
            else if (node is JsonArray array)
                for (var i = 0; i < array.Count; i++)
                {
                    var original = array[i];
                    var scrubbed = Scrub(original);
                    if (!ReferenceEquals(original, scrubbed))
                        array[i] = scrubbed;
                }
            return node;
        }
    }

    public static RunResult SanitizeResult(RunResult result, IOutputRedactor redactor) =>
        JsonSerializer.Deserialize<RunResult>(
            RedactJson(JsonSerializer.Serialize(result, JsonOptions), redactor),
            JsonOptions
        )!;
}
