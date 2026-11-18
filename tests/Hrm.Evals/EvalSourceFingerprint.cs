using System.Security.Cryptography;

namespace Hrm.Evals;

/// <summary>Fingerprint actual role/router/pricing/adapter sources; shared format with the CI evidence verifier.</summary>
public static class EvalSourceFingerprint
{
    public static string FindRoot(string start)
    {
        for (
            var directory = new DirectoryInfo(start);
            directory is not null;
            directory = directory.Parent
        )
            if (
                File.Exists(Path.Combine(directory.FullName, "director/roles.md"))
                && Directory.Exists(Path.Combine(directory.FullName, "src/Hrm.Application"))
            )
                return directory.FullName;
        throw new DirectoryNotFoundException(
            "Cannot locate repository for eval source fingerprint."
        );
    }

    public static IReadOnlyList<string> Files(string root)
    {
        var paths = new List<string>
        {
            "director/roles.md",
            "director/model-registry.md",
            "src/Hrm.Application/Features/Cost/CostCalculator.cs",
            "src/Hrm.Application/Abstractions/Cost/CostOptions.cs",
        };
        foreach (
            var directory in new[]
            {
                "src/Hrm.Application/Abstractions/Routing",
                "src/Hrm.Application/Abstractions/MultiRepo",
                "src/Hrm.Application/Features/MultiRepo",
                "src/Hrm.Infrastructure/MultiRepo",
                "src/Hrm.Domain/Repositories",
                "src/Hrm.Application/Abstractions/Reviews",
                "src/Hrm.Application/Features/Reviews",
                "src/Hrm.Infrastructure/Reviews",
                "src/Hrm.Application/Abstractions/Candidates",
                "src/Hrm.Application/Features/Candidates",
                "src/Hrm.Infrastructure/Routing",
                "src/Hrm.Application/Abstractions/Prompts",
                "src/Hrm.Application/Features/Prompts",
                "src/Hrm.Infrastructure/Prompts",
                "src/Hrm.Application/Abstractions/Providers",
                "src/Hrm.Infrastructure/Providers",
                "src/Hrm.Application/Abstractions/Memory",
                "src/Hrm.Application/Features/Memory",
                "src/Hrm.Infrastructure/Memory",
                "src/Hrm.Domain/Memory",
                "src/Hrm.Application/Abstractions/Preview",
                "src/Hrm.Application/Features/Preview",
                "src/Hrm.Infrastructure/Preview",
                "src/Hrm.Domain/Preview",
                "libs/ConnectAI/Cli",
                "libs/ConnectAI/Resilience",
            }
        )
            paths.AddRange(
                Directory
                    .GetFiles(Path.Combine(root, directory), "*.cs")
                    .Select(p => Path.GetRelativePath(root, p))
            );
        paths.Add("libs/ConnectAI/Resilience/default-policies.json");
        paths.AddRange(
            new[]
            {
                "src/Hrm.Application/Features/WorkRequests/Execution/RunPromptRenderer.cs",
                "src/Hrm.Application/Features/Dispatch/PackagePromptRenderer.cs",
                "src/Hrm.Application/Features/Dispatch/PackageExecutor.cs",
                "src/Hrm.Application/Features/Dispatch/PackageAttempt.cs",
                "src/Hrm.Application/Features/Dispatch/PackageExecutor.Attempt.cs",
                "src/Hrm.Application/Features/Dispatch/PackageReviewGate.cs",
                "src/Hrm.Application/Features/Dispatch/PackageRouter.cs",
                "src/Hrm.Application/Features/Dispatch/CliPackageReviewer.cs",
                "src/Hrm.Worker/Agents/PlannerAgent.cs",
                "src/Hrm.Domain/Tasks/ReviewRound.cs",
                "src/Hrm.Domain/Tasks/ReviewReceipt.cs",
                "src/Hrm.Application/Features/Cost/BudgetGuard.cs",
                "src/Hrm.Infrastructure/Cost/DispatchCostRunner.cs",
                "src/Hrm.Infrastructure/Cost/EfBudgetStore.cs",
                "src/Hrm.Domain/Cost/Budget.cs",
                "src/Hrm.Application/Abstractions/Dispatch/DispatchContracts.cs",
                "src/Hrm.Infrastructure/GitHost/GitHubHost.Review.cs",
                "src/Hrm.Infrastructure/GitHost/GitHubHost.ReviewPublish.cs",
                "src/Hrm.Infrastructure/Workspace/GitRunner.cs",
                "src/Hrm.Infrastructure/GitHost/GitHubHost.Linked.cs",
                "src/Hrm.Infrastructure/Sandbox/SandboxedAiCliRunner.cs",
                "src/Hrm.Infrastructure/Dispatch/SandboxedIntegrationVerifier.cs",
                "src/Hrm.Application/Features/Approvals/IApprovalService.cs",
                "src/Hrm.Infrastructure/Approvals/EfApprovalService.cs",
            }
        );
        paths.AddRange(
            Directory
                .GetFiles(Path.Combine(root, "prompts"), "*.md", SearchOption.AllDirectories)
                .Select(p => Path.GetRelativePath(root, p))
        );
        var legacyAdapters = Path.Combine(root, "src/Hrm.Infrastructure/AiCli");
        if (Directory.Exists(legacyAdapters))
            paths.AddRange(
                Directory
                    .GetFiles(legacyAdapters, "*CliAdapter.cs")
                    .Select(p => Path.GetRelativePath(root, p))
            );
        paths.AddRange(
            Directory
                .GetFiles(
                    Path.Combine(root, ".agents/skills"),
                    "SKILL.md",
                    SearchOption.AllDirectories
                )
                .Select(p => Path.GetRelativePath(root, p))
        );
        return paths
            .Select(p => p.Replace('\\', '/'))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToArray();
    }

    public static string Compute(string root) =>
        EvalLiveApp.Hash(
            string.Join(
                "\n",
                Files(root)
                    .Select(path =>
                        path
                        + ":"
                        + Convert
                            .ToHexString(
                                SHA256.HashData(File.ReadAllBytes(Path.Combine(root, path)))
                            )
                            .ToLowerInvariant()
                    )
            )
        );
}
