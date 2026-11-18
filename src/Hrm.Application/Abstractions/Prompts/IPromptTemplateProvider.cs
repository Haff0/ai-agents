namespace Hrm.Application.Abstractions.Prompts;

public interface IPromptTemplateProvider
{
    PromptTemplate Get(string role, string name, int? version = null);
}

public interface IPromptRenderer
{
    string Render(PromptTemplate template, IReadOnlyDictionary<string, string> variables);
}

public sealed record RenderedPrompt(string Text, string TemplateId, int TemplateVersion);
