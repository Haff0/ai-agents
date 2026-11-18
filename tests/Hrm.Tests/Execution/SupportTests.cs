using Hrm.Application.Features.WorkRequests.Execution;
using Hrm.Worker;

namespace Hrm.Tests.Execution;

public class SecretRedactorTests
{
    [Theory]
    [InlineData("key sk-ABCDEFGHIJKLMNOPQRSTUV1234")]
    [InlineData("AIzaSyA1234567890abcdefghijklmnop")]
    [InlineData("token ghp_abcdefghijklmnopqrstuvwxyz0123")]
    [InlineData("Authorization: Bearer abcdefghijklmnop12345")]
    [InlineData("api_key=supersecretvalue")]
    [InlineData("{\"password\": \"hunter2xyz\"}")]
    public void Redacts(string input)
    {
        var output = SecretRedactor.Redact(input);
        Assert.Contains(SecretRedactor.Mask, output);
        Assert.DoesNotContain("supersecretvalue", output);
        Assert.DoesNotContain("hunter2xyz", output);
        Assert.DoesNotContain("ABCDEFGHIJKLMNOPQRSTUV", output);
    }

    [Fact]
    public void RedactedJson_StaysValidJson()
    {
        var output = SecretRedactor.Redact("{\"summary\":\"ok\",\"api_key\":\"abcd1234efgh\"}");
        System.Text.Json.JsonDocument.Parse(output).Dispose();
    }

    [Fact]
    public void RedactsSecretEnvironmentValues()
    {
        const string name = "HRM_TEST_FAKE_API_KEY";
        Environment.SetEnvironmentVariable(name, "plain-env-value-9876");
        try
        {
            Assert.DoesNotContain(
                "plain-env-value-9876",
                SecretRedactor.Redact("failed using plain-env-value-9876 now")
            );
        }
        finally
        {
            Environment.SetEnvironmentVariable(name, null);
        }
    }

    [Fact]
    public void LeavesOrdinaryTextAlone() =>
        Assert.Equal(
            "build failed in src/a.cs line 3",
            SecretRedactor.Redact("build failed in src/a.cs line 3")
        );
}

public class RetryPolicyTests
{
    [Theory]
    [InlineData(0, 3, true)]
    [InlineData(1, 3, true)]
    [InlineData(2, 3, false)]
    [InlineData(0, 1, false)]
    [InlineData(5, 3, false)]
    public void ShouldRetry(int attempt, int max, bool expected) =>
        Assert.Equal(expected, RetryPolicy.ShouldRetry(attempt, max));

    [Fact]
    public void AttemptOf_ReadsHeaderTypes()
    {
        Assert.Equal(0, RetryPolicy.AttemptOf(null));
        Assert.Equal(0, RetryPolicy.AttemptOf(new Dictionary<string, object?>()));
        Assert.Equal(
            2,
            RetryPolicy.AttemptOf(new Dictionary<string, object?> { [RetryPolicy.RetryHeader] = 2 })
        );
        Assert.Equal(
            3,
            RetryPolicy.AttemptOf(
                new Dictionary<string, object?> { [RetryPolicy.RetryHeader] = 3L }
            )
        );
        Assert.Equal(
            4,
            RetryPolicy.AttemptOf(
                new Dictionary<string, object?>
                {
                    [RetryPolicy.RetryHeader] = System.Text.Encoding.UTF8.GetBytes("4"),
                }
            )
        );
    }

    [Fact]
    public void FullSequence_EndsInDeadLetter()
    {
        var attempt = 0;
        var deliveries = 1;
        while (RetryPolicy.ShouldRetry(attempt, RetryPolicy.DefaultMaxAttempts))
        {
            attempt++;
            deliveries++;
        }
        Assert.Equal(RetryPolicy.DefaultMaxAttempts, deliveries);
    }
}
