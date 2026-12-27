using Microsoft.Data.Sqlite;

namespace Grimoira.Store.Data;

/// <summary>
/// Opening a store: instance resolution and the pragmas every connection needs. The pragma pair is copied
/// from grimoira.cs:27-35, so a connection has the same state as in the old CLI.
/// </summary>
public static class StoreConnection
{
    /// <summary>An instance named by the caller wins; otherwise the project folder decides
    /// (<see cref="InstanceName.For"/>).</summary>
    public static string ResolveInstance(
        string? grimoiraInstanceEnv, string? claudeProjectDirEnv, string currentDirectory, string dataDir)
    {
        if (!string.IsNullOrWhiteSpace(grimoiraInstanceEnv)) return InstanceName.Slug(grimoiraInstanceEnv);
        string projectDir = string.IsNullOrWhiteSpace(claudeProjectDirEnv) ? currentDirectory : claudeProjectDirEnv;
        return InstanceName.For(projectDir, dataDir);
    }

    /// <summary>Opens the sqlite file at <paramref name="dbPath"/> and applies the pragmas every
    /// Grimoira connection needs, exactly as grimoira.cs does before it touches the schema.</summary>
    public static SqliteConnection Open(string dbPath)
    {
        SqliteConnection connection = new($"Data Source={dbPath};Foreign Keys=True");
        connection.Open();
        ApplyPragmas(connection);
        return connection;
    }

    /// <summary>The pragma pair grimoira.cs applies on every open (grimoira.cs:27-35): a busy timeout so a
    /// momentary writer blocks the connection instead of killing it, then WAL so writers no longer
    /// starve readers. WAL is best-effort — a failure here means someone else is mid-write, which is
    /// not a reason to fail the open.</summary>
    public static void ApplyPragmas(SqliteConnection connection)
    {
        Exec(connection, "PRAGMA busy_timeout=30000");
        TryExec(connection, "PRAGMA journal_mode=WAL");
    }

    private static void Exec(SqliteConnection connection, string sql)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static void TryExec(SqliteConnection connection, string sql)
    {
        try { Exec(connection, sql); }
        catch (SqliteException) { }
    }
}
