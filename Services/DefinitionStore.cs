using System.Text;

using LibGit2Sharp;

namespace DefinitionServer.Services;

/// <summary>
/// Git-backed storage for definition files. The working tree is the source of truth that
/// clients pull from; every accepted submission is one commit authored as the submitting user,
/// so the git history documents who changed what and when.
///
/// Reads go straight through the filesystem (cheap, lock-free). Writes/commits are serialized
/// behind a lock because a LibGit2Sharp <see cref="Repository"/> is not thread-safe.
/// </summary>
public class DefinitionStore {
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
    private static readonly object CommitLock = new();

    public string RepoPath { get; }

    public DefinitionStore(string repoPath) {
        RepoPath = Path.GetFullPath(repoPath);
    }

    public sealed class CommitResult {
        public bool Committed { get; init; }
        public string? CommitHash { get; init; }
    }

    /// <summary>
    /// Initialize the repo (if needed) and seed it from <paramref name="seedSourceDir"/> on first run.
    /// Idempotent: if the repo already has definition files, seeding is skipped.
    /// </summary>
    public void EnsureSeeded(string seedSourceDir) {
        Directory.CreateDirectory(RepoPath);

        if (!Repository.IsValid(RepoPath))
            Repository.Init(RepoPath);

        var alreadyHasFiles = Directory.EnumerateFiles(RepoPath, "*.json", SearchOption.TopDirectoryOnly).Any();
        if (alreadyHasFiles)
            return;

        if (!Directory.Exists(seedSourceDir))
            throw new DirectoryNotFoundException($"Seed source not found: {seedSourceDir}");

        foreach (var src in Directory.EnumerateFiles(seedSourceDir, "*.json", SearchOption.TopDirectoryOnly)) {
            var text = File.ReadAllText(src);
            File.WriteAllText(Path.Combine(RepoPath, Path.GetFileName(src)), text, Utf8NoBom);
        }

        var gameVer = Path.Combine(seedSourceDir, "game.ver");
        if (File.Exists(gameVer))
            File.Copy(gameVer, Path.Combine(RepoPath, "game.ver"), overwrite: true);

        lock (CommitLock) {
            using var repo = new Repository(RepoPath);
            Commands.Stage(repo, "*");
            var sig = new Signature("DefinitionServer", "server@localhost", DateTimeOffset.Now);
            repo.Commit("Seed definitions", sig, sig);
        }
    }

    public IEnumerable<string> ListSheets() =>
        Directory.EnumerateFiles(RepoPath, "*.json", SearchOption.TopDirectoryOnly)
            .Select(p => Path.GetFileNameWithoutExtension(p)!)
            .OrderBy(n => n, StringComparer.Ordinal);

    public bool TryReadSheet(string sheet, out string text) {
        text = string.Empty;
        var path = SheetPath(sheet);
        if (!IsInsideRepo(path) || !File.Exists(path))
            return false;
        text = File.ReadAllText(path);
        return true;
    }

    /// <summary>Write the canonical text for a sheet and commit it as the given author.</summary>
    public CommitResult WriteAndCommit(string sheet, string canonicalJson, string authorName, string authorEmail, string message) {
        var path = SheetPath(sheet);
        if (!IsInsideRepo(path))
            throw new InvalidOperationException($"Refusing to write outside repo: {sheet}");

        lock (CommitLock) {
            File.WriteAllText(path, canonicalJson, Utf8NoBom);

            using var repo = new Repository(RepoPath);
            Commands.Stage(repo, Path.GetFileName(path));

            var status = repo.RetrieveStatus(new StatusOptions());
            if (!status.IsDirty)
                return new CommitResult { Committed = false };

            var author = new Signature(
                string.IsNullOrWhiteSpace(authorName) ? "unknown" : authorName,
                string.IsNullOrWhiteSpace(authorEmail) ? "unknown@localhost" : authorEmail,
                DateTimeOffset.Now);
            var committer = new Signature("DefinitionServer", "server@localhost", DateTimeOffset.Now);
            var commit = repo.Commit(message, author, committer);
            return new CommitResult { Committed = true, CommitHash = commit.Sha };
        }
    }

    private string SheetPath(string sheet) => Path.GetFullPath(Path.Combine(RepoPath, sheet + ".json"));

    private bool IsInsideRepo(string fullPath) =>
        fullPath.StartsWith(RepoPath + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
        fullPath.StartsWith(RepoPath, StringComparison.Ordinal) && Path.GetDirectoryName(fullPath) == RepoPath;
}
