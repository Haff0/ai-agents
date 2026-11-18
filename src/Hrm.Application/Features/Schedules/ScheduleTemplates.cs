namespace Hrm.Application.Features.Schedules;

public sealed record ScheduleTemplate(string Id, string Name, string RequestTemplate);

public static class ScheduleTemplates
{
    public static IReadOnlyList<ScheduleTemplate> All { get; } =
        Array.AsReadOnly(
            new[]
            {
                new ScheduleTemplate(
                    "nuget-patch-minor",
                    "NuGet patch/minor updates",
                    "Update eligible NuGet dependencies to stable patch/minor versions within their existing major version. "
                        + "Respect repository instructions and existing package/lock conventions. Do not introduce major or prerelease updates, "
                        + "change feeds, disable signature verification, loosen build/test/security settings or modify protected paths. "
                        + "Restore, build and run existing relevant tests. Report blocked updates and verification failures. Prepare a minimal reviewed draft PR; never merge."
                ),
                new ScheduleTemplate(
                    "build-warnings",
                    "Fix build/analyzer warnings",
                    "Build the repository and fix a small, focused set of existing compiler/analyzer warnings while preserving behaviour. "
                        + "Respect repository instructions and protected paths. Do not suppress diagnostics, remove tests, lower warning levels, "
                        + "disable analyzers or change build/test/security policy. Run existing relevant tests and report remaining warnings. "
                        + "Prepare a minimal reviewed draft PR; never merge."
                ),
            }
        );
}
