using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ConnectAI.Abstractions;
using ConnectAI.Http;
using ConnectAI.Resilience;
using Hrm.Application.Abstractions.Chat;
using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.Security;
using Hrm.Application.Features.Cost;
using Hrm.Application.Features.Prompts;
using Hrm.Application.Features.Security;
using Hrm.Infrastructure.Chat;
using Hrm.Infrastructure.Security;
using Microsoft.Extensions.Options;

namespace Hrm.Tests.HaffSupporterV1;

public sealed class HttpResponderTests
{
    [Fact]
    public async Task Production_HTTP_payload_contains_text_limits_and_no_tools_and_records_usage()
    {
        JsonElement sent = default;
        var calls = 0;
        using var http = new HttpClient(
            new Handler(async req =>
            {
                calls++;
                using var doc = JsonDocument.Parse(await req.Content!.ReadAsStringAsync());
                sent = doc.RootElement.Clone();
                return Json(
                    new
                    {
                        model = "priced-model",
                        choices = new[] { new { message = new { content = "Xin chào" } } },
                        usage = new { prompt_tokens = 120, completion_tokens = 10 },
                    }
                );
            })
        );
        using var harness = new ResponderHarness(http);
        var answer = await harness.Responder.RespondAsync(
            new SupporterInput("Explain without executing", [], null),
            default
        );
        Assert.Equal(1, calls);
        Assert.False(sent.TryGetProperty("tools", out _));
        Assert.False(sent.TryGetProperty("functions", out _));
        Assert.Equal(1000, sent.GetProperty("max_tokens").GetInt32());
        Assert.Contains(
            "no tools",
            sent.GetProperty("messages")[0].GetProperty("content").GetString(),
            StringComparison.OrdinalIgnoreCase
        );
        Assert.Equal(120, answer.InputTokens);
        Assert.Equal(10, answer.OutputTokens);
        Assert.NotNull(answer.CostUsd);
        Assert.Equal(64, answer.PromptHash.Length);
        Assert.Equal("Xin chào", answer.Text);
    }

    [Fact]
    public async Task CLI_connection_is_rejected_before_provider_factory_is_called()
    {
        using var harness = new ResponderHarness(
            new HttpClient(new Handler(_ => throw new InvalidOperationException("must not call")))
        );
        harness.Connection.Kind = AiConnectionKind.Cli;
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            harness.Responder.RespondAsync(new SupporterInput("hello", [], null), default)
        );
        Assert.Equal("chat.http_backend_required", error.Message);
        Assert.Equal(0, harness.Factory.Calls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Unknown_pricing_or_insufficient_reservation_prevents_provider_call(
        bool unknownPrice
    )
    {
        using var harness = new ResponderHarness(
            new HttpClient(new Handler(_ => throw new InvalidOperationException("must not call")))
        );
        if (unknownPrice)
            harness.Connection.Model = "unknown";
        else
            harness.Settings.MaxTurnUsd = 0.000001m;
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            harness.Responder.RespondAsync(new SupporterInput("hello", [], null), default)
        );
        Assert.Equal(0, harness.Factory.Calls);
    }

    [Fact]
    public async Task Provider_failure_reports_circuit_without_retrying_or_exposing_body()
    {
        var calls = 0;
        using var http = new HttpClient(
            new Handler(_ =>
            {
                calls++;
                return Task.FromResult(
                    new HttpResponseMessage(HttpStatusCode.TooManyRequests)
                    {
                        Content = new StringContent("private-provider-body"),
                    }
                );
            })
        );
        using var harness = new ResponderHarness(http);
        await Assert.ThrowsAsync<AiProviderException>(() =>
            harness.Responder.RespondAsync(new SupporterInput("hi", [], null), default)
        );
        Assert.Equal(1, calls);
        Assert.False(harness.Gate.Lease.Success);
        Assert.Equal(AiProviderFailureKind.RateLimited, harness.Gate.Lease.Failure?.Kind);
    }

