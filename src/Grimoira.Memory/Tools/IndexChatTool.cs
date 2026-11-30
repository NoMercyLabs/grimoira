using System.Security.Cryptography;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Grimoira.Memory.Data;
using Grimoira.Memory.Schema;
using Grimoira.Store.Data;
using Grimoira.Store.Tools;
using Microsoft.Data.Sqlite;
using static Grimoira.Store.Data.JsonShape;

namespace Grimoira.Memory.Tools;

/// <summary>Streams Claude transcript turns into the chat channel. Replaying a file updates its own rows.</summary>
public sealed class IndexChatTool : ITool
{
    public string Name => "index-chat";
    public string CliVerb => "index-chat";
    public string? McpName => null;
    public string Help => "index-chat --from <session.jsonl | transcript dir>   ingest all transcript turns";

    public string Execute(SqliteConnection connection, string fromPath)
    {
        ChatHistorySchema.Ensure(connection);
        IEnumerable<string> files = Directory.Exists(fromPath)
            ? Directory.EnumerateFiles(fromPath, "*.jsonl", SearchOption.AllDirectories)
            : [fromPath];
        StringBuilder sb = new();
        int total = 0;
        foreach (string file in files) total += IndexChatFile(connection, file, sb);
        sb.Append($"done: {total} turn(s) indexed into the chat channel.");
        return sb.ToString();
    }

