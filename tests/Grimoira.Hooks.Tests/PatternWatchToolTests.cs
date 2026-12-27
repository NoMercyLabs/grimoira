using System.Text.Json;
using Grimoira.Hooks.Data;
using Grimoira.Hooks.Tools;
using Grimoira.TestSupport;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Grimoira.Hooks.Tests;

/// <summary>
/// RESTRUCTURE.md slice 22 ("Hooks, part 3"): pattern-watch.mjs moves in as a record-only PostToolUse
/// handler (docs/RESTRUCTURE.md:268) — it keeps counting command shapes but no longer prints a nudge
/// into the session. <see cref="PatternWatchTool.Signature"/> ports every case in
/// pattern-watch.test.mjs verbatim (seven real signature bugs, each caught by one of these cases); the
/// remaining tests here pin the recording contract the card asks for: a matching event writes a row, a
/// non-matching one writes nothing, and a bad payload or a locked store must exit clean with no output
/// (the fail-open rule every other Hooks handler in this project already keeps).
/// </summary>
public class PatternWatchToolTests
{
    // --- signature(): ported from pattern-watch.test.mjs, one case per line there ---

    [Theory]
    [InlineData("cd C:/Projects/grimoira && node brain-lib.test.mjs", null)]
    [InlineData("Set-Location C:/Projects/grimoira; ./build-cli.ps1", null)]
    [InlineData("for q in a b; do ./bin-cli/grimoira.exe doc \"$q\"; done", "grimoira doc")]
    [InlineData("./build.ps1 -Quick 2>&1", null)]
    [InlineData("\"C:/Program Files/nodejs/node.exe\" index-code.mjs", null)]
    [InlineData("npm run build", "npm run build")]
    [InlineData("yarn run test:unit", "yarn run test:unit")]
    [InlineData("node continue-guard.test.mjs", null)]
    [InlineData("python scripts/gradle-gate.py", null)]
    [InlineData("git rm --cached x", null)]
    [InlineData("git status --short", null)]
    [InlineData("grep -rn foo src", null)]
    [InlineData("r=$(curl -s -m 2 http://127.0.0.1:9222/json/version)", null)]
    [InlineData("$p = Get-CimInstance Win32_Process -Filter \"x\"", "get-ciminstance win32_process")]
    [InlineData("adb -s emulator-5560 shell input keyevent 4", "adb shell")]
    [InlineData("sleep 5", null)]
    [InlineData("gh run watch 123 --exit-status", "gh run")]
    [InlineData("dotnet build grimoira.cs -c Release", "dotnet build")]
    [InlineData("git commit -q -m \"x\"", "git commit")]
    public void SignatureMatchesTheMjsPort(string command, string? expected)
    {
        Assert.Equal(expected, PatternWatchTool.Signature(command));
    }

    // --- Execute(): the record-only contract ---

