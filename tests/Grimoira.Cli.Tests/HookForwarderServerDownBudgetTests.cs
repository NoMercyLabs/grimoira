using System.Diagnostics;
using Grimoira.Cli.Tools;
using Xunit;

namespace Grimoira.Cli.Tests;

// Issue #3: with the server down, the hook path took about 1.8 s (connect 500 ms, retry spacing 200 ms, health
// check 1 s). SessionEnd hooks share a 1.5 s budget, and the slower test limit was 2 s.
public sealed class HookForwarderServerDownBudgetTests : IDisposable
{
    private static readonly TimeSpan Budget = TimeSpan.FromMilliseconds(1500);

    private readonly string _dataDir = Directory.CreateTempSubdirectory("grimoira-hook-budget-").FullName;

    public void Dispose() => Directory.Delete(_dataDir, recursive: true);

    [Fact]
    public void WithTheServerDownAndNothingToStartTheForwardEndsInsideTheBudget()
    {
        string missingServer = Path.Combine(_dataDir, "missing", "Grimoira.Server.exe");
        bool Ensure() => ServerAutoStart.EnsureRunning(_dataDir, missingServer);
        HookForwarder.Forward("SessionEnd", "{}", _dataDir, null, HookForwarder.Deadlines["SessionEnd"], Ensure);

        Stopwatch watch = Stopwatch.StartNew();
        string answer = HookForwarder.Forward("SessionEnd", "{}", _dataDir, null, HookForwarder.Deadlines["SessionEnd"], Ensure);
        watch.Stop();

        Assert.Equal("", answer);
        Assert.True(watch.Elapsed < Budget, $"the server-down path took {watch.ElapsedMilliseconds} ms; the budget is {Budget.TotalMilliseconds} ms");
    }
}