    [Fact]
    public async Task Known_PAT_value_is_removed_from_prompt_and_output_before_return()
    {
        const string name = "HAFF_RESPONDER_NEW_CASE_ONLY";
        const string token = "fake-pat-known-to-the-host-only";
        var prior = Environment.GetEnvironmentVariable(name);
        Environment.SetEnvironmentVariable(name, token);
        try
        {
            string? sent = null;
            using var http = new HttpClient(
                new Handler(async req =>
                {
                    sent = await req.Content!.ReadAsStringAsync();
                    return Json(
                        new
                        {
                            model = "priced-model",
                            choices = new[]
                            {
                                new { message = new { content = "answer " + token } },
                            },
                            usage = new { prompt_tokens = 10, completion_tokens = 5 },
                        }
                    );
                })
            );
            using var harness = new ResponderHarness(http);
            harness.Settings.Connections.Add(new RocketConnection { TokenEnv = name });
            var answer = await harness.Responder.RespondAsync(
                new SupporterInput("question " + token, [], null),
                default
            );
            Assert.DoesNotContain(token, sent!);
            Assert.DoesNotContain(token, answer.Text);
        }
        finally
        {
            Environment.SetEnvironmentVariable(name, prior);
        }
    }

    [Fact]
    public async Task Cancellation_reaches_HTTP_without_retrying()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var http = new HttpClient(new CancelHandler(entered));
        using var harness = new ResponderHarness(http);
        using var ct = new CancellationTokenSource();
        var task = harness.Responder.RespondAsync(new SupporterInput("hi", [], null), ct.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        ct.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        Assert.Equal(1, harness.Factory.Calls);
        Assert.False(harness.Gate.Lease.Success);
    }

    private static HttpResponseMessage Json(object value) =>
        new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };

    private sealed class ResponderHarness : IDisposable
    {
        private readonly HttpClient _http;
        public RocketChatOptions Settings { get; } =
            new()
            {
                Enabled = true,
                AiConnection = "text",
                MaxTurnUsd = 0.1m,
                DailyBudgetUsd = 1,
            };
        public AiConnectionOptions Connection { get; } =
            new()
            {
                Kind = AiConnectionKind.Http,
                Provider = "openai-compatible",
                Model = "priced-model",
            };
        public Factory Factory { get; }
        public Gate Gate { get; } = new();
        public HttpSupporterResponder Responder { get; }

        public ResponderHarness(HttpClient http)
        {
            _http = http;
            var options = Options.Create(Settings);
            Factory = new Factory(
                new OpenAiClient(
                    http,
                    new() { Model = "priced-model", BaseUrl = "https://provider.example.com/v1" },
                    new HrmAiTextFilter()
                )
            );
            var connections = new AiConnectionsOptions();
            connections.Connections.Add("text", Connection);
            var pricing = new PricingOptions();
            pricing.Models.Add("priced-model", new() { InputPer1M = 1, OutputPer1M = 2 });
            var prices = new CostCalculator(
                Options.Create(pricing),
                Options.Create(new CostOptions())
            );
            var safety = new ChatSafety(
                new DefaultOutputRedactor(),
                new RegexSecretScanner(Options.Create(new SecretScanOptions())),
                options
            );
            Responder = new HttpSupporterResponder(
                options,
                Options.Create(connections),
                Factory,
                AgentPrompts.Default,
                safety,
                prices,
                Gate
            );
        }

        public void Dispose() => _http.Dispose();
    }

    private sealed class Factory(ITextGenerationClient client) : IAiConnectionFactory
    {
        public int Calls { get; private set; }

        public ITextGenerationClient Get(string name)
        {
            Calls++;
            return client;
        }
    }

    private sealed class Gate : IProviderGate
    {
        public Lease Lease { get; } = new();

        public Task<ProviderAdmission> EnterAsync(string cli, CancellationToken ct) =>
            Task.FromResult(new ProviderAdmission(Lease, null));
    }

    private sealed class Lease : IProviderLease
    {
        public bool Success { get; private set; }
        public AiProviderFailure? Failure { get; private set; }

        public void Report(AiProviderFailure? failure, bool succeeded)
        {
            Success = succeeded;
            Failure = failure;
        }

        public void Dispose() { }
    }

    private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> send)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken ct
        ) => send(request);
    }

    private sealed class CancelHandler(TaskCompletionSource entered) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken ct
        )
        {
            entered.SetResult();
            await Task.Delay(Timeout.Infinite, ct);
            throw new InvalidOperationException();
        }
    }
}
