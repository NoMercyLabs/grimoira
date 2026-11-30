namespace Grimoira.Store.Data;

/// <summary>
/// Reads a file another program may still be writing, such as a live Claude Code transcript. The read
/// shares write and delete access, and it takes every line in one pass, so the handle is closed before
/// the caller does slow work (SQLite inserts) with the lines. <see cref="File.ReadLines(string)"/> and
/// <see cref="File.ReadAllLines(string)"/> open with <see cref="FileShare.Read"/>: that refuses a file
/// a writer holds open, and it blocks the writer for as long as the read lasts. On 2026-11-30, Claude
/// Code reported "another program had its file open" on live sessions; a lock probe named
/// Grimoira.Server as the holder 254 times in one hour.
///
/// Grimoira.Cli compiles this file as a linked copy (for TranscriptClassifier) and defines
/// GRIMOIRA_CLI_LINKED so its copy stays internal, the same way <see cref="JsonShape"/> is linked.
/// </summary>
#if GRIMOIRA_CLI_LINKED
internal static class SharedRead
#else
public static class SharedRead
#endif
{
    public static List<string> Lines(string path)
    {
        using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using StreamReader reader = new(stream);
        List<string> lines = [];
        while (reader.ReadLine() is { } line) lines.Add(line);
        return lines;
    }
}
