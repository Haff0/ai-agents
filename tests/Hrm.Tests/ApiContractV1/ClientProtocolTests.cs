using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Hrm.Cli.Client;
using Hrm.Contracts.Api;
using Hrm.Contracts.WorkRequests;
using Hrm.Tests.Cli;
using Hrm.Tests.Workspace;

namespace Hrm.Tests.ApiContractV1;

public sealed class ClientProtocolTests
{
    [Fact]
    public async Task Aitask_status_uses_v1_and_displays_machine_code_and_trace_for_missing_id()
    {
        using var handler = new Probe(_ =>
            Problem(HttpStatusCode.NotFound, ErrorCodes.WorkRequestNotFound)
        );
        using var http = new HttpClient(handler);
        var harness = new CliHarness(new Uri("https://example.invalid/proxy/"), http);
        var result = await harness.RunAsync("status", Guid.NewGuid().ToString());
        Assert.Contains("work_request.not_found", result.Err);
        Assert.Contains("traceId=client-trace", result.Err);
        Assert.StartsWith("/proxy/api/v1/work-requests/", handler.Url!.AbsolutePath);
        Assert.DoesNotContain(CliHarness.ApiKey, result.All);
    }

    [Fact]
    public async Task Cursor_list_is_encoded_and_default_CLI_json_keeps_next_cursor()
    {
        using var handler = new Probe(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(new PagedResult<WorkRequestSummary>([], "opaque-next")),
        });
        using var http = new HttpClient(handler);
        var harness = new CliHarness(new Uri("https://example.invalid/"), http);
        var result = await harness.RunAsync(
            "list",
            "--cursor",
            "opaque+/=",
            "--limit",
            "7",
            "--json"
        );
        Assert.Equal(0, result.Code);
        Assert.Contains("nextCursor", result.Out);
        Assert.Equal("/api/v1/work-requests", handler.Url!.AbsolutePath);
        Assert.Contains("limit=7", handler.Url.Query);
        Assert.Contains("opaque%2B%2F%3D", handler.Url.OriginalString);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("<html>proxy failure</html>")]
    [InlineData("{\"errors\":{\"field\":[22,true,null]}}")]
    public async Task Older_or_malformed_problem_body_has_safe_fallback(string body)
    {
        using var handler = new Probe(_ =>
            new(HttpStatusCode.BadRequest) { Content = new StringContent(body) }
        );
        using var http = new HttpClient(handler);
        var client = new AitaskClient(http, new Uri("https://example.invalid/"), "fixture-token");
        var result = await client.GetAsync(Guid.NewGuid(), default);
        Assert.Equal(ApiErrorKind.BadRequest, result.Error!.Kind);
        Assert.Null(result.Error.ErrorCode);
    }

    [Fact]
    public async Task Structured_error_redacts_configured_credential_before_truncating_human_detail()
    {
        var key = new string('x', 350);
        using var handler = new Probe(_ =>
            new(HttpStatusCode.Conflict)
            {
                Content = JsonContent.Create(
                    new
                    {
                        title = "Conflict",
                        detail = key,
                        errorCode = ErrorCodes.Conflict,
                        traceId = "client-trace",
                    }
                ),
            }
        );
        using var http = new HttpClient(handler);
        var error = (
            await new AitaskClient(http, new Uri("https://example.invalid/"), key).GetAsync(
                Guid.NewGuid(),
                default
            )
        ).Error!;
        Assert.Contains("[REDACTED]", error.Message);
        Assert.DoesNotContain(new string('x', 100), error.Message);
        Assert.Equal(ErrorCodes.Conflict, error.ErrorCode);
        Assert.Equal("client-trace", error.TraceId);
    }

    [Fact]
    public async Task Generated_TypeScript_client_preserves_prefix_cursor_headers_and_coded_errors_without_network()
    {
        using var temp = new TempDir();
        var compile = await ContractToolSupport.RunAsync(
            Path.Combine(ContractToolSupport.Root, "clients/typescript/node_modules/.bin/tsc"),
            "--project",
            "clients/typescript/tsconfig.json",
            "--noEmit",
            "false",
            "--outDir",
            temp.Path
        );
        Assert.True(compile.Exit == 0, compile.Output);
        await File.WriteAllTextAsync(temp.Sub("package.json"), "{\"type\":\"module\"}");
        var module = new Uri(temp.Sub("api.js")).AbsoluteUri;
        var script =
            "import assert from 'node:assert/strict'; import {HrmApiClient,HrmApiError} from '"
            + module
            + "';\n"
            + """
                let calls = 0;
                const transport = async (url, options) => {
                  calls++;
                  assert.equal(url.origin, 'https://example.invalid');
                  assert.equal(url.pathname, '/proxy/api/v1/work-requests');
                  assert.equal(url.searchParams.get('cursor'), 'opaque+/=');
                  assert.equal(options.headers.get('X-Api-Key'), 'fixture-token');
                  assert.equal(options.redirect, 'error');
                  if (calls === 1) return new Response(JSON.stringify({items:[], nextCursor:'next'}), {status:200, headers:{'Content-Type':'application/json'}});
                  return new Response(JSON.stringify({title:'fixture-token failure', errorCode:'work_request.not_found', traceId:'browser-trace'}), {status:404, headers:{'Content-Type':'application/problem+json'}});
                };
                const client = new HrmApiClient('https://example.invalid/proxy/', () => 'fixture-token', transport);
                const input = {path:{}, query:{limit:1, cursor:'opaque+/='}};
                assert.equal((await client.request('GET /api/v1/work-requests', input)).nextCursor, 'next');
                try { await client.request('GET /api/v1/work-requests', input); assert.fail('expected HTTP error'); }
                catch (error) { assert(error instanceof HrmApiError); assert.equal(error.errorCode,'work_request.not_found'); assert.equal(error.traceId,'browser-trace'); assert(!error.message.includes('fixture-token')); }
                assert.equal(calls, 2);
                """;
        var result = await ContractToolSupport.RunAsync(
            "node",
            "--input-type=module",
            "--eval",
            script
        );
        Assert.True(result.Exit == 0, result.Output);
    }

    private static HttpResponseMessage Problem(HttpStatusCode status, string code) =>
        new(status)
        {
            Content = JsonContent.Create(
                new
                {
                    type = "urn:test:problem",
                    title = "Request rejected",
                    status = (int)status,
                    errorCode = code,
                    traceId = "client-trace",
                }
            ),
        };

    private sealed class Probe(Func<HttpRequestMessage, HttpResponseMessage> response)
        : HttpMessageHandler
    {
        public Uri? Url { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken ct
        )
        {
            Url = request.RequestUri;
            return Task.FromResult(response(request));
        }
    }
}
