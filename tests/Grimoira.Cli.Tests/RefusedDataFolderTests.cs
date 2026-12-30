using System.Security.AccessControl;
using System.Security.Principal;
using Grimoira.Cli.Tools;
using Xunit;

namespace Grimoira.Cli.Tests;

/// <summary>
/// A sandboxed process may read the data folder but not write in it. The pipe of the running server refuses it too,
/// so the CLI took the server for down and started a second one, which could not open its lock and crashed.
/// </summary>
public sealed class RefusedDataFolderTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("grimoira-refused-").FullName;
    private readonly string _dataDir;
    private readonly string _started;
    private readonly string _serverExe;

    public RefusedDataFolderTests()
    {
        _dataDir = Directory.CreateDirectory(Path.Combine(_root, "data")).FullName;
        _started = Path.Combine(_root, "started");
        _serverExe = WriteStandInServer();
        SetWriting(refused: true);
    }

    public void Dispose()
    {
        SetWriting(refused: false);
        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void NoServerIsStartedForAFolderThisProcessMayNotWriteIn()
    {
        Assert.False(ServerAutoStart.EnsureRunning(_dataDir, _serverExe));

        Assert.False(File.Exists(_started), "a server was started for a data folder it cannot use");
    }

    [Fact]
    public void AVerbSaysThatTheFolderRefusesThisProcess()
    {
        (_, string stderr, int exit) = BuiltCli.Run(["todos"], _dataDir, new Dictionary<string, string> { ["GRIMOIRA_SERVER_EXE"] = _serverExe });

        Assert.Equal(1, exit);
        Assert.Contains("may not write in the data folder", stderr);
    }

    /// <summary>Stands in for the server: it only leaves a file that tells it was started.</summary>
    private string WriteStandInServer()
    {
        if (OperatingSystem.IsWindows())
        {
            string command = Path.Combine(_root, "server.cmd");
            File.WriteAllText(command, $"@echo started> \"{_started}\"\r\n");
            return command;
        }
        string script = Path.Combine(_root, "server.sh");
        File.WriteAllText(script, $"#!/bin/sh\necho started > \"{_started}\"\n");
        File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return script;
    }

    private void SetWriting(bool refused)
    {
        if (!OperatingSystem.IsWindows())
        {
            UnixFileMode reading = UnixFileMode.UserRead | UnixFileMode.UserExecute;
            File.SetUnixFileMode(_dataDir, refused ? reading : reading | UnixFileMode.UserWrite);
            return;
        }
        DirectoryInfo folder = new(_dataDir);
        DirectorySecurity security = folder.GetAccessControl();
        FileSystemAccessRule rule = new(WindowsIdentity.GetCurrent().Name, FileSystemRights.CreateFiles, AccessControlType.Deny);
        if (refused) security.AddAccessRule(rule);
        else security.RemoveAccessRule(rule);
        folder.SetAccessControl(security);
    }
}
