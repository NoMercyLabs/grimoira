namespace Grimoira.Store.Data;

/// <summary>
/// Streams a file a writer may hold open (a live transcript can pass 3 GB) and shares write access, which
/// File.ReadLines does not. Grimoira.Cli links this file; GRIMOIRA_CLI_LINKED keeps its copy internal.
/// </summary>
#if GRIMOIRA_CLI_LINKED
internal static class SharedRead
#else
public static class SharedRead
#endif
{
    public static IEnumerable<string> Lines(string path)
    {
        using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using StreamReader reader = new(stream);
        while (reader.ReadLine() is { } line) yield return line;
    }
}
