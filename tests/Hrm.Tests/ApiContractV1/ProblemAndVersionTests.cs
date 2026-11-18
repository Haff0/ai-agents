using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Hrm.Contracts.Api;
using Hrm.Tests.Tenancy;

namespace Hrm.Tests.ApiContractV1;

public sealed class ProblemAndVersionTests : IClassFixture<ContractApiFixture>
{
    private readonly ContractApiFixture _factory;

    public ProblemAndVersionTests(ContractApiFixture factory) => _factory = factory;

    [Theory]
    [InlineData("/api/work-requests", true)]
    [InlineData("/api/v1/work-requests", false)]
    [InlineData("/api/v1.0/work-requests", false)]
    public async Task Legacy_alias_still_works_and_only_alias_has_announced_deprecation_headers(
        string path,
        bool legacy
    )
    {
        using var client = _factory.Client();
        using var response = await client.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(legacy, response.Headers.Contains("Deprecation"));
        Assert.Equal(legacy, response.Headers.Contains("Sunset"));
        Assert.Equal("1", response.Headers.GetValues("X-Hrm-Contract-Version").Single());
        if (legacy)
        {
            Assert.Equal("@1792454400", response.Headers.GetValues("Deprecation").Single());
            Assert.Contains("deprecation", string.Join(' ', response.Headers.GetValues("Link")));
        }
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(body.TryGetProperty(legacy ? "total" : "nextCursor", out _));
    }

    [Theory]
    [InlineData("/api/work-requests/")]
    [InlineData("/api/v1/work-requests/")]
    public async Task Unauthenticated_errors_use_problem_JSON_regardless_of_accept_header(
        string path
    )
    {
        using var client = _factory.Client(null);
        client.DefaultRequestHeaders.Accept.ParseAdd("text/plain");
        using var response = await client.GetAsync(path + Guid.NewGuid());
        await ContractProblemAssertions.ReadAsync(response, 401, ErrorCodes.AuthenticationRequired);
        Assert.Contains("ApiKey", response.Headers.WwwAuthenticate.Select(h => h.Scheme));
    }

    [Fact]
    public async Task Missing_scope_has_same_standard_problem_and_preserves_denial()
    {
        using var client = _factory.Client(TenancyApiFactory.Legacy);
        await ContractProblemAssertions.ReadAsync(
            await client.GetAsync("/api/v1/projects"),
            403,
            ErrorCodes.Forbidden
        );
    }

    [Theory]
    [InlineData("application/json", "{\"title\":null,\"description\":null}", 400)]
    [InlineData("application/json", "{", 400)]
    [InlineData("text/plain", "plain text", 415)]
    public async Task Body_binding_and_media_errors_are_normalized(
        string media,
        string content,
        int status
    )
    {
        using var client = _factory.Client();
        client.DefaultRequestHeaders.Accept.ParseAdd("text/plain");
        using var response = await client.PostAsync(
            "/api/v1/work-requests",
            new StringContent(content, Encoding.UTF8, media)
        );
        await ContractProblemAssertions.ReadAsync(
            response,
            status,
            status == 415 ? ErrorCodes.UnsupportedMediaType : ErrorCodes.ValidationFailed
        );
    }

    [Theory]
    [InlineData("/api/v1/not-a-resource", ErrorCodes.NotFound)]
    [InlineData(
        "/api/v1/work-requests/00000000-0000-0000-0000-000000000001",
        ErrorCodes.WorkRequestNotFound
    )]
    public async Task Unmatched_and_invisible_resources_have_coded_404(string path, string code)
    {
        using var client = _factory.Client();
        await ContractProblemAssertions.ReadAsync(await client.GetAsync(path), 404, code);
    }

