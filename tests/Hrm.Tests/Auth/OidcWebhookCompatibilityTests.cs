using System.Net;
using System.Security.Cryptography;
using System.Threading.RateLimiting;
using Hrm.Api.Controllers;
using Hrm.Application.Abstractions.Issues;
using Hrm.Infrastructure.Issues;
using Hrm.Tests.Issues;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;

namespace Hrm.Tests.Auth;

public sealed class OidcWebhookCompatibilityTests
{
    [Fact]
    public async Task EnabledOidcKeepsSignedAnonymousWebhookAndDoesNotReplaceHmacWithBearer()
    {
        using var rsa = RSA.Create(2048);
        var key = new RsaSecurityKey(rsa) { KeyId = "webhook-compatibility" };
        using var rig = new IssueRig();
        var inbox = new RecordingInbox();
        await using var host = await OidcBearerTests.AuthHost.StartAsync(
            key,
            configuration: OidcClaimMappingTests.MappingConfiguration(),
            configureServices: builder =>
            {
                builder.Services.AddSingleton(rig.Services.GetRequiredService<IssueRegistry>());
                foreach (var source in rig.Services.GetServices<IIssueSource>())
                    builder.Services.AddSingleton(source);
                builder.Services.AddSingleton<IIssueInbox>(inbox);
                builder.Services.AddRateLimiter(options =>
                    options.AddPolicy(
                        "issue-webhooks",
                        _ => RateLimitPartition.GetNoLimiter("test")
                    )
                );
                builder
                    .Services.AddControllers()
                    .AddApplicationPart(typeof(IssueWebhooksController).Assembly);
            },
            configureEndpoints: app =>
            {
                app.UseRateLimiter();
                app.MapControllers();
            }
        );
        var body = IssueSamples.Bytes(IssueSamples.GitHub());
        using var signed = Request(IssueSamples.Sign(body));
        using var signedResponse = await host.SendRequestAsync(signed);
        Assert.Equal(HttpStatusCode.Accepted, signedResponse.StatusCode);
        Assert.Equal(1, inbox.Count);
        using var invalidSignature = Request("sha256=" + new string('0', 64));
        invalidSignature.Headers.TryAddWithoutValidation(
            "Authorization",
            "Bearer " + OidcClaimMappingTests.Token(key, OidcClaimMappingTests.Claims())
        );
        using var rejected = await host.SendRequestAsync(invalidSignature);
        Assert.Equal(HttpStatusCode.Unauthorized, rejected.StatusCode);
        Assert.Equal(1, inbox.Count);

        HttpRequestMessage Request(string signature)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, "/api/webhooks/github-issues")
            {
                Content = new ByteArrayContent(body),
            };
            request.Content.Headers.ContentType = new("application/json");
            request.Headers.Add("X-Hub-Signature-256", signature);
            request.Headers.Add("X-GitHub-Delivery", Guid.NewGuid().ToString());
            request.Headers.Add("X-GitHub-Event", "issues");
            return request;
        }
    }

    private sealed class RecordingInbox : IIssueInbox
    {
        public int Count { get; private set; }

        public Task AcceptAsync(IncomingIssue issue, string deliveryId, CancellationToken ct)
        {
            Count++;
            return Task.CompletedTask;
        }
    }
}
