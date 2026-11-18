using Hrm.Worker.Dispatch;

namespace Hrm.Tests.GitHost;

public sealed class DispatchPublishArgumentsTests
{
    [Fact]
    public void Publish_WithoutApproval_FailsBeforeAnyExecution()
    {
        var (args, error) = DispatchArguments.Parse(
            new[] { "--plan", "011", "--repo", "https://github.com/owner/repo", "--publish" }
        );
        Assert.Null(args);
        Assert.Contains("--approve", error);
    }

    [Fact]
    public void Publish_RequiresExplicitOptIn()
    {
        var (safeArgs, error) = DispatchArguments.Parse(
            new[] { "--plan", "011", "--repo", "https://github.com/owner/repo", "--approve" }
        );
        Assert.Null(error);
        Assert.NotNull(safeArgs);
        Assert.False(safeArgs.Publish);

        var (publishArgs, publishError) = DispatchArguments.Parse(
            new[]
            {
                "--plan",
                "011",
                "--repo",
                "https://github.com/owner/repo",
                "--approve",
                "--publish",
            }
        );
        Assert.Null(publishError);
        Assert.NotNull(publishArgs);
        Assert.True(publishArgs.Publish);
    }

    [Fact]
    public void WorkRequestId_IsParsed_WhenProvided()
    {
        var id = Guid.NewGuid();
        var (args, error) = DispatchArguments.Parse(
            new[]
            {
                "--plan",
                "011",
                "--repo",
                "https://github.com/owner/repo",
                "--approve",
                "--work-request-id",
                id.ToString(),
            }
        );

        Assert.Null(error);
        Assert.NotNull(args);
        Assert.Equal(id, args.WorkRequestId);
    }

    [Fact]
    public void InvalidWorkRequestId_FailsFast()
    {
        var (args, error) = DispatchArguments.Parse(
            new[]
            {
                "--plan",
                "011",
                "--repo",
                "https://github.com/owner/repo",
                "--approve",
                "--work-request-id",
                "not-a-guid",
            }
        );

        Assert.Null(args);
        Assert.Contains("GUID", error);
    }
}
