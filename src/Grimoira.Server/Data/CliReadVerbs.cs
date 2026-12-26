using Grimoira.Brain.Tools;
using Grimoira.Facts.Tools;
using Grimoira.Graph.Tools;
using Grimoira.Hooks.Tools;
using Grimoira.Store.Tools;

namespace Grimoira.Server.Data;

/// <summary>
/// Which command lines only read the store, by the same <see cref="ITool.IsReadOnly"/> mark the MCP tools
/// use. Anything not listed here counts as a write and waits for the project's writer gate.
/// </summary>
internal static class CliReadVerbs
{
    // The MCP registry holds only the tools with an MCP name, so the command-line-only readers join it here.
    private static readonly ToolRegistry Registry = new(
    [
        .. AllMcpTools.BuildRegistry().Tools,
        new TodosTool(), new CandidatesTool(), new ProjectsTool(), new StatsTool(), new HookDoctorTool(),
        new EvalTool(), new BrainWhyTool(), new BrainStaleTool(), new BrainAuditTool(), new BrainStatsTool(),
    ]);

    // "chat" has sub-verbs that import; only these four read.
    private static readonly HashSet<string> ReadingChatVerbs = new(StringComparer.Ordinal)
    {
        "list", "first", "count", "commands",
    };

    public static bool Contains(string[] args)
    {
        string verb = args.Length > 0 ? args[0] : "help";
        string subVerb = args.Length > 1 ? args[1] : "";
        if (verb == "help") return true;
        if (verb == "chat") return ReadingChatVerbs.Contains(subVerb);
        string cliVerb = verb == "brain" ? $"brain {subVerb}" : verb;
        return Registry.FindByCliVerb(cliVerb)?.IsReadOnly == true;
    }
}
