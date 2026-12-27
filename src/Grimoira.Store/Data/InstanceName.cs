namespace Grimoira.Store.Data;

/// <summary>
/// The one rule for which store a folder belongs to: the outermost git repository it is in, so a
/// worktree and a repository nested in another one share the project's store. A folder in no repository
/// keeps a store that already has its name, and otherwise shares "default".
/// Linked into Grimoira.Cli as source, so it uses nothing else from Grimoira.
/// </summary>
public static class InstanceName
{
    private const string Default = "default";
    private const string WorktreeMarker = "/.git/worktrees/";

    public static string For(string directory, string dataDir)
    {
        string? repository = ProjectRepository(directory);
        string name = Slug(LastPart(repository ?? directory));
        if (name.Length == 0) return Default;

        bool isLooseFolder = repository is null && Directory.Exists(directory);
        bool hasStore = File.Exists(Path.Combine(dataDir, name, "grimoira.db"));
        return isLooseFolder && !hasStore ? Default : name;
    }

    /// <summary>Lowercase, letters/digits/-/_ only.</summary>
    public static string Slug(string text) =>
        new([.. text.ToLowerInvariant().Where(ch => char.IsLetterOrDigit(ch) || ch is '-' or '_')]);

    // A worktree lives outside its project, so the search upwards starts again from its main repository.
    private static string? ProjectRepository(string directory)
    {
        string? nearest = RepositoriesAbove(directory).FirstOrDefault();
        if (nearest is null) return null;

        string main = MainRepositoryOf(nearest);
        return MainRepositoryOf(RepositoriesAbove(main).LastOrDefault(main));
    }

    // Nearest first. A home folder under git (dotfiles) is not the project of everything in it.
    private static IEnumerable<string> RepositoriesAbove(string directory)
    {
        if (!Directory.Exists(directory)) yield break;

        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        for (DirectoryInfo? folder = new(directory); folder?.Parent is not null; folder = folder.Parent)
        {
            bool isHome = string.Equals(folder.FullName, home, StringComparison.OrdinalIgnoreCase);
            if (!isHome && Path.Exists(Path.Combine(folder.FullName, ".git"))) yield return folder.FullName;
        }
    }

    /// <summary>The repository a worktree belongs to; any other repository is its own.</summary>
    private static string MainRepositoryOf(string repository)
    {
        string gitFile = Path.Combine(repository, ".git");
        if (!File.Exists(gitFile)) return repository;

        string pointer = ReadPointer(gitFile);
        int marker = pointer.IndexOf(WorktreeMarker, StringComparison.OrdinalIgnoreCase);
        if (marker <= 0) return repository;

        string main = Path.GetFullPath(pointer[..marker], repository);
        return Directory.Exists(main) ? main : repository;
    }

    // One line: "gitdir: <path>". An unreadable file leaves the folder as its own repository.
    private static string ReadPointer(string gitFile)
    {
        try { return File.ReadAllText(gitFile).Replace("gitdir:", "").Trim().Replace('\\', '/'); }
        catch (IOException) { return ""; }
        catch (UnauthorizedAccessException) { return ""; }
    }

    private static string LastPart(string path) => Path.GetFileName(path.TrimEnd('/', '\\'));
}
