using System.Text;
using Hrm.Application.Abstractions.Chat;
using Hrm.Application.Features.Chat;
using Hrm.Infrastructure.Chat;
using Hrm.Tests.Workspace;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

namespace Hrm.Tests.HaffSupporterV1;

public sealed class TriggerAndBoundaryTests
{
    [Theory]
    [InlineData("Hey Haff", "")]
    [InlineData("  hey haff giúp mình", "giúp mình")]
    [InlineData("HEY\u00a0HAFF, giải thích", "giải thích")]
    [InlineData("Hey\tHaff:why?", "why?")]
    [InlineData("Hey\nHaff!hi", "hi")]
    [InlineData("Hey Haff?!.", "")]
    [InlineData("Hey Haff /work build", "/work build")]
    public void Trigger_accepts_only_the_defined_prefix(string input, string expected) =>
        Assert.Equal(expected, HaffTrigger.Parse(input));

    [Theory]
    [InlineData("Hey Hafford")]
    [InlineData("Ask Hey Haff")]
    [InlineData("> Hey Haff help")]
    [InlineData("```\nHey Haff\n```")]
    [InlineData("~~~\nHey Haff\n~~~")]
    [InlineData("`Hey Haff`")]
    [InlineData("[Hey Haff](https://example.com)")]
    [InlineData("Hey Haff🙂")]
    [InlineData("")]
    public void Quotes_code_links_or_missing_boundary_do_not_activate(string input) =>
        Assert.Null(HaffTrigger.Parse(input));

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void Edits_and_system_messages_never_activate(bool edited, bool system) =>
        Assert.Null(HaffTrigger.Parse("Hey Haff", edited, system));

    [Fact]
    public void Context_enforces_room_root_anchor_reset_and_UTF8_budget()
    {
        var at = DateTime.UtcNow;
        RocketMessage M(
            string id,
            string text = "xin chào",
            string room = "r",
            string root = "t",
            int seconds = 0
        ) => new(id, room, root, "a", text, at.AddSeconds(seconds), at.AddSeconds(seconds));
        var rows = new[]
        {
            M("old", seconds: -20),
            M("a", seconds: -3),
            M("b", seconds: -2),
            M("cross", room: "other"),
            M("thread", root: "other"),
            M("future", seconds: 1),
            M("edited", seconds: -1) with
            {
                UpdatedUtc = at.AddSeconds(2),
            },
        };
        var result = ChatText.Context(rows, "r", "t", at, at.AddSeconds(-10), 30, 300);
        Assert.Equal(new[] { "a", "b" }, result.Select(x => x.Id));
        Assert.True(result.Sum(x => Encoding.UTF8.GetByteCount(x.Text) + 128) <= 300);
    }

    [Fact]
    public void Reply_chunks_preserve_surrogate_pairs_and_have_room_for_identity_and_marker()
    {
        var text = string.Concat(Enumerable.Repeat("🙂xin chào!", 100));
        var parts = ChatText.Parts(text, 200);
        Assert.Equal(text, string.Concat(parts));
        Assert.All(
            parts,
            p =>
            {
                Assert.True(p.Length <= 200 - ChatText.Identity.Length - 80);
                Assert.False(char.IsHighSurrogate(p[^1]));
            }
        );
    }

    [Fact]
    public void Encrypted_content_cannot_cross_tenant_binding_or_row()
    {
        var key = Convert.ToBase64String(
            System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)
        );
        var cipher = new ChatContentProtector(
            Options.Create(new RocketChatOptions { ContentKey = key })
        );
        var tenant = Guid.NewGuid();
        var binding = Guid.NewGuid();
        var row = Guid.NewGuid();
        var encrypted = cipher.Protect("safe message", tenant, binding, row);
        Assert.DoesNotContain("safe message", encrypted);
        Assert.Equal("safe message", cipher.Unprotect(encrypted, tenant, binding, row));
        Assert.ThrowsAny<System.Security.Cryptography.CryptographicException>(() =>
            cipher.Unprotect(encrypted, Guid.NewGuid(), binding, row)
        );
        Assert.ThrowsAny<System.Security.Cryptography.CryptographicException>(() =>
            cipher.Unprotect(encrypted, tenant, Guid.NewGuid(), row)
        );
        Assert.ThrowsAny<System.Security.Cryptography.CryptographicException>(() =>
            cipher.Unprotect(encrypted, tenant, binding, Guid.NewGuid())
        );
    }

    [Fact]
    public void Disabled_configuration_needs_no_credentials_but_enabled_configuration_fails_closed()
    {
        var validator = new ChatOptionsValidator(new ConfigurationBuilder().Build());
        Assert.True(validator.Validate(null, new RocketChatOptions()).Succeeded);
        Assert.True(validator.Validate(null, new RocketChatOptions { Enabled = true }).Failed);
    }

    [Theory]
    [InlineData("http://rocket.example.com/", "http://rocket.example.com")]
    [InlineData("https://evil.example/", "https://rocket.example.com")]
    [InlineData("https://user:pass@rocket.example.com/", "https://rocket.example.com")]
    [InlineData("https://127.0.0.1/", "https://127.0.0.1")]
    [InlineData("https://rocket.internal/", "https://rocket.internal")]
    public void Origin_and_private_host_validation_rejects_unsafe_profiles(
        string url,
        string origin
    )
    {
        var c = Profile();
        c.BaseUrl = url;
        c.AllowedOrigin = origin;
        Assert.Throws<ChatTransportException>(() => RocketChatClient.RequireProfile(c));
    }

    public static RocketConnection Profile() =>
        new()
        {
            Id = "personal",
            TenantId = Guid.NewGuid(),
            BaseUrl = "https://rocket.example.com/",
            AllowedOrigin = "https://rocket.example.com",
            UserId = "owner",
            TokenEnv = "HAFF_TEST_TOKEN",
            VerifiedVersion = "7.10.0",
            CapabilityEvidence = "fake-only",
            CapabilitiesVerified = true,
            RoomIds = ["room"],
        };
}
