using Hrm.Application.Abstractions.Guardrails;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Application.Features.Projects;
using Hrm.Infrastructure.Guardrails;
using Microsoft.Extensions.Options;

namespace Hrm.Tests.Guardrails;

public sealed class ProjectGuardrailTests
{
    [Fact]
    public void ApiRejectsLooseningButStoredSettingsRemainClampedWhenSystemCeilingFalls()
    {
        var system = new ChangePolicy { MaxFilesChanged = 1 };
        var service = new ProjectSettingsService(
            Options.Create(new TenancyOptions()),
            Options.Create(system)
        );
        var settings = new ProjectSettings
        {
            Guardrails = new() { MaxFilesChanged = 2, DenyBinary = false },
        };
        Assert.Contains(service.Validate(settings), e => e.Contains("cannot loosen"));
        var effective = service.ResolveForRun(ProjectSettingsCodec.Serialize(settings));
        var verdict = new ChangePolicyEvaluator().Evaluate(
            new(new[] { new ChangedFile("src/a", 1, 0, 1), new("src/b", 1, 0, 1) }, 2),
            system,
            new[] { "src/**" },
            effective.Guardrails
        );
        Assert.Equal(PolicyDecision.Denied, verdict.Decision);
    }

    [Fact]
    public void GuardrailSettingsRoundTripWithoutRelaxingStrictSchema()
    {
        var settings = ProjectSettingsCodec.Parse(
            """{"guardrails":{"maxFilesChanged":2,"protectedPaths":["ops/**"]}}"""
        );
        Assert.Equal(2, settings.Guardrails!.MaxFilesChanged);
        Assert.Contains("ops/**", settings.Guardrails.ProtectedPaths);
        Assert.Throws<ProjectSettingsException>(() =>
            ProjectSettingsCodec.Parse("""{"guardrails":{"unknown":true}}""")
        );
    }
}
