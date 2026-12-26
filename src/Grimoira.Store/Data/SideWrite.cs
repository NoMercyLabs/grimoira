using Microsoft.Data.Sqlite;

namespace Grimoira.Store.Data;

/// <summary>
/// A write a lookup makes on the side (gap log, usage bump). A reader runs beside an index job, so such a write
/// gives up quickly when the store is busy and never makes the lookup wait or fail.
/// </summary>
public static class SideWrite
{
    private const int BusyErrorCode = 5;
    private const int LockedErrorCode = 6;

    /// <summary>Seconds. Without this a busy write is retried for the provider's default of 30 s.</summary>
    public const int TimeoutSeconds = 1;

    public static bool IsBusy(SqliteException exception) => exception.SqliteErrorCode is BusyErrorCode or LockedErrorCode;

    /// <summary>Runs the command; false when another writer holds the store.</summary>
    public static bool TryExecute(SqliteCommand command)
    {
        command.CommandTimeout = TimeoutSeconds;
        try
        {
            command.ExecuteNonQuery();
            return true;
        }
        catch (SqliteException exception) when (IsBusy(exception))
        {
            return false;
        }
    }
}
