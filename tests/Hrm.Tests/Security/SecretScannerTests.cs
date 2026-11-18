using System.Text.Json;
using Hrm.Application.Abstractions.Security;
using Hrm.Application.Features.Security;
using Hrm.Infrastructure.Security;
using Microsoft.Extensions.Options;

namespace Hrm.Tests.Security;

public sealed class SecretScannerTests
{
    private static RegexSecretScanner Scanner(SecretScanOptions? options = null) =>
        new(Options.Create(options ?? new()));

    [Theory]
    [InlineData("AKIAABCDEFGHIJKLMNOP", "aws-access-key")]
    [InlineData("sk-ant-abcdefghijklmnopqrstuvwxyz012345", "openai-key")]
    [InlineData("sk-proj-abcdefghijklmnopqrstuvwxyz012345", "openai-key")]
    [InlineData("AIzaabcdefghijklmnopqrstuvwxyz0123456789", "google-api-key")]
    [InlineData("ghp_abcdefghijklmnopqrstuvwxyz0123456789", "github-token")]
    [InlineData("github_pat_abcdefghijklmnopqrstuvwxyz0123456789abcdef", "github-token")]
    [InlineData("glpat-abcdefghijklmnopqrstuvwxyz012345", "gitlab-token")]
    [InlineData("xoxb-1234567890-ABCDEFGHIJKLM", "slack-token")]
    [InlineData("eyJabcdefghijklmnop.eyJabcdefghijklmnop.abcdefghijklmno", "jwt")]
    [InlineData(
        "-----BEGIN RSA PRIVATE KEY-----\nabcdef\n-----END RSA PRIVATE KEY-----",
        "private-key"
    )]
    [InlineData("Host=localhost;Password=complex123!;Database=test", "connection-password")]
    [InlineData("https://user:complex123!@example.org/", "url-credentials")]
    [InlineData("opaque = \"aB3dE5fG7hI9jK1lM2nO4pQ6\"", "high-entropy-assignment")]
    public void DetectsSecretsWithoutReturningSourceValues(string text, string rule)
    {
        var findings = Scanner().ScanText(text, "src/file.cs");
        Assert.Contains(findings, f => f.RuleId == rule);
        Assert.All(
            findings,
            f =>
            {
                Assert.Equal("src/file.cs", f.File);
                Assert.Matches("^[a-f0-9]{8}$", f.Fingerprint);
            }
        );
        Assert.DoesNotContain(text, JsonSerializer.Serialize(findings));
    }

    [Theory]
    [InlineData("hash = \"0123456789abcdef0123456789abcdef01234567\"")]
    [InlineData("id = \"aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee\"")]
    [InlineData("ordinary code and https://example.org/docs")]
    [InlineData("opaque = \"your_example_secret_value_123456\"")]
    public void HarmlessTextIsNotReported(string text) => Assert.Empty(Scanner().ScanText(text));

    [Fact]
    public void DiffScansOnlyAddedLinesAndReportsDestinationLine()
    {
        const string token = "ghp_abcdefghijklmnopqrstuvwxyz0123456789";
        var patch =
            $"diff --git a/src/a.cs b/src/a.cs\n--- a/src/a.cs\n+++ b/src/a.cs\n@@ -8,2 +8,2 @@\n-{token}\n unchanged\n+{token}\n";
        var finding = Assert.Single(Scanner().ScanDiff(patch));
        Assert.Equal("src/a.cs", finding.File);
        Assert.Equal(9, finding.Line);
    }

    [Fact]
    public void AddedLinesResemblingDiffHeadersCannotBypassScanning()
    {
        var patch =
            "diff --git a/a.txt b/a.txt\n+++ b/a.txt\n@@ -0,0 +1,1 @@\n+++ AKIAABCDEFGHIJKLMNOP\n";
        Assert.Equal("aws-access-key", Assert.Single(Scanner().ScanDiff(patch)).RuleId);
    }

    [Fact]
    public void SecretInDestinationFilenameIsDetectedAndRedactedInMetadata()
    {
        var finding = Assert.Single(
            Scanner().ScanDiff("+++ b/AKIAABCDEFGHIJKLMNOP.txt\n@@ -0,0 +1,1 @@\n+safe content\n")
        );
        Assert.Equal("aws-access-key", finding.RuleId);
        Assert.DoesNotContain("AKIAABCDEFGHIJKLMNOP", finding.File);
    }

    [Fact]
    public void AllowlistCanBeBoundToBothPathAndFingerprint()
    {
        const string token = "AKIAABCDEFGHIJKLMNOP";
        var scanner = Scanner(
            new()
            {
                Allow =
                {
                    new() { Path = "tests/**", Fingerprint = SecretTextRules.Fingerprint(token) },
                },
            }
        );
        Assert.Empty(scanner.ScanText(token, "tests/fixture.cs"));
        Assert.NotEmpty(scanner.ScanText(token, "src/main.cs"));
        Assert.NotEmpty(scanner.ScanText("AKIAABCDEFGHIJKLMNOQ", "tests/fixture.cs"));
    }

    [Fact]
    public void MultiLineKeyFingerprintCoversTheFullAddedBlock()
    {
        const string key = "-----BEGIN PRIVATE KEY-----\nabc\n-----END PRIVATE KEY-----";
        var patch = "+++ b/src/key.txt\n@@ -0,0 +1,3 @@\n+" + key.Replace("\n", "\n+") + "\n";
        var finding = Assert.Single(Scanner().ScanDiff(patch));
        Assert.Equal(SecretTextRules.Fingerprint(key), finding.Fingerprint);
        Assert.Equal(1, finding.Line);
    }

    [Fact]
    public void CustomRulesAndSizeLimitsAreEnforced()
    {
        var scanner = Scanner(
            new()
            {
                MaxScanChars = 100,
                Rules =
                {
                    new() { Id = "internal-key", Pattern = "internal-[0-9]{8}" },
                },
            }
        );
        Assert.Equal("internal-key", Assert.Single(scanner.ScanText("internal-12345678")).RuleId);
        Assert.Equal(
            "scan-size-limit",
            Assert.Single(scanner.ScanText(new string('x', 101))).RuleId
        );
        Assert.Equal(
            "unscannable-binary",
            Assert.Single(scanner.ScanDiff("GIT binary patch")).RuleId
        );
        Assert.Throws<InvalidOperationException>(() => Scanner(new() { Allow = { new() } }));
        Assert.Throws<InvalidOperationException>(() =>
            Scanner(
                new()
                {
                    Rules =
                    {
                        new() { Id = "broken", Pattern = "(" },
                    },
                }
            )
        );
    }

    [Fact]
    public void TooManyFindingsReturnBoundedMetadataAndAnExplicitBlockingLimit()
    {
        var findings = Scanner()
            .ScanText(string.Join('\n', Enumerable.Repeat("AKIAABCDEFGHIJKLMNOP", 101)));
        Assert.Equal(101, findings.Count);
        Assert.Equal("scan-findings-limit", findings[^1].RuleId);
    }

    [Theory]
    [InlineData(".env")]
    [InlineData("dir/.env.local")]
    [InlineData("dir/private.pem")]
    [InlineData(".ssh/id_rsa")]
    [InlineData("dir\\id_ed25519.pub")]
    [InlineData("../outside.cs")]
    public void SensitivePathsAreExcluded(string path) =>
        Assert.True(
            new SensitivePathFilter(Options.Create(new SecretScanOptions())).IsSensitive(path)
        );
}
