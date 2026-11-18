using Hrm.Application.Abstractions.Indexing;
using Hrm.Infrastructure.Indexing;

namespace Hrm.Tests.Indexing;

/// <summary>
/// Plan 010: sensitive paths are excluded before reading the file; known secret contents
/// are rejected before embedding or upserting vectors.
/// </summary>
public class IndexSafetyTests
{
    [Theory]
    [InlineData(".env")]
    [InlineData("app/.env.production")]
    [InlineData("ops/service-account-prod.json")]
    [InlineData("deploy/tls/private.pem")]
    [InlineData(".ssh/id_rsa")]
    [InlineData("secrets/database.json")]
    [InlineData("config/.npmrc")]
    public void SensitivePathsAreAlwaysExcluded(string path)
    {
        var filter = new IndexFileFilter(new IndexingOptions());
        Assert.True(filter.IsSensitive(path), path);
        Assert.Equal(FileSkipReason.Sensitive, filter.Check(path, 120));
    }

    [Fact]
    public void UserExclusionsCannotOverrideBuiltInSensitivePaths()
    {
        var options = new IndexingOptions { Exclude = new List<string>() };
        options.Extensions.Add(".pem");
        var filter = new IndexFileFilter(options);

        Assert.Equal(FileSkipReason.Sensitive, filter.Check("prod/secret.pem", 50));
        Assert.False(filter.IsSensitive(".env.example"));
        Assert.Equal(FileSkipReason.None, filter.Check("src/WorkRequest.cs", 100));
    }

    [Theory]
    [InlineData("-----BEGIN PRIVATE KEY-----", "private-key")]
    [InlineData("AWS_ACCESS_KEY_ID=AKIA1234567890ABCDEF", "aws-access-key")]
    [InlineData("Password=ThisIsASamplePassword123", "connection-password")]
    [InlineData("https://alice:hardcoded123@example.org/repo", "url-credentials")]
    public void KnownSecretsAreDetectedWithoutReturningTheirContents(
        string text,
        string expectedKind
    )
    {
        Assert.Equal(expectedKind, SecretScanner.FindSecret(text));
        Assert.True(SecretScanner.ContainsSecret(text));
    }

    [Theory]
    [InlineData("public int Add(int a, int b) => a + b;")]
    [InlineData("apiKey = \"your-placeholder-example\"")]
    [InlineData("public const string ExampleUrl = \"https://example.org/docs\";")]
    public void OrdinaryCodeAndPlaceholdersAreNotBlocked(string text)
    {
        Assert.Null(SecretScanner.FindSecret(text));
    }
}
