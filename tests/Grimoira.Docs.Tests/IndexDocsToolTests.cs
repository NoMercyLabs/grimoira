using Grimoira.Docs.Schema;
using Grimoira.Docs.Tools;
using Grimoira.Store.Data;
using Grimoira.TestSupport;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Grimoira.Docs.Tests;

public class IndexDocsToolTests
{
    [Fact]
    public void MatchesTodaysCliOutputAndIndexesEachSection()
    {
        string oldInstance = GrimoiraCliRunner.NewTestInstance("index-docs-old");
        string newInstance = GrimoiraCliRunner.NewTestInstance("index-docs-new");
        string dir = MakeFixtureDir("index-docs-fixture");
        try
        {
            // Oracle: today's grimoira.cs IndexDocs() (grimoira.cs:831).
            GrimoiraCliRunner.Run($"init --instance {oldInstance}");
            (string stdout, int exitCode) = GrimoiraCliRunner.Run($"index-docs --instance {oldInstance} --from \"{dir}\"");
            Assert.Equal(0, exitCode);
            string expected = stdout.Trim();

            // New: IndexDocsTool.
            GrimoiraCliRunner.Run($"init --instance {newInstance}");
            string dbPath = GrimoiraCliRunner.InstanceDbPath(newInstance);
            string actual;
            using (SqliteConnection connection = StoreConnection.Open(dbPath))
            {
                actual = new IndexDocsTool().Execute(connection, dir, "doc").Trim();
            }

            Assert.Equal(expected, actual);
            Assert.Contains("indexed 1 doc(s)", actual);
            Assert.Contains("shed 1 outdated section(s)", actual);

            using SqliteConnection check = new($"Data Source={dbPath};Mode=ReadOnly");
            check.Open();
            using SqliteCommand count = check.CreateCommand();
            count.CommandText = "SELECT count(*) FROM docs";
            Assert.Equal(1L, (long)(count.ExecuteScalar() ?? 0L));
        }
        finally
        {
            GrimoiraCliRunner.DeleteInstance(oldInstance);
            GrimoiraCliRunner.DeleteInstance(newInstance);
            Directory.Delete(dir, recursive: true);
        }
    }

    // RESTRUCTURE.md slice 24 bullet 1: ports the `selftest` checks that exercised PathTerms directly
    // (grimoira.cs's old SelfTest: "path terms: folder words become searchable" / "path terms: generic and
    // numeric segments are dropped") now that selftest itself is gone. IndexDocsTool stores PathTerms'
    // output in the `terms` column, so this reads it back rather than reimplementing PathTerms.
    [Fact]
    public void FolderPathWordsBecomeSearchableTermsWhileGenericAndNumericSegmentsAreDropped()
    {
        string instance = GrimoiraCliRunner.NewTestInstance("index-docs-path-terms");
        string root = Path.Combine(Path.GetTempPath(), $"grimoira-path-terms-{Guid.NewGuid():N}");
        string reportDir = Path.Combine(root, "docs", "reports", "the-effortless-encoder");
        Directory.CreateDirectory(reportDir);
        string file = Path.Combine(reportDir, "04-safety-net.md");
        try
        {
            File.WriteAllText(file, "# Safety net\n\nSome body text about the safety net.\n");

            GrimoiraCliRunner.Run($"init --instance {instance}");
            string dbPath = GrimoiraCliRunner.InstanceDbPath(instance);
            using (SqliteConnection connection = StoreConnection.Open(dbPath))
            {
                new IndexDocsTool().Execute(connection, file, "doc");
            }

            using SqliteConnection check = new($"Data Source={dbPath};Mode=ReadOnly");
            check.Open();
            using SqliteCommand select = check.CreateCommand();
            select.CommandText = "SELECT terms FROM docs LIMIT 1";
            string terms = (string)select.ExecuteScalar()!;

            Assert.Contains("effortless", terms);
            Assert.Contains("encoder", terms);
            Assert.Contains("safety", terms);
            Assert.DoesNotContain("docs", terms.Split(' '));
            Assert.DoesNotContain("04", terms.Split(' '));
        }
        finally
        {
            GrimoiraCliRunner.DeleteInstance(instance);
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void RunningTwiceOnTheSameDirIsIdempotent()
    {
        string instance = GrimoiraCliRunner.NewTestInstance("index-docs-idempotent");
        string dir = MakeFixtureDir("index-docs-idempotent-fixture");
        try
        {
            GrimoiraCliRunner.Run($"init --instance {instance}");
            string dbPath = GrimoiraCliRunner.InstanceDbPath(instance);
            using SqliteConnection connection = StoreConnection.Open(dbPath);

            new IndexDocsTool().Execute(connection, dir, "doc");
            new IndexDocsTool().Execute(connection, dir, "doc");

            using SqliteCommand count = connection.CreateCommand();
            count.CommandText = "SELECT count(*) FROM docs";
            Assert.Equal(1L, (long)(count.ExecuteScalar() ?? 0L));

            using SqliteCommand ftsCount = connection.CreateCommand();
            ftsCount.CommandText = "SELECT count(*) FROM docs_fts";
            Assert.Equal(1L, (long)(ftsCount.ExecuteScalar() ?? 0L));
        }
        finally
        {
            GrimoiraCliRunner.DeleteInstance(instance);
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void RunningAgainOnUnchangedFilesWritesNoRow()
    {
        string dir = MakeFixtureDir("index-docs-unchanged-fixture");
        try
        {
            using SqliteConnection connection = new("Data Source=:memory:");
            connection.Open();
            foreach (string statement in new DocsSchema().Statements)
            {
                using SqliteCommand create = connection.CreateCommand();
                create.CommandText = statement;
                create.ExecuteNonQuery();
            }
            new IndexDocsTool().Execute(connection, dir, "doc");
            using SqliteCommand changes = connection.CreateCommand();
            changes.CommandText = "SELECT total_changes()";
            long afterFirstRun = (long)changes.ExecuteScalar()!;

            string second = new IndexDocsTool().Execute(connection, dir, "doc");

            Assert.Equal(afterFirstRun, (long)changes.ExecuteScalar()!);
            Assert.Contains("indexed 1 doc(s) -> 1 section(s)", second);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    private static string MakeFixtureDir(string label)
    {
        string dir = Path.Combine(Path.GetTempPath(), $"grimoira-{label}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "notes.md"),
            "# indexdocsfixture topic\n\nThis section carries the durable knowledge worth absorbing here.\n\n" +
            "# Changelog\n\n- [x] did the first thing\n- [x] did the second thing\n- [x] did the third thing\n- [x] did the fourth thing\n");
        return dir;
    }
}
