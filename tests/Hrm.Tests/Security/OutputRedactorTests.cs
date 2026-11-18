using System.Text.Json;
using Hrm.Application.Abstractions.Security;
using Hrm.Application.Features.Security;
using Hrm.Application.Features.WorkRequests.Execution;
using Hrm.Infrastructure.Observability;
using Microsoft.Extensions.Options;
using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace Hrm.Tests.Security;

public sealed class OutputRedactorTests
{
    [Theory]
    [InlineData("AKIAABCDEFGHIJKLMNOP")]
    [InlineData("github_pat_abcdefghijklmnopqrstuvwxyz0123456789abcdef")]
    [InlineData("sk-ant-abcdefghijklmnopqrstuvwxyz012345")]
    [InlineData("eyJabcdefghijklmnop.eyJabcdefghijklmnop.abcdefghijklmno")]
    [InlineData("-----BEGIN PRIVATE KEY-----\nabc\n-----END PRIVATE KEY-----")]
    public void DefaultRedactorMasksAllSharedRuleValues(string secret)
    {
        var output = SecretRedactor.Redact("before " + secret + " after");
        Assert.DoesNotContain(secret, output);
        Assert.Contains(SecretRedactor.Mask, output);
        Assert.Equal(output, SecretRedactor.Redact(output));
    }

    [Fact]
    public void JsonRedactionPreservesStructureAndNumbersIncludingEscapedStrings()
    {
        var redactor = new DefaultOutputRedactor();
        var raw = JsonSerializer.Serialize(
            new
            {
                summary = "Password=hunter123!",
                usage = new { input_tokens = 42 },
                messages = new[] { "-----BEGIN PRIVATE KEY-----\nabc\n-----END PRIVATE KEY-----" },
            }
        );
        var output = OutputSanitizer.RedactJson(raw, redactor);
        using var doc = JsonDocument.Parse(output);
        Assert.Equal(
            42,
            doc.RootElement.GetProperty("usage").GetProperty("input_tokens").GetInt32()
        );
        Assert.DoesNotContain("hunter123", output);
        Assert.DoesNotContain("abc", output);
    }

    [Fact]
    public void CustomRulesAreRedactedEvenIfScannerAllowlistWouldPermitThem()
    {
        var options = new SecretScanOptions
        {
            Rules =
            {
                new() { Id = "internal", Pattern = "internal-[0-9]{8}" },
            },
            Allow = { new() { Path = "**" } },
        };
        var redactor = new DefaultOutputRedactor(Options.Create(options));
        Assert.Equal(SecretRedactor.Mask, redactor.Redact("internal-12345678"));
        using var writer = new StringWriter();
        using var logger = new LoggerConfiguration()
            .WriteTo.Sink(new Sink(writer, new RedactingJsonFormatter(redactor)))
            .CreateLogger();
        logger.Information("Result {Nested}", new { detail = "internal-12345678" });
        logger.Error(new Exception("internal-12345678"), "Failure internal-12345678");
        Assert.DoesNotContain("internal-12345678", writer.ToString());
    }

    private sealed class Sink(TextWriter writer, RedactingJsonFormatter formatter) : ILogEventSink
    {
        public void Emit(LogEvent logEvent) => formatter.Format(logEvent, writer);
    }
}
