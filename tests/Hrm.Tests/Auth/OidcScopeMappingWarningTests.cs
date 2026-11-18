using Hrm.Api.Auth;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Hrm.Tests.Auth;

public sealed class OidcScopeMappingWarningTests
{
    [Theory]
    [InlineData(Scopes.Admin, true)]
    [InlineData(Scopes.WorkApprove, true)]
    [InlineData(Scopes.WorkRead, false)]
    public async Task StartupWarningOnlyReportsThatElevatedMappingsExist(string scope, bool warns)
    {
        var logger = new RecordingLogger();
        var service = new OidcScopeMappingWarnings(
            Options.Create(
                new OidcOptions
                {
                    Enabled = true,
                    Providers =
                    [
                        new()
                        {
                            ScopeMappings =
                            [
                                new()
                                {
                                    Claim = "groups",
                                    Value = "sensitive-role-value",
                                    Scopes = [scope],
                                },
                            ],
                        },
                    ],
                }
            ),
            logger
        );
        await service.StartAsync(default);
        Assert.Equal(warns ? 1 : 0, logger.Messages.Count);
        Assert.DoesNotContain("sensitive-role-value", string.Join(";", logger.Messages));
        Assert.DoesNotContain("groups", string.Join(";", logger.Messages));
    }

    private sealed class RecordingLogger : ILogger<OidcScopeMappingWarnings>
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter
        )
        {
            if (logLevel == LogLevel.Warning)
                Messages.Add(formatter(state, exception));
        }
    }
}
