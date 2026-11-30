using Grimoira.Store.Data;
using Xunit;

namespace Grimoira.Store.Tests;

// 2026-11-30: one live transcript was 3.6 GB, and the Stop hook re-indexes it every 5 minutes. A reader
// that loads every line before returning holds the whole file as strings, and Grimoira.Server peaked at
// 11 GB. The reader must stream one line at a time while it still shares write access with Claude Code.
public class SharedReadTests
{
    [Fact]
    public void StreamsLineByLineSoALineWrittenMidReadIsSeen()
    {
        string path = Path.Combine(Path.GetTempPath(), "grimoira-shared-read-" + Guid.NewGuid().ToString("N") + ".jsonl");
        File.WriteAllText(path, "one\ntwo\n");
        try
        {
            List<string> seen = [];
            foreach (string line in SharedRead.Lines(path))
            {
                seen.Add(line);
                if (seen.Count == 1)
                {
                    using FileStream writer = new(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                    writer.Write("three\n"u8);
                }
            }

            Assert.Equal(["one", "two", "three"], seen);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ReadsAFileAWriterStillHoldsOpen()
    {
        string path = Path.Combine(Path.GetTempPath(), "grimoira-shared-read-" + Guid.NewGuid().ToString("N") + ".jsonl");
        File.WriteAllText(path, "one\n");
        try
        {
            List<string> seen;
            using (new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
            {
                seen = [.. SharedRead.Lines(path)];
            }

            Assert.Equal(["one"], seen);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
