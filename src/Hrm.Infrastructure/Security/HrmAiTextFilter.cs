using ConnectAI.Abstractions;
using Hrm.Application.Abstractions.Security;
using Hrm.Application.Features.Guardrails;
using Hrm.Application.Features.Security;

namespace Hrm.Infrastructure.Security;

/// <summary>
/// Hrm's implementation of ConnectAI's <see cref="IAiTextFilter"/> hook (plan 041): prompts are sanitized as untrusted data
/// and redacted before leaving the process; everything coming back (stdout, stderr, error bodies, text) is redacted.
/// </summary>
public sealed class HrmAiTextFilter : IAiTextFilter
{
    private readonly IOutputRedactor _redactor;

    public HrmAiTextFilter(IOutputRedactor? redactor = null)
    {
        _redactor = redactor ?? new DefaultOutputRedactor();
    }

    public string FilterInput(string text) => _redactor.Redact(UntrustedData.Sanitize(text));

    public string FilterOutput(string text) => _redactor.Redact(text);
}
