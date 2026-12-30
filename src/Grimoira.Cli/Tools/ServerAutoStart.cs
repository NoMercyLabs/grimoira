using System.Diagnostics;

namespace Grimoira.Cli.Tools;

/// <summary>
/// The one start-and-wait path for Grimoira.Server, shared by `grimoira hook SessionStart` (slice 28) and the thin
/// client (slice 29d). Server up: reused, nothing started. Server down: the published server is started
/// detached, then /health is polled for a bounded time. Never throws; the caller decides what a server that
/// still does not answer means (the hook stays quiet, the thin client prints one line and exits 1).
/// </summary>
public static class ServerAutoStart
{
    /// <summary>Under the 15 s SessionStart timeout in hooks.json.</summary>
    public static readonly TimeSpan DefaultMaxWait = TimeSpan.FromSeconds(10);

    /// <summary>How long one /health probe waits. A running server answers in milliseconds; a longer wait only
    /// delays the server-down hook path past its 1.5 s budget (connect 500 ms + retry 200 ms + this).</summary>
    public static readonly TimeSpan HealthProbeTimeout = TimeSpan.FromMilliseconds(300);

    /// <summary>True when /health answers, before or after a start.</summary>
    public static bool EnsureRunning(Func<bool> isHealthy, Func<bool> tryStart, TimeSpan maxWait, TimeSpan pollInterval)
    {
        try
        {
            if (isHealthy()) return true;
            if (!tryStart()) return false;

            Stopwatch sw = Stopwatch.StartNew();
            while (sw.Elapsed < maxWait)
            {
                Thread.Sleep(pollInterval);
                if (isHealthy()) return true;
            }
        }
        catch
        {
            // A failed probe or start is the same as a server that does not answer.
        }
        return false;
    }

    /// <summary><see cref="EnsureRunning(Func{bool}, Func{bool}, TimeSpan, TimeSpan)"/> on the real data
    /// directory and server path: <see cref="DefaultDataDir"/> and <see cref="DefaultServerExe"/>.</summary>
    public static bool EnsureRunning() => EnsureRunning(DefaultDataDir(), DefaultServerExe());

    /// <summary><see cref="EnsureRunning(Func{bool}, Func{bool}, TimeSpan, TimeSpan)"/> on one data directory and
    /// server executable.</summary>
    public static bool EnsureRunning(string dataDir, string serverExe) => EnsureRunning(
        () => IsHealthy(dataDir, HealthProbeTimeout),
        () => MayWrite(dataDir) && StartDetached(serverExe),
        DefaultMaxWait,
        TimeSpan.FromMilliseconds(250));

    /// <summary>False when this process is refused in the data directory, as in a sandbox. The running server's pipe
    /// refuses it too, so it looks down from here, and a server started from here could not open its lock.</summary>
    private static bool MayWrite(string dataDir)
    {
        try
        {
            string probe = Path.Combine(dataDir, $".write-check-{Guid.NewGuid():N}");
            using FileStream file = new(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, bufferSize: 1, FileOptions.DeleteOnClose);
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
        catch (IOException)
        {
            // No folder yet (the server makes it) or a full disk: the server itself says what is wrong.
            return true;
        }
    }

    /// <summary>Why no server answers for <paramref name="dataDir"/> after <see cref="EnsureRunning(string, string)"/>.</summary>
    public static string WhyDown(string dataDir, string serverExe)
    {
        if (!File.Exists(serverExe)) return $"no server to start at {serverExe}";
        return MayWrite(dataDir)
            ? $"started {serverExe}, but it did not answer within {DefaultMaxWait.TotalSeconds:0} s"
            : "this process may not write in the data folder, so it cannot reach or start the server";
    }

    /// <summary>The data directory ("realm") Grimoira.Server uses, and so the pipe/socket it is reached on is
    /// derived from: <c>GRIMOIRA_DATA_DIR</c>, else <c>~/.grimoira</c>.</summary>
    public static string DefaultDataDir() => ServerAddress.ResolveDataDir();

    /// <summary>The server at <c>GRIMOIRA_SERVER_EXE</c>, else <see cref="DefaultServerPath"/> beside this CLI.</summary>
    public static string DefaultServerExe() =>
        Environment.GetEnvironmentVariable("GRIMOIRA_SERVER_EXE") is { Length: > 0 } exe
            ? exe
            : DefaultServerPath(AppContext.BaseDirectory);

    /// <summary>
    /// The published server: <c>&lt;plugin root&gt;/bin-server/Grimoira.Server(.exe)</c>, the sibling of the
    /// CLI's <c>bin-cli</c>.
    /// </summary>
    public static string DefaultServerPath(string cliDirectory)
    {
        string name = OperatingSystem.IsWindows() ? "Grimoira.Server.exe" : "Grimoira.Server";
        return Path.GetFullPath(Path.Combine(cliDirectory.TrimEnd('/', '\\'), "..", "bin-server", name));
    }

    public static bool IsHealthy(string dataDir, TimeSpan timeout)
    {
        try
        {
            using HttpClient client = PipeConnection.CreateClient(dataDir, timeout);
            using HttpResponseMessage response = client.GetAsync("/health").GetAwaiter().GetResult();
            return response.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    public static bool StartDetached(string serverPath)
    {
        if (!File.Exists(serverPath)) return false;
        // The server must not hold this CLI's stdout/stderr pipes: whoever reads them (a script, a hook
        // runner, a test) would wait for end-of-stream until the server exits. On Windows CreateProcess
        // passes every inheritable handle, so only ShellExecute (no handle inheritance) avoids that; it takes
        // this process's environment, so the two project variables are cleared around the start. On Unix
        // .NET marks its own descriptors close-on-exec, so redirecting stdio and closing our ends is enough.
        bool windows = OperatingSystem.IsWindows();
        ProcessStartInfo psi = new(serverPath)
        {
            UseShellExecute = windows,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            WorkingDirectory = Path.GetDirectoryName(serverPath) ?? "",
            RedirectStandardInput = !windows,
            RedirectStandardOutput = !windows,
            RedirectStandardError = !windows,
        };
        // The server serves every project through headers; it must not pin itself to this session's one.
        string[] pinned = ["CLAUDE_PROJECT_DIR", "GRIMOIRA_INSTANCE"];
        Dictionary<string, string?> saved = pinned.ToDictionary(n => n, Environment.GetEnvironmentVariable);
        try
        {
            if (windows) foreach (string name in pinned) Environment.SetEnvironmentVariable(name, null);
            else foreach (string name in pinned) psi.Environment.Remove(name);
            using Process? process = Process.Start(psi);
            if (process is null) return false;
            if (!windows)
            {
                process.StandardInput.Close();
                process.StandardOutput.Close();
                process.StandardError.Close();
            }
            return true;
        }
        finally
        {
            if (windows) foreach ((string name, string? value) in saved) Environment.SetEnvironmentVariable(name, value);
        }
    }
}