    [Theory]
    [InlineData(422, ErrorCodes.Unprocessable)]
    [InlineData(500, ErrorCodes.InternalError)]
    public async Task Unhandled_failures_have_standard_body_without_internal_exception_text(
        int status,
        string code
    )
    {
        using var factory = new ContractApiFixture { QueryFailure = status };
        using var client = factory.Client();
        var body = await ContractProblemAssertions.ReadAsync(
            await client.GetAsync("/api/v1/work-requests/" + Guid.NewGuid()),
            status,
            code
        );
        Assert.DoesNotContain("fixture-secret", body.GetRawText());
        Assert.DoesNotContain("stack", body.GetRawText(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Exception", body.GetRawText());
    }

    [Fact]
    public async Task Rate_rejection_uses_problem_with_retry_after()
    {
        using var factory = new ContractApiFixture { RateLimit = 1 };
        using var client = factory.Client();
        await client.GetAsync("/api/v1/work-requests/" + Guid.NewGuid());
        var response = await client.GetAsync("/api/v1/work-requests/" + Guid.NewGuid());
        await ContractProblemAssertions.ReadAsync(response, 429, ErrorCodes.RateLimited);
        Assert.NotNull(response.Headers.RetryAfter);
    }

    [Fact]
    public async Task Unsupported_version_and_method_are_coded_errors()
    {
        using var client = _factory.Client();
        await ContractProblemAssertions.ReadAsync(
            await client.GetAsync("/api/v2/work-requests"),
            404,
            ErrorCodes.UnsupportedApiVersion
        );
        await ContractProblemAssertions.ReadAsync(
            await client.PostAsync("/api/v1/version", null),
            405,
            ErrorCodes.MethodNotAllowed
        );
    }

    [Fact]
    public async Task Lifecycle_conflict_keeps_work_request_error_code()
    {
        var project = await _factory.ProjectAsync();
        var id = (
            await _factory.SeedAsync(project, 1, Hrm.Domain.Tasks.WorkRequestStatus.Completed)
        ).Single();
        using var client = _factory.Client();
        await ContractProblemAssertions.ReadAsync(
            await client.PostAsync($"/api/v1/work-requests/{id}/cancel", null),
            409,
            ErrorCodes.WorkRequestInvalidState
        );
    }

    [Theory]
    [InlineData("/api/projects")]
    [InlineData("/api/v1/projects")]
    public async Task Resource_creation_returns_a_resolvable_canonical_location_from_either_alias(
        string path
    )
    {
        using var client = _factory.Client();
        var response = await client.PostAsJsonAsync(
            path,
            new { name = "location " + Guid.NewGuid() }
        );
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Contains("/api/v1/projects/", response.Headers.Location!.ToString());
        Assert.Equal(
            HttpStatusCode.OK,
            (await client.GetAsync(response.Headers.Location)).StatusCode
        );
    }

    [Fact]
    public void Error_code_catalog_is_unique_stable_and_machine_readable()
    {
        string[] stable =
        [
            "request.invalid",
            "validation.failed",
            "authentication.required",
            "authorization.forbidden",
            "request.not_found",
            "work_request.not_found",
            "work_request.invalid_state",
            "project.not_found",
            "request.conflict",
            "request.unprocessable",
            "rate_limit.exceeded",
            "quota.exceeded",
            "subscription.limit_exceeded",
            "server.internal_error",
            "service.unavailable",
            "request.method_not_allowed",
            "request.unsupported_media_type",
            "request.too_large",
            "api_version.unsupported",
            "pagination.invalid_cursor",
            "pagination.invalid_limit",
        ];
        Assert.All(stable, code => Assert.Contains(code, ErrorCodes.All));
        Assert.Equal(ErrorCodes.All.Count, ErrorCodes.All.Distinct().Count());
        Assert.All(
            ErrorCodes.All,
            code => Assert.Matches("^[a-z][a-z0-9_]*\\.[a-z][a-z0-9_]*$", code)
        );
        Assert.Contains("work_request.not_found", ErrorCodes.All);
        Assert.Contains("pagination.invalid_cursor", ErrorCodes.All);
    }

    [Theory]
    [InlineData("/api/work-requests/", true)]
    [InlineData("/api/v1/work-requests/", false)]
    public async Task Exception_responses_preserve_version_and_legacy_headers(
        string path,
        bool legacy
    )
    {
        using var factory = new ContractApiFixture { QueryFailure = 500 };
        using var client = factory.Client();
        using var response = await client.GetAsync(path + Guid.NewGuid());
        await ContractProblemAssertions.ReadAsync(response, 500, ErrorCodes.InternalError);
        Assert.Equal(legacy, response.Headers.Contains("Deprecation"));
        Assert.Equal("1", response.Headers.GetValues("X-Hrm-Contract-Version").Single());
    }
}
