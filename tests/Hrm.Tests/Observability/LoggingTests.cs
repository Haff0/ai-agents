using System.Text.Json;
using Hrm.Infrastructure.Observability;
using Serilog.Events;
using Serilog.Parsing;

namespace Hrm.Tests.Observability;

public sealed class LoggingTests
{
    [Fact]
    public void JsonLogsRetainCorrelationAndNumbers_WithoutPromptsKeysOrExceptionContents()
    {
        var properties = new[]
        {
            new LogEventProperty("Prompt", new ScalarValue("private source content")),
            new LogEventProperty("ApiKey", new ScalarValue("arbitrary-provider-credential")),
            new LogEventProperty("CorrelationId", new ScalarValue("cost-007")),
            new LogEventProperty("InputTokens", new ScalarValue(123)),
            new LogEventProperty("Details", new ScalarValue("password=secret-password-value")),
        };
        var entry = new LogEvent(
            DateTimeOffset.UtcNow,
            LogEventLevel.Error,
            new Exception("private exception content"),
            new MessageTemplateParser().Parse("Run {Prompt} {ApiKey} {Details}"),
            properties
        );
        var writer = new StringWriter();
        new RedactingJsonFormatter().Format(entry, writer);
        var text = writer.ToString();
        using var json = JsonDocument.Parse(text);
        Assert.Equal(
            "cost-007",
            json.RootElement.GetProperty("properties").GetProperty("CorrelationId").GetString()
        );
        Assert.Equal(
            123,
            json.RootElement.GetProperty("properties").GetProperty("InputTokens").GetInt32()
        );
        foreach (
            var secret in new[]
            {
                "private source content",
                "arbitrary-provider-credential",
                "secret-password-value",
                "private exception content",
            }
        )
            Assert.DoesNotContain(secret, text);
    }
}
