using Hrm.Application.Features.Approvals;
using Microsoft.Extensions.Options;

namespace Hrm.Tests.Approvals;

public sealed class ApprovalPolicyTests
{
    private static ApprovalPolicy Policy(Action<ApprovalOptions>? configure = null)
    {
        var options = new ApprovalOptions();
        configure?.Invoke(options);
        return new ApprovalPolicy(Options.Create(options));
    }

    [Theory]
    [InlineData(".github/workflows/ci.yml")]
    [InlineData("src/Hrm.Infrastructure/Persistence/Migrations/abc.cs")]
    [InlineData(".env")]
    [InlineData("config/staging.env.production")]
    [InlineData("src/Hrm.Worker/Dockerfile")]
    public void SensitivePathsAlwaysRequireApproval(string path)
    {
        var decision = Policy().Evaluate(new DiffSummary(new[] { path }, 1, 0));
        Assert.True(decision.Required);
        Assert.Contains("sensitive_path", decision.Reasons);
    }

    [Fact]
    public void SmallSafeDiffDoesNotRequireApproval() =>
        Assert.False(
            Policy().Evaluate(new DiffSummary(new[] { "src/Hrm.Api/Program.cs" }, 4, 3)).Required
        );

    [Fact]
    public void BoundaryThresholdsAreNotExceededUntilGreater()
    {
        var policy = Policy(o =>
        {
            o.MaxFilesWithoutApproval = 1;
            o.MaxChangedLinesWithoutApproval = 10;
        });
        Assert.False(policy.Evaluate(new DiffSummary(new[] { "src/safe.cs" }, 5, 5)).Required);
        Assert.True(policy.Evaluate(new DiffSummary(new[] { "src/safe.cs" }, 6, 5)).Required);
        Assert.True(
            policy.Evaluate(new DiffSummary(new[] { "src/a.cs", "src/b.cs" }, 1, 1)).Required
        );
    }

    [Fact]
    public void DeletionAndComplexityTriggerReview()
    {
        Assert.True(
            Policy().Evaluate(new DiffSummary(new[] { "src/a.cs" }, 0, 5, DeletedFiles: 1)).Required
        );
        Assert.True(Policy().Evaluate(null, complexity: 4).Required);
    }

    [Fact]
    public void SuspiciousPathsAndBadCountsFailClosed()
    {
        Assert.True(Policy().Evaluate(new DiffSummary(new[] { "../outside" }, 1, 0)).Required);
        Assert.True(Policy().Evaluate(new DiffSummary(new[] { "src/a.cs" }, -1, 0)).Required);
    }

    [Fact]
    public void InvalidConfigurationRejected()
    {
        Assert.Throws<InvalidOperationException>(() => Policy(o => o.ExpiryHours = 0));
        Assert.Throws<InvalidOperationException>(() => Policy(o => o.MinimumComplexity = 0));
    }
}
