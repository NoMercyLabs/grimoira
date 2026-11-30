using Grimoira.Memory.Schema;
using Grimoira.Memory.Tools;
using Grimoira.Store.Data;
using Grimoira.Store.Schema;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Grimoira.Memory.Tests;

public sealed class IndexChatIncrementalTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "grimoira-incr-chat-" + Guid.NewGuid().ToString("N"));

    public IndexChatIncrementalTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_root, recursive: true);
    }

    private SqliteConnection OpenStore(string name)
    {
        SqliteConnection connection = StoreConnection.Open(Path.Combine(_root, name + ".db"));
        SchemaRunner.Apply(connection, [new MemorySchema()]);
        return connection;
    }

    private static string User(string id, string text) =>
        $$$"""{"type":"user","uuid":"{{{id}}}","timestamp":"2026-11-30T10:00:{{{id[^2..]}}}Z","message":{"content":"{{{text}}}"}}""";

    private static List<string> Rows(SqliteConnection connection)
    {
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT k||'|'||kind||'|'||text||'|'||coalesce(source_path,'') FROM chat ORDER BY k";
        using SqliteDataReader reader = cmd.ExecuteReader();
        List<string> rows = [];
        while (reader.Read()) rows.Add(reader.GetString(0));
        return rows;
    }

    private string Transcript(params string[] lines)
    {
        string path = Path.Combine(_root, "session-incr.jsonl");
        File.WriteAllText(path, string.Join("\n", lines) + "\n");
        return path;
    }

    [Fact]
    public void ASecondRunOnAGrownFileReadsOnlyTheNewLines()
    {
        string path = Transcript(User("u-01", "first message that stays as it was"), User("u-02", "second message AAAA stays"));
        using SqliteConnection connection = OpenStore("grown");
        new IndexChatTool().Execute(connection, path);
        // Same-length edit of an indexed line: a full re-read would store BBBB, a tail read leaves AAAA.
        File.WriteAllText(path, File.ReadAllText(path).Replace("AAAA", "BBBB") + User("u-03", "third message appended later") + "\n");
        string report = new IndexChatTool().Execute(connection, path);
        List<string> rows = Rows(connection);
        Assert.Contains(rows, r => r.Contains("second message AAAA stays"));
        Assert.DoesNotContain(rows, r => r.Contains("BBBB"));
        Assert.Contains(rows, r => r.Contains("third message appended later"));
        Assert.Contains("1 turn(s)", report);
    }

    [Fact]
    public void AShorterOrReplacedFileIsReadInFullAgain()
    {
        string path = Transcript(User("u-01", "first message of the old file"), User("u-02", "second message AAAA of the old file"));
        using SqliteConnection connection = OpenStore("replaced");
        new IndexChatTool().Execute(connection, path);
        File.WriteAllText(path, User("u-01", "first") + "\n");
        new IndexChatTool().Execute(connection, path);
        Assert.Contains(Rows(connection), r => r.Contains("|first|"));

        string other = Transcript(User("u-11", "a different first line, same size or longer than before"), User("u-02", "second message BBBB of the old file"),
            User("u-12", "padding so the new file is longer than the old one"));
        Assert.Equal(other, path);
        new IndexChatTool().Execute(connection, path);
        Assert.Contains(Rows(connection), r => r.Contains("second message BBBB of the old file"));
    }

    [Fact]
    public void APartialLastLineIsPickedUpOnTheNextRunOnceComplete()
    {
        string path = Path.Combine(_root, "session-incr.jsonl");
        string second = User("u-02", "second message written in two parts");
        File.WriteAllText(path, User("u-01", "first message complete") + "\n" + second[..40]);
        using SqliteConnection connection = OpenStore("partial");
        new IndexChatTool().Execute(connection, path);
        Assert.Single(Rows(connection));
        File.AppendAllText(path, second[40..] + "\n");
        new IndexChatTool().Execute(connection, path);
        Assert.Equal(2, Rows(connection).Count);
    }

    [Fact]
    public void AReadAndItsResultSplitAcrossTwoRunsGiveTheRowsOfOneFullRun()
    {
        string source = Path.Combine(_root, "notes", "plan.md");
        string use = $$$"""{"type":"assistant","uuid":"a-01","timestamp":"2026-11-30T10:00:01Z","message":{"content":[{"type":"tool_use","id":"toolu_r1","name":"Read","input":{"file_path":"{{{source.Replace("\\", "/")}}}"}}]}}""";
        string result = """{"type":"user","uuid":"u-02","timestamp":"2026-11-30T10:00:02Z","message":{"content":[{"type":"tool_result","tool_use_id":"toolu_r1","content":"the text of the document that was read"}]}}""";
        string ask = """{"type":"assistant","uuid":"a-03","timestamp":"2026-11-30T10:00:03Z","message":{"id":"m3","content":[{"type":"tool_use","id":"toolu_q1","name":"AskUserQuestion","input":{"questions":[{"question":"Which one?"}]}}]}}""";
        string answer = """{"type":"user","uuid":"u-04","timestamp":"2026-11-30T10:00:04Z","toolUseResult":{"answers":{"Which one?":"the blue one"}},"message":{"content":[{"type":"tool_result","tool_use_id":"toolu_q1","content":"answered"}]}}""";

        using SqliteConnection whole = OpenStore("whole");
        string path = Transcript(use, ask, result, answer);
        new IndexChatTool().Execute(whole, path);

        using SqliteConnection split = OpenStore("split");
        path = Transcript(use, ask);
        new IndexChatTool().Execute(split, path);
        File.AppendAllText(path, result + "\n" + answer + "\n");
        new IndexChatTool().Execute(split, path);

        List<string> expected = Rows(whole);
        Assert.Contains(expected, r => r.Contains("the text of the document that was read"));
        Assert.Contains(expected, r => r.Contains("Which one?: the blue one"));
        Assert.Equal(expected, Rows(split));
    }
}
