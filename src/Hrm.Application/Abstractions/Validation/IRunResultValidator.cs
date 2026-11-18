namespace Hrm.Application.Abstractions.Validation;

public interface IRunResultValidator
{
    Task<ValidationReport> ValidateAsync(
        RunValidationInput input,
        CancellationToken cancellationToken
    );
}

public sealed record RunValidationInput(
    string WorkspacePath,
    string BaseCommit,
    IReadOnlyList<string> FilesScope,
    string ExpectedPackageId,
    bool EnforceScope = true
);

public sealed record ValidationFailure(string Code, string Message);

public sealed record ValidationReport(
    bool Passed,
    IReadOnlyList<ValidationFailure> Failures,
    RunResult? Result
);

public static class ValidationCodes
{
    public const string Schema = "SCHEMA";
    public const string MissingArtifact = "MISSING_ARTIFACT";
    public const string OutOfScope = "OUT_OF_SCOPE";
    public const string PatchNotApplicable = "PATCH_NOT_APPLICABLE";
    public const string ForbiddenFile = "FORBIDDEN_FILE";
    public const string GitError = "GIT_ERROR";
}
