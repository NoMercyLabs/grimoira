using System.Text.Json;
using Grimoira.Cli.Tools;
using Xunit;

namespace Grimoira.Cli.Tests;

/// <summary>
/// Stoney, 2026-12-15: "Grimoire has not been most reliably called, even though it's a requirement." Every hook
/// failed open and silent, so a down server looked the same as "no hits": the model never learned that Grimoira was
/// not answering and carried on without it. A hook that could not reach the server now says so, in the context the
/// model reads, with the repair step. A hook that was answered stays exactly as before (nothing added).
/// </summary>
public class AlwaysOnNoticeTests
{
    private static string Context(string envelope)
    {
        using JsonDocument doc = JsonDocument.Parse(envelope);
        return doc.RootElement.GetProperty("hookSpecificOutput").GetProperty("additionalContext").GetString()!;
    }

    private static string EventName(string envelope)
    {
        using JsonDocument doc = JsonDocument.Parse(envelope);
        return doc.RootElement.GetProperty("hookSpecificOutput").GetProperty("hookEventName").GetString()!;
    }

    [Fact]
    public void AForwardWithNoServerReportsThatItWasNotAnswered()
    {
        string dataDir = Directory.CreateTempSubdirectory("grimoira-always-on-").FullName;
        try
        {
            string body = HookForwarder.ForwardChecked("UserPromptSubmit", "{}", dataDir, null, TimeSpan.FromSeconds(2), null, out bool answered);
            Assert.Equal("", body);
            Assert.False(answered);
        }
        finally
        {
            Directory.Delete(dataDir, recursive: true);
        }
    }

    [Fact]
    public void AnUnansweredPromptRecallAddsALoudNoticeAfterTheRestore()
    {
        string restore = JsonSerializer.Serialize(new { hookSpecificOutput = new { hookEventName = "UserPromptSubmit", additionalContext = "RESTORED ANCHORS" } });

        string output = AlwaysOnNotice.ForPrompt(restore, "", answered: false);

        Assert.Equal("UserPromptSubmit", EventName(output));
        string context = Context(output);
        Assert.Contains("RESTORED ANCHORS", context);
        Assert.Contains("GRIMOIRA DID NOT ANSWER", context);
        Assert.Contains("/mcp", context);
        Assert.True(context.IndexOf("RESTORED ANCHORS", StringComparison.Ordinal) < context.IndexOf("GRIMOIRA DID NOT ANSWER", StringComparison.Ordinal));
    }

    [Fact]
    public void AnUnansweredPromptRecallWithNoRestoreStillSaysSo()
    {
        string output = AlwaysOnNotice.ForPrompt("", "", answered: false);
        Assert.Contains("GRIMOIRA DID NOT ANSWER", Context(output));
    }

    [Fact]
    public void AnAnsweredRecallIsLeftAlone()
    {
        string recall = JsonSerializer.Serialize(new { hookSpecificOutput = new { hookEventName = "UserPromptSubmit", additionalContext = "HITS" } });
        Assert.Equal(recall, AlwaysOnNotice.ForPrompt("", recall, answered: true));
        // An answered, empty recall (no hits) is a healthy server: no notice.
        Assert.Equal("", AlwaysOnNotice.ForPrompt("", "", answered: true));
    }

    [Fact]
    public void ASessionStartWhoseServerDoesNotAnswerPrintsTheNoticeAndAHealthyOneStaysQuiet()
    {
        string down = AlwaysOnNotice.ForSessionStart(serverAnswers: false);
        Assert.Equal("SessionStart", EventName(down));
        Assert.Contains("GRIMOIRA DID NOT ANSWER", Context(down));

        Assert.Equal("", AlwaysOnNotice.ForSessionStart(serverAnswers: true));
    }
}
