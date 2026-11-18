using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Hrm.Application.Abstractions.Chat;
using Hrm.Application.Abstractions.Notifications;
using Hrm.Infrastructure.Chat;
using Microsoft.AspNetCore.WebUtilities;

namespace Hrm.Tests.HaffSupporterV1;

public sealed class RocketProtocolTests
{
    [Fact]
    public async Task Sync_reads_one_window_through_chat_syncMessages_including_thread_replies()
    {
        var since = DateTime.UtcNow.AddMinutes(-5);
        var until = DateTime.UtcNow.AddMinutes(-1);
        var calls = 0;
        using var harness = new ProtocolHarness(request =>
        {
            calls++;
            Assert.Equal("/api/v1/chat.syncMessages", request.RequestUri!.AbsolutePath);
            var query = QueryHelpers.ParseQuery(request.RequestUri.Query);
            Assert.Equal("room", query["roomId"]);
            // Millisecond ISO-8601 UTC, the form Rocket parses with new Date(...).
            var lastUpdate = DateTime.Parse(
                query["lastUpdate"].ToString(),
                null,
                System.Globalization.DateTimeStyles.RoundtripKind
            );
            Assert.True(Math.Abs((lastUpdate - since).TotalMilliseconds) < 1);
            Assert.EndsWith("Z", query["lastUpdate"].ToString());
            return Json(
                new
                {
                    success = true,
                    result = new
                    {
                        updated = new object[]
                        {
                            Node("older", since.AddMinutes(-1), tmid: null),
                            Node("inside", since.AddSeconds(30), tmid: null),
                            Node("reply", since.AddSeconds(31), tmid: "inside"),
                            Node("later", until.AddSeconds(30), tmid: null),
                        },
                        deleted = Array.Empty<object>(),
                    },
                }
            );
        });
        var batch = await harness.Client.ReadAsync(
            harness.Connection,
            "room",
            "p",
            since,
            until,
            default
        );
        Assert.Equal(1, calls);
        Assert.Equal(new[] { "inside", "reply" }, batch.Messages.Select(x => x.Id).ToArray());
        Assert.Equal("inside", batch.Messages.Single(x => x.Id == "reply").RootId);
        Assert.Equal("inside", batch.Messages.Single(x => x.Id == "inside").RootId);
    }

