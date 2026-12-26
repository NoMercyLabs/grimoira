using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Grimoira.Store.Data;

/// <summary>
/// Every refused/empty lookup is recorded so the store knows what it does NOT know (RESTRUCTURE.md
/// section 1, gap log); a later learn whose text covers a gap's tokens auto-resolves it. Copied
/// verbatim from grimoira.cs's <c>LogGap</c> (grimoira.cs:409). Tokenising the raw query stays with the caller
/// (Facts owns <c>Tokens</c>) — this only stores the already-normalised query.
/// </summary>
public static class GapLog
{
    public static void Record(SqliteConnection connection, string tool, string normalizedQuery)
    {
        if (normalizedQuery.Length < 3) return;
        using SqliteCommand command = CreateRecordCommand(connection, tool, normalizedQuery);
        command.ExecuteNonQuery();
    }

    /// <summary>For a lookup that reports the gap to its caller: false only when a busy store lost the write.</summary>
    public static bool TryRecord(SqliteConnection connection, string tool, string normalizedQuery)
    {
        if (normalizedQuery.Length < 3) return true;
        using SqliteCommand command = CreateRecordCommand(connection, tool, normalizedQuery);
        return SideWrite.TryExecute(command);
    }

    private static SqliteCommand CreateRecordCommand(SqliteConnection connection, string tool, string normalizedQuery)
    {
        SqliteCommand command = connection.CreateCommand();
        command.CommandTimeout = SideWrite.TimeoutSeconds;
        command.CommandText = """
            INSERT INTO gaps(query,tool,misses,first_ts,last_ts) VALUES($q,$t,1,$ts,$ts)
            ON CONFLICT(query) DO UPDATE SET misses=misses+1, last_ts=$ts, status='open', tool=$t
            """;
        command.Parameters.AddWithValue("$q", normalizedQuery);
        command.Parameters.AddWithValue("$t", tool);
        command.Parameters.AddWithValue("$ts", DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture));
        return command;
    }
}