    private static string NewTempProjectDir(string label)
    {
        string dir = Path.Combine(Path.GetTempPath(), $"test-hooks-{label}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(dir, ".git"));
        return dir;
    }

    private static long PatternCount(string instance, string sig)
    {
        using SqliteConnection connection = new($"Data Source={HookPaths.DbPath(instance)};Mode=ReadOnly");
        connection.Open();
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT count FROM patterns WHERE sig = $sig";
        cmd.Parameters.AddWithValue("$sig", sig);
        object? result = cmd.ExecuteScalar();
        return result is null ? 0 : Convert.ToInt64(result);
    }

    [Fact]
    public void AMatchingCommandWritesARecord()
    {
        string projectDir = NewTempProjectDir("watch-ok");
        string instance = HookPaths.ResolveInstance(projectDir);
        try
        {
            GrimoiraCliRunner.Run($"init --instance {instance}");
            string payload = JsonSerializer.Serialize(new
            {
                tool_input = new { command = "dotnet build grimoira.cs -c Release" },
                cwd = projectDir,
                session_id = "s1",
            });

            string result = PatternWatchTool.Execute(payload);

            Assert.Equal("", result);
            Assert.Equal(1, PatternCount(instance, "dotnet build"));
        }
        finally
        {
            GrimoiraCliRunner.DeleteInstance(instance);
        }
    }

    [Fact]
    public void ANonMatchingCommandWritesNothing()
    {
        string projectDir = NewTempProjectDir("watch-nomatch");
        string instance = HookPaths.ResolveInstance(projectDir);
        try
        {
            GrimoiraCliRunner.Run($"init --instance {instance}");
            string payload = JsonSerializer.Serialize(new
            {
                tool_input = new { command = "sleep 5" },
                cwd = projectDir,
                session_id = "s1",
            });

            string result = PatternWatchTool.Execute(payload);

            Assert.Equal("", result);
            using SqliteConnection connection = new($"Data Source={HookPaths.DbPath(instance)};Mode=ReadOnly");
            connection.Open();
            using SqliteCommand count = connection.CreateCommand();
            count.CommandText = "SELECT name FROM sqlite_master WHERE type='table' AND name='patterns'";
            Assert.Null(count.ExecuteScalar());
        }
        finally
        {
            GrimoiraCliRunner.DeleteInstance(instance);
        }
    }

    // --- Execute(): Read, Grep and Glob are counted too, keyed by tool_name ---

    private static (long Count, string Kind)? PatternRow(string instance, string sig)
    {
        using SqliteConnection connection = new($"Data Source={HookPaths.DbPath(instance)};Mode=ReadOnly");
        connection.Open();
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT count, kind FROM patterns WHERE sig = $sig";
        cmd.Parameters.AddWithValue("$sig", sig);
        using SqliteDataReader r = cmd.ExecuteReader();
        return r.Read() ? (r.GetInt64(0), r.GetString(1)) : null;
    }

    private static string Run(string projectDir, string toolName, object toolInput) =>
        PatternWatchTool.Execute(JsonSerializer.Serialize(new { tool_name = toolName, tool_input = toolInput, cwd = projectDir, session_id = "s1" }));

    // The signature is the path relative to cwd with forward slashes; Windows paths are case-insensitive,
    // so the same file read with two spellings must land on one row there.
    private static string Rel(string relative) => OperatingSystem.IsWindows() ? relative.ToLowerInvariant() : relative;

    [Fact]
    public void ReadIsRecordedWithKindRead()
    {
        string projectDir = NewTempProjectDir("watch-read");
        string instance = HookPaths.ResolveInstance(projectDir);
        try
        {
            GrimoiraCliRunner.Seed($"init --instance {instance}");

            string result = Run(projectDir, "Read", new { file_path = Path.Combine(projectDir, "src", "Program.cs") });

            Assert.Equal("", result);
            Assert.Equal((1L, "read"), PatternRow(instance, $"read {Rel("src/Program.cs")}"));
        }
        finally
        {
            GrimoiraCliRunner.DeleteInstance(instance);
        }
    }

    [Fact]
    public void GrepIsRecordedWithPatternAndPath()
    {
        string projectDir = NewTempProjectDir("watch-grep");
        string instance = HookPaths.ResolveInstance(projectDir);
        try
        {
            GrimoiraCliRunner.Seed($"init --instance {instance}");

            Run(projectDir, "Grep", new { pattern = "TODO", path = Path.Combine(projectDir, "src") });
            Run(projectDir, "Grep", new { pattern = "TODO" });

            Assert.Equal((1L, "grep"), PatternRow(instance, $"grep TODO in {Rel("src")}"));
            Assert.Equal((1L, "grep"), PatternRow(instance, "grep TODO"));
        }
        finally
        {
            GrimoiraCliRunner.DeleteInstance(instance);
        }
    }

    [Fact]
    public void GlobIsRecorded()
    {
        string projectDir = NewTempProjectDir("watch-glob");
        string instance = HookPaths.ResolveInstance(projectDir);
        try
        {
            GrimoiraCliRunner.Seed($"init --instance {instance}");

            Run(projectDir, "Glob", new { pattern = "**/*.cs" });

            Assert.Equal((1L, "glob"), PatternRow(instance, "glob **/*.cs"));
        }
        finally
        {
            GrimoiraCliRunner.DeleteInstance(instance);
        }
    }

    [Fact]
    public void SecondReadOfSamePathBumpsCount()
    {
        string projectDir = NewTempProjectDir("watch-read2");
        string instance = HookPaths.ResolveInstance(projectDir);
        try
        {
            GrimoiraCliRunner.Seed($"init --instance {instance}");

            Run(projectDir, "Read", new { file_path = Path.Combine(projectDir, "README.md") });
            Run(projectDir, "Read", new { file_path = Path.Combine(projectDir, "README.md") });

            Assert.Equal((2L, "read"), PatternRow(instance, $"read {Rel("README.md")}"));
        }
        finally
        {
            GrimoiraCliRunner.DeleteInstance(instance);
        }
    }

    [Fact]
    public void UnknownToolRecordsNothing()
    {
        string projectDir = NewTempProjectDir("watch-unknown");
        string instance = HookPaths.ResolveInstance(projectDir);
        try
        {
            GrimoiraCliRunner.Seed($"init --instance {instance}");

            string result = Run(projectDir, "WebFetch", new { url = "https://example.invalid" });

            Assert.Equal("", result);
            using SqliteConnection connection = new($"Data Source={HookPaths.DbPath(instance)};Mode=ReadOnly");
            connection.Open();
            using SqliteCommand count = connection.CreateCommand();
            count.CommandText = "SELECT name FROM sqlite_master WHERE type='table' AND name='patterns'";
            Assert.Null(count.ExecuteScalar());
        }
        finally
        {
            GrimoiraCliRunner.DeleteInstance(instance);
        }
    }

    [Fact]
    public void BashStillRecordsCommandKind()
    {
        string projectDir = NewTempProjectDir("watch-bash");
        string instance = HookPaths.ResolveInstance(projectDir);
        try
        {
            GrimoiraCliRunner.Seed($"init --instance {instance}");

            Run(projectDir, "Bash", new { command = "dotnet build grimoira.cs -c Release" });

            Assert.Equal((1L, "command"), PatternRow(instance, "dotnet build"));
        }
        finally
        {
            GrimoiraCliRunner.DeleteInstance(instance);
        }
    }

    [Fact]
    public void ABadPayloadExitsCleanWithNoOutput()
    {
        string result = PatternWatchTool.Execute("{ not json");
        Assert.Equal("", result);
    }

    [Fact]
    public void ALockedStoreExitsCleanWithNoOutput()
    {
        string projectDir = NewTempProjectDir("watch-locked");
        string instance = HookPaths.ResolveInstance(projectDir);
        SqliteConnection? locker = null;
        SqliteTransaction? lockTx = null;
        try
        {
            GrimoiraCliRunner.Run($"init --instance {instance}");
            string dbPath = HookPaths.DbPath(instance);
            locker = new SqliteConnection($"Data Source={dbPath}");
            locker.Open();
            lockTx = locker.BeginTransaction();
            using SqliteCommand hold = locker.CreateCommand();
            hold.Transaction = lockTx;
            hold.CommandText = "INSERT INTO meta(key,value) VALUES('pattern-watch-lock-test','1')";
            hold.ExecuteNonQuery();

            string payload = JsonSerializer.Serialize(new
            {
                tool_input = new { command = "dotnet build grimoira.cs -c Release" },
                cwd = projectDir,
                session_id = "s1",
            });

            System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
            string result = PatternWatchTool.Execute(payload);
            sw.Stop();

            Assert.Equal("", result);
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10), $"took {sw.Elapsed} — must fail open fast, not wait out the store's usual 30s lock timeout");
        }
        finally
        {
            lockTx?.Rollback();
            locker?.Dispose();
            GrimoiraCliRunner.DeleteInstance(instance);
        }
    }
}
