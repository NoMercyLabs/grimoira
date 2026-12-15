using System.Text.Json;
using Grimoira.Hooks.Tools;

namespace Grimoira.Cli.Tools;

/// <summary>A hook that could not reach the server says so in the context the model reads, instead of staying silent.</summary>
public static class AlwaysOnNotice
{
    public const string Text =
        "GRIMOIRA DID NOT ANSWER: the recall for this message is missing, and the Grimoira MCP tools may be down. "
        + "Run /mcp and reconnect plugin:grimoira, or run `grimoira status`; until it answers, say so in your reply "
        + "and do not claim a search found nothing.";

    public static string ForPrompt(string restore, string recall, bool answered)
    {
        string merged = HookEnvelope.Merge(restore, recall);
        return answered ? merged : HookEnvelope.Merge(merged, Envelope("UserPromptSubmit"));
    }

    public static string ForSessionStart(bool serverAnswers) => serverAnswers ? "" : Envelope("SessionStart");

    private static string Envelope(string eventName) => JsonSerializer.Serialize(new
    {
        hookSpecificOutput = new { hookEventName = eventName, additionalContext = Text },
    });
}
