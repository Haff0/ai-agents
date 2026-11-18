using System.Globalization;
using System.Text.Json;
using Hrm.Application.Abstractions.Security;
using Hrm.Application.Features.Security;
using Hrm.Application.Features.WorkRequests.Execution;
using Serilog.Events;
using Serilog.Formatting;

namespace Hrm.Infrastructure.Observability;

/// <summary>JSON logs never serialize prompts/CLI output or exception contents.</summary>
public sealed class RedactingJsonFormatter : ITextFormatter
{
    private readonly IOutputRedactor _redactor;

    public RedactingJsonFormatter(IOutputRedactor? redactor = null) =>
        _redactor = redactor ?? new DefaultOutputRedactor();

    public void Format(LogEvent logEvent, TextWriter output)
    {
        var safeProperties = logEvent
            .Properties.Select(p => new LogEventProperty(
                p.Key,
                IsPrivate(p.Key) ? new ScalarValue(SecretRedactor.Mask) : Sanitize(p.Value)
            ))
            .ToArray();
        var safeEvent = new LogEvent(
            logEvent.Timestamp,
            logEvent.Level,
            null,
            logEvent.MessageTemplate,
            safeProperties
        );
        var properties = safeProperties.ToDictionary(
            p => p.Name,
            p => p.Value is ScalarValue scalar ? scalar.Value : p.Value.ToString()
        );
        output.WriteLine(
            JsonSerializer.Serialize(
                new
                {
                    timestamp = logEvent.Timestamp,
                    level = logEvent.Level.ToString(),
                    message = _redactor.Redact(
                        safeEvent.RenderMessage(CultureInfo.InvariantCulture)
                    ),
                    exceptionType = logEvent.Exception?.GetType().Name,
                    properties,
                }
            )
        );
    }

    private LogEventPropertyValue Sanitize(LogEventPropertyValue value) =>
        value switch
        {
            ScalarValue { Value: string text } => new ScalarValue(_redactor.Redact(text)),
            ScalarValue => value,
            SequenceValue sequence => new SequenceValue(sequence.Elements.Select(Sanitize)),
            StructureValue structure => new StructureValue(
                structure.Properties.Select(p => new LogEventProperty(
                    p.Name,
                    IsPrivate(p.Name) ? new ScalarValue(SecretRedactor.Mask) : Sanitize(p.Value)
                )),
                structure.TypeTag
            ),
            DictionaryValue dictionary => new DictionaryValue(
                dictionary.Elements.Select(p => new KeyValuePair<
                    ScalarValue,
                    LogEventPropertyValue
                >(
                    p.Key,
                    IsPrivate(p.Key.Value?.ToString() ?? "")
                        ? new ScalarValue(SecretRedactor.Mask)
                        : Sanitize(p.Value)
                ))
            ),
            _ => new ScalarValue(_redactor.Redact(value.ToString())),
        };

    private static bool IsPrivate(string name)
    {
        var normalized = name.Replace("_", "").Replace("-", "").ToLowerInvariant();
        return normalized
                is "prompt"
                    or "description"
                    or "stdout"
                    or "stderr"
                    or "payload"
                    or "body"
            || new[]
            {
                "apikey",
                "accesstoken",
                "secret",
                "password",
                "authorization",
                "connectionstring",
            }.Any(normalized.Contains);
    }
}
