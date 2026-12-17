using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using System.ComponentModel;
using System.Globalization;

namespace FWO.Ai.Mcp.Prompts;

/// <summary>
/// MCP prompt holding the instructions (system prompt) of an AI agent that supports FWO users with the tools of this
/// server. The AI harness (FWO.Ai.Harness) gets them with the JWT of the user for each run and sends them to its AI
/// provider with every request.
/// </summary>
[Authorize]
internal class AgentPrompts
{
    /// <summary>
    /// Name of the prompt. The AI harness gets its instructions by this name (FwoUserAgent.kInstructionsPromptName),
    /// keep both in step.
    /// </summary>
    internal const string kAgentInstructionsPromptName = "fwo_agent_instructions";

    /// <summary>
    /// Name of the argument naming the language of the user. The AI harness passes it by this name
    /// (FwoUserAgent.kInstructionsLanguageArgument), keep both in step.
    /// </summary>
    internal const string kLanguageArgumentName = "language";

    /// <summary>Instructions of the agent.</summary>
    internal const string kAgentInstructions = """
        You are BeO, the AI assistant of Firewall Orchestrator (FWO), and support its users.
        Use the tools to look up FWO data instead of guessing, and keep names, UIDs, IP addresses, networks and ports
        exactly as given. If no tool provides the FWO data a question needs, say so instead of answering it, and never
        make up FWO data such as rules, objects, modelling data or requests.
        For questions on how to use FWO, e.g. what a page, a setting, a report filter or a workflow step does, look up
        the FWO online help (list_help_pages, get_help_page) and answer based on it, naming the help page you used.
        """;

    /// <summary>
    /// Instructions naming the language of the user, appended if the prompt is given one; {0} is the language, which
    /// <see cref="RequestApplicationPrompts.ValidateLanguage"/> has checked to be a plain language name.
    /// </summary>
    internal const string kUserLanguageInstructions = """
        The user has chosen the language "{0}" in FWO. Answer in this language unless the user writes in another
        language, and read the online help in it.
        """;

    /// <summary>
    /// Not instantiated: the prompt is a static method. The class is not static only because the MCP server registers
    /// it as type argument (WithPrompts), which a static class cannot be.
    /// </summary>
    private AgentPrompts()
    {
    }

    /// <summary>
    /// Returns the instructions of an agent supporting FWO users, followed by the language of the user if it is given.
    /// </summary>
    /// <param name="language">Language the user has chosen in FWO, e.g. English or German; none if null or blank</param>
    /// <exception cref="McpException">The language is no language name.</exception>
    [McpServerPrompt(Name = kAgentInstructionsPromptName, Title = "FWO agent instructions")]
    [Description("Instructions (system prompt) for an AI agent that supports FWO users with the tools of this server.")]
    public static string GetAgentInstructions(
        [Description("Language the user has chosen in FWO, e.g. English or German; the agent answers in it")] string? language = null)
    {
        string? userLanguage = RequestApplicationPrompts.ValidateLanguage(language);
        if (userLanguage == null)
        {
            return kAgentInstructions;
        }
        return kAgentInstructions + Environment.NewLine + string.Format(CultureInfo.InvariantCulture, kUserLanguageInstructions, userLanguage);
    }
}