    private static int IndexChatFile(SqliteConnection connection, string path, StringBuilder sb)
    {
        if (!File.Exists(path)) { sb.AppendLine($"  not found: {path}"); return 0; }
        string session = Path.GetFileNameWithoutExtension(path);
        int stored = 0;
        Dictionary<string, string> readPaths = new(StringComparer.Ordinal);
        Dictionary<string, bool> trackedPaths = new(StringComparer.OrdinalIgnoreCase);
        TranscriptClassifier.EntryPass pass = new();
        List<TranscriptClassifier.ClassifiedEntry> classified = [], batch = [];
        using SqliteTransaction transaction = connection.BeginTransaction();
        string stateKey = Path.GetFullPath(path);
        long start = ResumeOffset(connection, transaction, stateKey, path, readPaths, pass);
        long consumed = start;
        (string Reads, string Asks)? beforePartial = null;
        foreach ((string line, long end, bool terminated) in SharedRead.LinesFrom(path, start))
        {
            if (terminated) consumed = end;
            else beforePartial = (JsonSerializer.Serialize(readPaths), JsonSerializer.Serialize(pass.OpenAskIds));
            if (string.IsNullOrWhiteSpace(line)) continue;
            JsonDocument doc;
            try { doc = JsonDocument.Parse(line); }
            catch (JsonException) { continue; }
            using (doc)
            {
                JsonElement root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object) continue;
                pass.Add(0, root, batch);
                foreach (TranscriptClassifier.ClassifiedEntry entry in batch)
                    if (entry.Who.StartsWith("Peer ", StringComparison.Ordinal) || entry.Who is "User (answer)" or "User (mid-turn)") classified.Add(entry);
                batch.Clear();
                string type = GetString(root, "type") ?? "";
                if (type is not ("user" or "assistant")) continue;
                if (!TryGetObjectProperty(root, "message", out JsonElement message) || message.ValueKind != JsonValueKind.Object) continue;
                if (TryGetObjectProperty(message, "content", out JsonElement blocks) && blocks.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement block in blocks.EnumerateArray())
                    {
                        if (block.ValueKind != JsonValueKind.Object) continue;
                        if (type == "assistant" && GetString(block, "type") == "tool_use" && GetString(block, "name") == "Read" &&
                            GetString(block, "id") is { } id && TryGetObjectProperty(block, "input", out JsonElement input) &&
                            GetString(input, "file_path") is { } filePath)
                            readPaths[id] = filePath;
                        if (type == "user" && GetString(block, "type") == "tool_result" &&
                            GetString(block, "tool_use_id") is { } resultId && readPaths.TryGetValue(resultId, out string? sourcePath) &&
                            GetString(block, "content") is { Length: > 0 } resultText &&
                            ShouldKeepRead(sourcePath, GetString(root, "cwd"), trackedPaths))
                        {
                            string docKey = session + ":" + (GetString(root, "uuid") ?? resultId) + ":doc:" + resultId;
                            Store(connection, transaction, docKey, session, GetString(root, "timestamp") ?? "", "tool",
                                "tool_result_doc", resultText, sourcePath,
                                IsTrue(root, "isSidechain"));
                            stored++;
                        }
                        if (type == "user" && GetString(block, "type") == "tool_result" && GetString(block, "tool_use_id") is { } doneId)
                            readPaths.Remove(doneId);
                    }
                }
                // A user turn reads through the one transcript recogniser so a pasted document block is kept,
                // ahead of the typed text, as the PreCompact ledger keeps it. Text blocks keep their line break
                // (the stored text of an existing row must not change on re-index), and the kind is judged on
                // the typed text alone, so a document pasted with "/goal ..." is still a slash command.
                (string documents, string typed) = type == "user"
                    ? TranscriptClassifier.SplitUserText(root, "\n")
                    : ("", ExtractText(message) ?? "");
                if (string.IsNullOrWhiteSpace(typed) && string.IsNullOrWhiteSpace(documents)) continue;
                string role = type;
                string kind = Classify(root, role, typed.Trim());
                string text = TranscriptClassifier.JoinUserText((documents, typed)).Trim();
                if (role == "user" && PastedContent(text) is { } pasted)
                {
                    string pastedKey = session + ":" + (GetString(root, "uuid") ?? "") + ":pasted";
                    Store(connection, transaction, pastedKey, session, GetString(root, "timestamp") ?? "", "tool",
                        "tool_result_doc", pasted, "pasted_content", false);
                    stored++;
                }
                (text, _) = SecretScrubber.Redact(text);
                string ts = GetString(root, "timestamp") ?? "";
                string uuid = GetString(root, "uuid") ?? "";
                string k = session + ":" + (uuid.Length > 0 ? uuid : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(role + "\0" + ts + "\0" + text))));
                if (IsDuplicate(connection, transaction, k, session, ts, role, text)) continue;
                Store(connection, transaction, k, session, ts, role, kind, text, null,
                    IsTrue(root, "isSidechain"));
                stored++;
            }
        }
        stored += StoreClassifiedEntries(connection, transaction, classified, session);
        SaveResume(connection, transaction, stateKey, path, consumed,
            beforePartial?.Reads ?? JsonSerializer.Serialize(readPaths), beforePartial?.Asks ?? JsonSerializer.Serialize(pass.OpenAskIds));
        transaction.Commit();
        sb.AppendLine($"  {session}: {stored} turn(s)");
        return stored;
    }

    // A transcript only grows. The stored offset is trusted when the file is still at least that long and
    // its first line (up to 4 KB) hashes the same; any other file is read from the start.
    private static long ResumeOffset(SqliteConnection connection, SqliteTransaction transaction, string stateKey, string path,
        Dictionary<string, string> readPaths, TranscriptClassifier.EntryPass pass)
    {
        using SqliteCommand find = connection.CreateCommand();
        find.Transaction = transaction;
        find.CommandText = "SELECT byte_offset,head_len,head_hash,open_reads,open_asks FROM chat_index_state WHERE path=$p";
        find.Parameters.AddWithValue("$p", stateKey);
        using SqliteDataReader reader = find.ExecuteReader();
        if (!reader.Read()) return 0;
        long offset = reader.GetInt64(0);
        int headLen = reader.GetInt32(1);
        if (offset <= 0 || headLen <= 0 || new FileInfo(path).Length < offset) return 0;
        if (HeadHash(path, headLen) is not { } now || now.Length != headLen || now.Hash != reader.GetString(2)) return 0;
        foreach ((string id, string source) in JsonSerializer.Deserialize<Dictionary<string, string>>(reader.GetString(3)) ?? []) readPaths[id] = source;
        pass.RestoreAskIds(JsonSerializer.Deserialize<List<string>>(reader.GetString(4)) ?? []);
        return offset;
    }

    private static void SaveResume(SqliteConnection connection, SqliteTransaction transaction, string stateKey, string path,
        long offset, string openReads, string openAsks)
    {
        (int Length, string Hash) head = offset > 0 && HeadHash(path, 0) is { } first ? first : (0, "");
        using SqliteCommand save = connection.CreateCommand();
        save.Transaction = transaction;
        save.CommandText = """
            INSERT INTO chat_index_state(path,byte_offset,head_len,head_hash,open_reads,open_asks)
            VALUES($p,$o,$l,$h,$r,$a)
            ON CONFLICT(path) DO UPDATE SET byte_offset=excluded.byte_offset,head_len=excluded.head_len,
                head_hash=excluded.head_hash,open_reads=excluded.open_reads,open_asks=excluded.open_asks
            """;
        save.Parameters.AddWithValue("$p", stateKey);
        save.Parameters.AddWithValue("$o", offset);
        save.Parameters.AddWithValue("$l", head.Length);
        save.Parameters.AddWithValue("$h", head.Hash);
        save.Parameters.AddWithValue("$r", openReads);
        save.Parameters.AddWithValue("$a", openAsks);
        save.ExecuteNonQuery();
    }

    /// <summary>Hash of the first <paramref name="length"/> bytes, or of the first line capped at 4 KB when
    /// length is 0. Null when the file cannot be read.</summary>
    private static (int Length, string Hash)? HeadHash(string path, int length)
    {
        try
        {
            using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            byte[] buffer = new byte[length > 0 ? length : 4096];
            int read = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
            if (length == 0)
            {
                int newline = Array.IndexOf(buffer, (byte)'\n', 0, read);
                length = newline >= 0 ? newline + 1 : read;
            }
            return (read < length ? read : length, Convert.ToHexString(SHA256.HashData(buffer.AsSpan(0, Math.Min(read, length)))));
        }
        catch (IOException) { return null; }
    }

    /// <summary>The owner's words the streaming pass above cannot see: an AskUserQuestion answer lives in
    /// <c>toolUseResult.answers</c> on a turn whose only block is a tool_result, and a mid-turn message is a
    /// <c>type: attachment</c> entry, not a user turn. Both come from the one transcript recogniser the
    /// PreCompact ledger uses (<see cref="TranscriptClassifier"/>), so the chat index and the ledger agree
    /// on what was said. Peers' queued messages are kept as agent_report, never as the owner's own words.</summary>
    private static int StoreClassifiedEntries(SqliteConnection connection, SqliteTransaction transaction,
        List<TranscriptClassifier.ClassifiedEntry> entries, string session)
    {
        int stored = 0;
        foreach (TranscriptClassifier.ClassifiedEntry entry in entries)
        {
            bool isPeer = entry.Who.StartsWith("Peer ", StringComparison.Ordinal);
            if (!isPeer && entry.Who is not ("User (answer)" or "User (mid-turn)")) continue;
            string text = isPeer ? $"{entry.Who}: {entry.Text}" : entry.Text;
            if (string.IsNullOrWhiteSpace(text)) continue;
            (text, _) = SecretScrubber.Redact(text);
            string kind = isPeer ? "agent_report" : "human";
            string k = session + ":" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(entry.Who + "\0" + entry.Timestamp + "\0" + text)));
            if (IsDuplicate(connection, transaction, k, session, entry.Timestamp, "user", text)) continue;
            Store(connection, transaction, k, session, entry.Timestamp, "user", kind, text, null, false);
            stored++;
        }
        return stored;
    }

    private static bool IsDuplicate(SqliteConnection connection, SqliteTransaction transaction, string key,
        string session, string ts, string role, string text)
    {
        using SqliteCommand find = connection.CreateCommand();
        find.Transaction = transaction;
        find.CommandText = "SELECT k FROM chat WHERE session=$session AND ts=$ts AND role=$role AND text=$text LIMIT 1";
        find.Parameters.AddWithValue("$session", session);
        find.Parameters.AddWithValue("$ts", ts);
        find.Parameters.AddWithValue("$role", role);
        find.Parameters.AddWithValue("$text", text);
        return find.ExecuteScalar() is string existing && existing != key;
    }

    private static void Store(SqliteConnection connection, SqliteTransaction transaction, string k, string session,
        string ts, string role, string kind, string text, string? sourcePath, bool sidechain)
    {
        (text, _) = SecretScrubber.Redact(text);
        using SqliteCommand previous = connection.CreateCommand();
        previous.Transaction = transaction;
        previous.CommandText = "SELECT text FROM chat WHERE k=$k";
        previous.Parameters.AddWithValue("$k", k);
        string? oldText = previous.ExecuteScalar() as string;
        using (SqliteCommand upsert = connection.CreateCommand())
        {
            upsert.Transaction = transaction;
            upsert.CommandText = """
                INSERT INTO chat(k,session,ts,role,text,kind,sidechain,source_path)
                VALUES($k,$se,$ts,$ro,$tx,$ki,$sc,$path)
                ON CONFLICT(k) DO UPDATE SET ts=excluded.ts,role=excluded.role,text=excluded.text,
                    kind=excluded.kind,sidechain=excluded.sidechain,source_path=excluded.source_path
                """;
            upsert.Parameters.AddWithValue("$k", k);
            upsert.Parameters.AddWithValue("$se", session);
            upsert.Parameters.AddWithValue("$ts", ts);
            upsert.Parameters.AddWithValue("$ro", role);
            upsert.Parameters.AddWithValue("$tx", text);
            upsert.Parameters.AddWithValue("$ki", kind);
            upsert.Parameters.AddWithValue("$sc", sidechain ? 1 : 0);
            upsert.Parameters.AddWithValue("$path", (object?)sourcePath ?? DBNull.Value);
            upsert.ExecuteNonQuery();
        }
        if (oldText == text) return;
        using (SqliteCommand fts = connection.CreateCommand())
        {
            fts.Transaction = transaction;
            fts.CommandText = oldText is null
                ? "INSERT INTO chat_fts(k,text) VALUES($k,$tx)"
                : "DELETE FROM chat_fts WHERE k=$k; INSERT INTO chat_fts(k,text) VALUES($k,$tx)";
            fts.Parameters.AddWithValue("$k", k);
            fts.Parameters.AddWithValue("$tx", text);
            fts.ExecuteNonQuery();
        }
    }

    private static bool ShouldKeepRead(string path, string? cwd, Dictionary<string, bool> cache)
    {
        if (cache.TryGetValue(path, out bool tracked)) return !tracked;
        string directory = Path.GetDirectoryName(path) ?? cwd ?? Directory.GetCurrentDirectory();
        if (!Directory.Exists(directory)) directory = cwd ?? Directory.GetCurrentDirectory();
        try
        {
            using Process process = new();
            process.StartInfo = new ProcessStartInfo("git")
            {
                WorkingDirectory = directory,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            process.StartInfo.ArgumentList.Add("ls-files");
            process.StartInfo.ArgumentList.Add("--error-unmatch");
            process.StartInfo.ArgumentList.Add("--");
            process.StartInfo.ArgumentList.Add(path);
            process.Start();
            Task<string> stdout = process.StandardOutput.ReadToEndAsync();
            Task<string> stderr = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(5000))
            {
                process.Kill(entireProcessTree: true);
                tracked = true;
            }
            else
            {
                Task.WhenAll(stdout, stderr).GetAwaiter().GetResult();
                tracked = process.ExitCode == 0;
            }
        }
        catch { tracked = true; }
        cache[path] = tracked;
        return !tracked;
    }

    private static string Classify(JsonElement root, string role, string text)
    {
        if (role == "assistant") return "assistant";
        string start = text.TrimStart();
        if (IsTrue(root, "isCompactSummary") ||
            start.StartsWith("This session is being continued", StringComparison.OrdinalIgnoreCase)) return "compaction_summary";
        if (start.StartsWith("<command-name>/", StringComparison.OrdinalIgnoreCase)) return "slash_command";
        if (start.StartsWith("Stop hook feedback:", StringComparison.OrdinalIgnoreCase) ||
            start.StartsWith("<command", StringComparison.OrdinalIgnoreCase)) return "hook_feedback";
        if (TryGetObjectProperty(root, "attributionSkill", out _) || start.StartsWith("<skill", StringComparison.OrdinalIgnoreCase) ||
            start.StartsWith("# Workflow authoring reference", StringComparison.OrdinalIgnoreCase)) return "skill_body";
        if (start.StartsWith("<task-notification>", StringComparison.OrdinalIgnoreCase)) return "agent_report";
        if (IsTrue(root, "isMeta") ||
            GetString(root, "promptSource") == "system" || start.StartsWith("<system-reminder>", StringComparison.OrdinalIgnoreCase))
            return "system_notice";
        if (IsTrue(root, "isSidechain")) return "agent_report";
        if (start.StartsWith("Check ", StringComparison.OrdinalIgnoreCase) && start.Contains("run ", StringComparison.OrdinalIgnoreCase)) return "loop_prompt";
        if (start.StartsWith('/') || PastedContent(start) is { } pasted &&
            (pasted.TrimStart().StartsWith('/') || pasted.Contains("\n/goal ", StringComparison.OrdinalIgnoreCase))) return "slash_command";
        return "human";
    }

    private static string? PastedContent(string text)
    {
        int open = text.IndexOf("<pasted_content", StringComparison.OrdinalIgnoreCase);
        if (open < 0) return null;
        int begin = text.IndexOf('>', open);
        if (begin < 0) return null;
        int end = text.IndexOf("</pasted_content", begin + 1, StringComparison.OrdinalIgnoreCase);
        if (end < 0 || text.IndexOf('>', end) < 0) return null;
        return text[(begin + 1)..end].Trim();
    }

    private static string? ExtractText(JsonElement message)
    {
        if (!TryGetObjectProperty(message, "content", out JsonElement content)) return null;
        if (content.ValueKind == JsonValueKind.String) return content.GetString();
        if (content.ValueKind != JsonValueKind.Array) return null;
        StringBuilder sb = new();
        foreach (JsonElement block in content.EnumerateArray())
        {
            if (block.ValueKind == JsonValueKind.Object && GetString(block, "type") == "text" && GetString(block, "text") is { } text)
                sb.AppendLine(text);
        }
        return sb.Length == 0 ? null : sb.ToString();
    }
}
