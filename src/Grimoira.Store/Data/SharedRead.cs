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

    /// <summary>Lines from a byte offset. <c>End</c> is the offset after the line's newline; a last line
    /// without a newline (still being written) comes back with <c>Terminated</c> false.</summary>
    public static IEnumerable<(string Line, long End, bool Terminated)> LinesFrom(string path, long start)
    {
        using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 64 * 1024);
        stream.Seek(start, SeekOrigin.Begin);
        using MemoryStream line = new();
        byte[] buffer = new byte[64 * 1024];
        long position = start;
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            int from = 0;
            while (from < read)
            {
                int newline = Array.IndexOf(buffer, (byte)'\n', from, read - from);
                if (newline < 0) { line.Write(buffer, from, read - from); break; }
                line.Write(buffer, from, newline - from);
                position += line.Length + 1;
                yield return (Decode(line), position, true);
                line.SetLength(0);
                from = newline + 1;
            }
        }
        if (line.Length > 0) yield return (Decode(line), position + line.Length, false);
    }

    private static string Decode(MemoryStream line)
    {
        int length = (int)line.Length;
        if (length > 0 && line.GetBuffer()[length - 1] == (byte)'\r') length--;
        return System.Text.Encoding.UTF8.GetString(line.GetBuffer(), 0, length);
    }
}
