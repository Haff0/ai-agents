using Hrm.Application.Abstractions.AiCli;

namespace Hrm.Application.Abstractions.Prompts;

public interface IAgentPrompts
{
    string EncodeData(string value);
    PromptTemplate Get(string role);
    RenderedPrompt Render(string role, IReadOnlyDictionary<string, string> variables);
    AiCliRequest ApplyProfile(string role, RenderedPrompt prompt, AiCliRequest request);
}