    [Fact]
    public async Task Thread_context_omits_query_pages_by_offset_and_drops_replies_after_the_anchor()
    {
        var anchor = DateTime.UtcNow.AddMinutes(-10);
        var pages = new List<string>();
        using var harness = new ProtocolHarness(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("chat.getMessage"))
                return Json(
                    new
                    {
                        success = true,
                        message = Node("root", anchor.AddMinutes(-5), tmid: null),
                    }
                );
            Assert.Equal("/api/v1/chat.getThreadMessages", path);
            var query = QueryHelpers.ParseQuery(request.RequestUri.Query);
            // Rocket 8.9 answers 400 "must NOT have additional properties" when `query` is present.
            Assert.False(query.ContainsKey("query"));
            Assert.Equal("{\"ts\":-1,\"_id\":-1}", query["sort"]);
            var offset = int.Parse(query["offset"].ToString());
            pages.Add(offset.ToString());
            var rows =
                offset == 0
                    ? Enumerable
                        .Range(0, 100)
                        .Select(i => Node("late" + i.ToString("D3"), anchor.AddSeconds(100 - i)))
                    : new[]
                    {
                        Node("a", anchor.AddSeconds(-1)),
                        Node("b", anchor.AddSeconds(-2)),
                    }.AsEnumerable();
            return Json(new { success = true, messages = rows.ToArray() });
        });
        var thread = await harness.Client.ThreadAsync(
            harness.Connection,
            "room",
            "root",
            anchor,
            default
        );
        Assert.Equal(new[] { "0", "100" }, pages);
        Assert.Equal(new[] { "root", "a", "b" }, thread.Select(x => x.Id).ToArray());
    }

    [Fact]
    public async Task Sync_rejects_a_message_from_another_room()
    {
        var at = DateTime.UtcNow.AddMinutes(-1);
        using var harness = new ProtocolHarness(_ =>
            Json(
                new
                {
                    success = true,
                    result = new
                    {
                        updated = new object[] { Node("x", at, tmid: null, rid: "other") },
                        deleted = Array.Empty<object>(),
                    },
                }
            )
        );
        var error = await Assert.ThrowsAsync<ChatTransportException>(() =>
            harness.Client.ReadAsync(
                harness.Connection,
                "room",
                "c",
                at.AddSeconds(-1),
                at.AddSeconds(1),
                default
            )
        );
        Assert.Equal("rocket.invalid_message_page", error.Code);
    }

    [Fact]
    public async Task Sync_never_issues_HTTP_for_direct_messages()
    {
        var calls = 0;
        using var harness = new ProtocolHarness(_ =>
        {
            calls++;
            return Json(new { });
        });
        var error = await Assert.ThrowsAsync<ChatTransportException>(() =>
            harness.Client.ReadAsync(
                harness.Connection,
                "room",
                "d",
                DateTime.UtcNow.AddMinutes(-1),
                DateTime.UtcNow,
                default
            )
        );
        Assert.Equal("rocket.dm_disabled", error.Code);
        Assert.Equal(0, calls);
    }

    [Theory]
    [InlineData(401)]
    [InlineData(403)]
    [InlineData(429)]
    [InlineData(503)]
    public async Task Transport_errors_preserve_safe_status_and_retry_without_body_or_token(
        int status
    )
    {
        using var harness = new ProtocolHarness(_ =>
        {
            var r = new HttpResponseMessage((HttpStatusCode)status)
            {
                Content = new StringContent("provider-body-confidential " + ProtocolHarness.Token),
            };
            r.Headers.RetryAfter = new(TimeSpan.FromSeconds(17));
            return r;
        });
        var error = await Assert.ThrowsAsync<ChatTransportException>(() =>
            harness.Client.VerifyIdentityAsync(harness.Connection, default)
        );
        Assert.Equal(status, error.Status);
        Assert.Equal(TimeSpan.FromSeconds(17), error.RetryAfter);
        Assert.DoesNotContain(ProtocolHarness.Token, error.ToString());
        Assert.DoesNotContain("confidential", error.ToString());
    }

    [Fact]
    public async Task Version_drift_is_rejected_before_reading_identity_or_messages()
    {
        var calls = 0;
        using var harness = new ProtocolHarness(_ =>
        {
            calls++;
            return Json(new { success = true, version = "8.0.0" });
        });
        var error = await Assert.ThrowsAsync<ChatTransportException>(() =>
            harness.Client.VerifyIdentityAsync(harness.Connection, default)
        );
        Assert.Equal("rocket.version_changed", error.Code);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task Current_version_and_personal_identity_are_checked_with_PAT_headers()
    {
        var paths = new List<string>();
        using var harness = new ProtocolHarness(request =>
        {
            Assert.Equal("owner", request.Headers.GetValues("X-User-Id").Single());
            Assert.Equal(ProtocolHarness.Token, request.Headers.GetValues("X-Auth-Token").Single());
            paths.Add(request.RequestUri!.AbsolutePath);
            return request.RequestUri!.AbsolutePath.EndsWith("info")
                ? Json(new { success = true, version = "7.10.0" })
                : Json(new { _id = "owner" });
        });
        await harness.Client.VerifyIdentityAsync(harness.Connection, default);
        // Rocket 8.x serves the version at /api/info (no v1); identity stays under /api/v1.
        Assert.Equal(new[] { "/api/info", "/api/v1/me" }, paths);
    }

    [Fact]
    public async Task Unverified_capabilities_never_issue_HTTP()
    {
        var calls = 0;
        using var harness = new ProtocolHarness(_ =>
        {
            calls++;
            return Json(new { });
        });
        harness.Connection.CapabilitiesVerified = false;
        var error = await Assert.ThrowsAsync<ChatTransportException>(() =>
            harness.Client.VerifyIdentityAsync(harness.Connection, default)
        );
        Assert.Equal("rocket.capabilities_unverified", error.Code);
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task Public_profile_rejects_private_DNS_resolution_without_sending_credentials()
    {
        var calls = 0;
        using var harness = new ProtocolHarness(
            _ =>
            {
                calls++;
                return Json(new { });
            },
            IPAddress.Loopback
        );
        var error = await Assert.ThrowsAsync<ChatTransportException>(() =>
            harness.Client.VerifyIdentityAsync(harness.Connection, default)
        );
        Assert.Equal("rocket.private_resolution_not_allowed", error.Code);
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task Send_uses_saved_id_and_thread_and_rejects_a_changed_response()
    {
        using var harness = new ProtocolHarness(request =>
        {
            var body = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            using var doc = JsonDocument.Parse(body);
            var m = doc.RootElement.GetProperty("message");
            Assert.Equal("saved-id", m.GetProperty("_id").GetString());
            Assert.Equal("root", m.GetProperty("tmid").GetString());
            return Json(new { success = true, message = Node("different-id", DateTime.UtcNow) });
        });
        var error = await Assert.ThrowsAsync<ChatTransportException>(() =>
            harness.Client.SendAsync(
                harness.Connection,
                "room",
                "root",
                "saved-id",
                "reply",
                default
            )
        );
        Assert.Equal("rocket.send_mismatch", error.Code);
    }

    [Fact]
    public async Task Reconciliation_not_found_returns_null_while_other_failures_remain_unknown()
    {
        using var harness = new ProtocolHarness(_ => new HttpResponseMessage(
            HttpStatusCode.NotFound
        ));
        Assert.Null(await harness.Client.FindAsync(harness.Connection, "missing", default));
    }

    [Fact]
    public async Task Oversized_response_is_bounded_before_JSON_parsing()
    {
        using var harness = new ProtocolHarness(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(new string('x', 2_000_001)),
        });
        var error = await Assert.ThrowsAsync<ChatTransportException>(() =>
            harness.Client.VerifyIdentityAsync(harness.Connection, default)
        );
        Assert.Equal("rocket.response_limit", error.Code);
    }

    private static object Node(
        string id,
        DateTime at,
        string? tmid = "root",
        string rid = "room"
    ) =>
        new
        {
            _id = id,
            rid,
            tmid,
            u = new { _id = "owner" },
            msg = "Hey Haff hi",
            ts = at,
            _updatedAt = at,
        };

    private static HttpResponseMessage Json(object value) =>
        new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };

    private sealed class ProtocolHarness : IDisposable, IHttpClientFactory, IHostResolver
    {
        public const string Token = "fake-transport-only-token";
        private readonly HttpClient _http;
        private readonly IPAddress _address;
        private readonly string? _previous;
        public RocketConnection Connection { get; } = TriggerAndBoundaryTests.Profile();
        public RocketChatClient Client { get; }

        public ProtocolHarness(
            Func<HttpRequestMessage, HttpResponseMessage> send,
            IPAddress? address = null
        )
        {
            _address = address ?? IPAddress.Parse("8.8.8.8");
            Connection.TokenEnv = "HAFF_NEW_PROTOCOL_CASE_ONLY";
            _previous = Environment.GetEnvironmentVariable(Connection.TokenEnv);
            Environment.SetEnvironmentVariable(Connection.TokenEnv, Token);
            _http = new HttpClient(new Handler(send));
            Client = new RocketChatClient(this, this);
        }

        public HttpClient CreateClient(string name) => _http;

        public Task<IReadOnlyList<IPAddress>> ResolveAsync(string host, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<IPAddress>>([_address]);

        public void Dispose()
        {
            Environment.SetEnvironmentVariable(Connection.TokenEnv, _previous);
            _http.Dispose();
        }
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> send)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken ct
        ) => Task.FromResult(send(request));
    }
}
