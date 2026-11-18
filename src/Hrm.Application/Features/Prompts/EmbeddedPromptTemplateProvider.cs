using System.Reflection;
using Hrm.Application.Abstractions.Prompts;

namespace Hrm.Application.Features.Prompts;

/// <summary>Compatibility for manually constructed services; hosted applications always use the validated file provider.</summary>
public sealed class EmbeddedPromptTemplateProvider : IPromptTemplateProvider
{
    public PromptTemplate Get(string role, string name, int? version = null)
    {
        var selected = version ?? 1;
        var assembly = typeof(EmbeddedPromptTemplateProvider).Assembly;
        var path = $"prompts/{role}/{name}.v{selected}.md";
        // RecursiveDir trong tên resource dùng dấu phân cách của máy build (Windows/Linux).
        var resource = assembly
            .GetManifestResourceNames()
            .FirstOrDefault(n => n.Replace('\\', '/') == path);
        using var stream =
            (resource is null ? null : assembly.GetManifestResourceStream(resource))
            ?? throw new InvalidOperationException(
                $"Embedded template not found: {role}/{name}.v{selected}"
            );
        using var reader = new StreamReader(stream);
        var template = new PromptTemplate(role + "/" + name, selected, reader.ReadToEnd());
        PromptCatalog.Validate(template);
        return template;
    }
}
