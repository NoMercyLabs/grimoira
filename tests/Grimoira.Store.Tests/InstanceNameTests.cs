using Grimoira.Store.Data;
using Xunit;

namespace Grimoira.Store.Tests;

/// <summary>One project has one store, whatever folder of it a session starts in.</summary>
public sealed class InstanceNameTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "grimoira-instance-" + Guid.NewGuid().ToString("N"));
    private readonly string _dataDir;

    public InstanceNameTests()
    {
        _dataDir = Path.Combine(_root, "data");
        Directory.CreateDirectory(_dataDir);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Folder(params string[] parts)
    {
        string path = Path.Combine([_root, .. parts]);
        Directory.CreateDirectory(path);
        return path;
    }

    private string Repository(params string[] parts)
    {
        string path = Folder(parts);
        Directory.CreateDirectory(Path.Combine(path, ".git", "worktrees"));
        return path;
    }

    private string Worktree(string repository, string name)
    {
        string path = Folder("worktrees", name);
        string gitDir = Path.Combine(repository, ".git", "worktrees", name).Replace('\\', '/');
        Directory.CreateDirectory(gitDir);
        File.WriteAllText(Path.Combine(path, ".git"), $"gitdir: {gitDir}\n");
        return path;
    }

    private string NameOf(string folder) => InstanceName.For(folder, _dataDir);

    [Fact]
    public void ARepositoryHasItsOwnName() => Assert.Equal("acme", NameOf(Repository("Acme")));

    [Fact]
    public void AFolderInsideARepositoryUsesTheRepository()
    {
        Repository("Acme");

        Assert.Equal("acme", NameOf(Folder("Acme", "src", "tools")));
    }

    [Fact]
    public void ARepositoryInsideAnotherUsesTheOuterOne()
    {
        Repository("Acme");

        Assert.Equal("acme", NameOf(Repository("Acme", "server", "acme-server")));
    }

    [Fact]
    public void AWorktreeUsesTheRepositoryItBelongsTo()
        => Assert.Equal("acme", NameOf(Worktree(Repository("Acme"), "acme-fix-1")));

    [Fact]
    public void AWorktreeOfANestedRepositoryUsesTheOuterOne()
    {
        Repository("Acme");
        string nested = Repository("Acme", "server", "acme-server");

        Assert.Equal("acme", NameOf(Worktree(nested, "acme-server-fix-1")));
    }

    [Fact]
    public void AWorktreeWhoseRepositoryIsGoneKeepsItsOwnName()
    {
        string path = Folder("worktrees", "orphan");
        File.WriteAllText(Path.Combine(path, ".git"), "gitdir: " + Path.Combine(_root, "gone", ".git", "worktrees", "orphan"));

        Assert.Equal("orphan", NameOf(path));
    }

    [Fact]
    public void ALooseFolderSharesTheDefaultStore() => Assert.Equal("default", NameOf(Folder("scratch")));

    [Fact]
    public void ALooseFolderThatHasAStoreKeepsIt()
    {
        Folder("data", "cafe");
        File.WriteAllText(Path.Combine(_dataDir, "cafe", "grimoira.db"), "");

        Assert.Equal("cafe", NameOf(Folder("Cafe")));
    }

    [Fact]
    public void AFolderThatIsNotOnThisMachineIsNamedByItsPath()
        => Assert.Equal("nomercy", NameOf("/elsewhere/NoMercy/"));
}
