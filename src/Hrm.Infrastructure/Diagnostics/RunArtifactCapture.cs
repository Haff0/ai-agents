using System.Text;
using System.Text.Json;
using Hrm.Application.Abstractions.Diagnostics;
using Microsoft.Extensions.Logging;

namespace Hrm.Infrastructure.Diagnostics;

public sealed class RunArtifactCapture(IArtifactStore store, RunDiagnosticsOptions options, ILogger<RunArtifactCapture> logger) : IRunArtifactCapture
{
    public async Task CaptureWorkspaceAsync(RunCaptureContext context, string workspacePath, CancellationToken ct)
    {
        if (!options.Enabled) return;
        foreach (var name in new[] { "result.json", "changes.patch" })
        {
            try
            {
                var path = Path.Combine(Path.GetFullPath(workspacePath), ".ai-run", name);
                FileArtifactStore.CheckParents(path);
                if (!File.Exists(path)) continue;
                await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 16384, FileOptions.Asynchronous);
                using var memory = new MemoryStream(); var buffer = new byte[16384]; var clipped = false; int count;
                while ((count = await file.ReadAsync(buffer, ct)) > 0)
                {
                    if (memory.Length + count > options.MaxInputBytes) { clipped = true; break; }
                    memory.Write(buffer, 0, count);
                }
                var text = clipped ? "[content omitted: safe input limit reached]" : new UTF8Encoding(false, true).GetString(memory.ToArray());
                await store.PutTextAsync(context, name, text, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch { logger.LogWarning("Run workspace artifact could not be captured; execution continues."); }
        }
    }
    public async Task CaptureValidationAsync(RunCaptureContext context, object report, CancellationToken ct)
    {
        if (!options.Enabled) return;
        try
        {
            var text = JsonSerializer.Serialize(report);
            for (var i = 1; i <= 20; i++)
                if (await store.PutTextAsync(context, $"validation-{i}.json", text, ct)) return;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch { logger.LogWarning("Run validation artifact could not be captured; execution continues."); }
    }
}
