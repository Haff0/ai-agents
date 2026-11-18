using Hrm.Application.Abstractions.Diagnostics;
using Hrm.Application.Abstractions.Sandbox;

// The AI CLI contract lives in libs/ConnectAI (ConnectAI.Cli, plan 041). This namespace keeps Hrm's typed views of
// the opaque fields ConnectAI carries for the host, so existing `using Hrm.Application.Abstractions.AiCli;` lines still work.
namespace Hrm.Application.Abstractions.AiCli;

public static class AiCliHostExtensions
{
    /// <summary>Sandbox hint (tier, sensitive area) carried in <see cref="AiCliRequest.ExecutionHints"/>.</summary>
    public static SandboxHint? Sandbox(this AiCliRequest request) =>
        request.ExecutionHints as SandboxHint;

    public static RunCaptureContext? Capture(this AiCliRequest request) =>
        request.CaptureContext as RunCaptureContext;

    public static RunCaptureContext? Capture(this AiCliResult result) =>
        result.CaptureContext as RunCaptureContext;
}
