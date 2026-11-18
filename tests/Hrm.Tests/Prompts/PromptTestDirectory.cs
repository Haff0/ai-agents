using Hrm.Application.Abstractions.Prompts;
using Hrm.Application.Features.Prompts;
using Hrm.Infrastructure.Prompts;
using Hrm.Tests.Workspace;
using Microsoft.Extensions.Options;

namespace Hrm.Tests.Prompts;

internal sealed class PromptTestDirectory : IDisposable
{
    private readonly TempDir _temp = new();
    public string Path => _temp.Path;

    public PromptTestDirectory()
    {
        var source = System.IO.Path.Combine(AppContext.BaseDirectory, "prompts");
        foreach (var file in Directory.GetFiles(source, "*.md", SearchOption.AllDirectories))
        {
            var target = System.IO.Path.Combine(Path, System.IO.Path.GetRelativePath(source, file));
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
    }

    public string TemplateFile(string role, string name, int version = 1) =>
        System.IO.Path.Combine(Path, role, $"{name}.v{version}.md");

    public void AddVersion(int version, string marker = "VERSION-TWO") =>
        System.IO.File.WriteAllText(
            TemplateFile("executor", "run", version),
            System.IO.File.ReadAllText(TemplateFile("executor", "run", version >= 2 ? 2 : 1))
                + marker
                + "\n"
        );

    public FilePromptTemplateProvider Provider(PromptOptions? options = null)
    {
        options ??= new();
        options.Path = Path;
        return new(Options.Create(options));
    }

    public IAgentPrompts Prompts(int version = 1)
    {
        var options = new PromptOptions
        {
            Path = Path,
            Active = new() { ["executor"] = version },
        };
        return new AgentPrompts(Provider(options), new PromptRenderer(), Options.Create(options));
    }

    public void Dispose() => _temp.Dispose();
}
