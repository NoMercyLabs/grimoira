using System.Text;
using System.Text.Json;
using Grimoira.Hooks.Data;
using Grimoira.Hooks.Tools;
using Grimoira.TestSupport;
using Xunit;

namespace Grimoira.Hooks.Tests;

/// <summary>
/// A live transcript can pass 3 GB. The PreCompact brief once read every entry of it into one list (a
/// JsonElement clone per line), so one compaction held the whole file in the server's heap (grimoira#28).
/// The brief must stream the transcript: peak managed memory stays a small part of its size.
/// </summary>
[Collection(MemoryMeasurementCollection.Name)]
public class CompactMemoryTests
{
    private const int Turns = 3000;
    private const int PaddingChars = 24_000;

    private static string NewTempProjectDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"test-hooks-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(dir, ".git"));
        return dir;
    }

    private static long WriteTranscript(string path)
    {
        string padding = new('x', PaddingChars);
        using StreamWriter writer = new(path, false, new UTF8Encoding(false));
        for (int i = 0; i < Turns; i++)
        {
            string ts = $"2026-11-30T10:{i / 60 % 60:00}:{i % 60:00}Z";
            writer.WriteLine(JsonSerializer.Serialize(new
            {
                type = "user",
                message = new { content = $"directive {i}: keep the cache bounded" },
                timestamp = ts,
            }));
            writer.WriteLine(JsonSerializer.Serialize(new
            {
                type = "assistant",
                message = new
                {
                    id = $"msg-{i}",
                    content = new object[]
                    {
                        new { type = "text", text = $"reply {i}" },
                        new { type = "tool_use", id = $"toolu_{i}", name = "Edit", input = new { file_path = $"/work/src/File{i % 50}.cs", old_string = "a", new_string = padding } },
                    },
                },
                timestamp = ts,
            }));
        }
        writer.Flush();
        return new FileInfo(path).Length;
    }

    private static long PeakManagedBytesDuring(Action action)
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        long baseline = GC.GetTotalMemory(false);
        long peak = baseline;
        using CancellationTokenSource stop = new();
        Thread sampler = new(() =>
        {
            while (!stop.IsCancellationRequested)
            {
                // Only memory still in use counts: how much garbage waits for a collection differs per machine.
                GC.Collect();
                long now = GC.GetTotalMemory(false);
                if (now > peak) peak = now;
                Thread.Sleep(2);
            }
        }) { IsBackground = true };
        sampler.Start();
        try { action(); }
        finally
        {
            stop.Cancel();
            sampler.Join();
        }
        return peak - baseline;
    }

    [Fact]
    public void CompactBriefOnALargeTranscriptKeepsPeakMemoryAFractionOfTheFileSize()
    {
        string projectDir = NewTempProjectDir();
        string instance = HookPaths.ResolveInstance(projectDir);
        try
        {
            string transcript = Path.Combine(projectDir, "transcript.jsonl");
            long size = WriteTranscript(transcript);
            string payload = JsonSerializer.Serialize(new { transcript_path = transcript, cwd = projectDir, session_id = "mem-1" });
            string output = "";

            long peak = PeakManagedBytesDuring(() => output = CompactBriefTool.Execute(payload, projectDir));

            Assert.Contains($"directive {Turns - 1}", output);
            Assert.True(peak < size / 4, $"peak managed memory {peak / 1_048_576} MB for a {size / 1_048_576} MB transcript ({Turns * 2} lines)");
        }
        finally
        {
            GrimoiraCliRunner.DeleteInstance(instance);
            Directory.Delete(projectDir, recursive: true);
        }
    }
}
