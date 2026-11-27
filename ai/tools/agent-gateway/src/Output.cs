using System.Text.Json;
using System.Text.Json.Serialization;

namespace AgentGateway;

/// <summary>Every command prints one JSON document on stdout so the calling agent can parse it.</summary>
public static class Output
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static void Write(object value) =>
        Console.Out.WriteLine(JsonSerializer.Serialize(value, Options));

    public static int Error(int exitCode, string message)
    {
        Write(new { ok = false, error = message });
        return exitCode;
    }
}
