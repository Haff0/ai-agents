namespace Hrm.Api.Contract;

/// <summary>Framework/versioning problems use RFC9457 even when the caller requests another media type.</summary>
public sealed class ApiProblemWriter : IProblemDetailsWriter
{
    public bool CanWrite(ProblemDetailsContext context) =>
        context.HttpContext.Request.Path.StartsWithSegments("/api");

    public async ValueTask WriteAsync(ProblemDetailsContext context) =>
        await ProblemContract.WriteAsync(
            context.HttpContext,
            context.ProblemDetails.Status ?? 500,
            original: context.ProblemDetails
        );
}
