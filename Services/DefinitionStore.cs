using System.Text;

using LibGit2Sharp;

namespace DefinitionServer.Services;

/// <summary>
/// Git-backed file storage. The working tree is the source of truth clients pull from; every
/// accepted submission is one commit authored as the submitting user, so the git history documents
/// who changed what and when.
///
/// Files are addressed by repo-relative path (forward-slash, e.g. <c>Definitions/Item.json</c>,
/// <c>IconVersions/Global.json</c>, <c>IconRemarks.json</c>) — the same keys used in the manifest
/// and mirrored locally on the client. Reads go straight through the filesystem (cheap, lock-free);
/// writes/commits are serialized because a LibGit2Sharp <see cref="Repository"/> is not thread-safe.
/// </summary>
public class DefinitionStore {
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
    private static readonly object CommitLock = new();

    public const string DefinitionsDir = "Definitions";
    public const string IconVersionsDir = "IconVersions";
    public const string RemarksFile = "IconRemarks.json";

    public string RepoPath { get; }

    public DefinitionStore(string repoPath) {
        RepoPath = Path.GetFullPath(repoPath);
    }

    public sealed class CommitResult {
        public bool Committed { get; init; }
        public string? CommitHash { get; init; }
    }

    /// <summary>
    /// Initialize the repo (if needed) and seed it on first run: definitions under
    /// <c>Definitions/</c>, plus an empty <c>IconRemarks.json</c>. Idempotent.
    /// </summary>
    public void EnsureSeeded(string seedSourceDir) {
        Directory.CreateDirectory(RepoPath);
        if (!Repository.IsValid(RepoPath))
            Repository.Init(RepoPath);

        var defDir = Path.Combine(RepoPath, DefinitionsDir);
        if (!Directory.Exists(defDir)) {
            if (!Directory.Exists(seedSourceDir))
                throw new DirectoryNotFoundException($"Seed source not found: {seedSourceDir}");

            Directory.CreateDirectory(defDir);
            foreach (var src in Directory.EnumerateFiles(seedSourceDir, "*.json", SearchOption.TopDirectoryOnly)) {
                var text = File.ReadAllText(src);
                File.WriteAllText(Path.Combine(defDir, Path.GetFileName(src)), text, Utf8NoBom);
            }
            var gameVer = Path.Combine(seedSourceDir, "game.ver");
            if (File.Exists(gameVer))
                File.Copy(gameVer, Path.Combine(defDir, "game.ver"), overwrite: true);
        }

        var remarks = Path.Combine(RepoPath, RemarksFile);
        if (!File.Exists(remarks))
            File.WriteAllText(remarks, "{}", Utf8NoBom);

        lock (CommitLock) {
            using var repo = new Repository(RepoPath);
            Commands.Stage(repo, "*");
            if (repo.RetrieveStatus(new StatusOptions()).IsDirty) {
                var sig = new Signature("DefinitionServer", "server@localhost", DateTimeOffset.Now);
                repo.Commit("Seed definitions and icon resources", sig, sig);
            }
        }
    }

    /// <summary>All tracked <c>*.json</c> files, as repo-relative forward-slash paths.</summary>
    public IEnumerable<string> ListFiles() =>
        Directory.EnumerateFiles(RepoPath, "*.json", SearchOption.AllDirectories)
            .Where(p => !p.Replace('\\', '/').Contains("/.git/"))
            .Select(ToRelative)
            .OrderBy(p => p, StringComparer.Ordinal);

    public bool TryReadFile(string relPath, out string text) {
        text = string.Empty;
        if (!TryResolve(relPath, out var full) || !File.Exists(full))
            return false;
        text = File.ReadAllText(full);
        return true;
    }

    /// <summary>Write a file (creating folders) and commit it as the given author.</summary>
    public CommitResult WriteAndCommit(string relPath, string content, string authorName, string authorEmail, string message) {
        if (!TryResolve(relPath, out var full))
            throw new InvalidOperationException($"Refusing to write outside repo: {relPath}");

        lock (CommitLock) {
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, content, Utf8NoBom);

            using var repo = new Repository(RepoPath);
            var rel = ToRelative(full);
            Commands.Stage(repo, rel);

            if (!repo.RetrieveStatus(new StatusOptions()).IsDirty)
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

    private string ToRelative(string fullPath) =>
        Path.GetRelativePath(RepoPath, fullPath).Replace('\\', '/');

    private bool TryResolve(string relPath, out string fullPath) {
        fullPath = string.Empty;
        if (string.IsNullOrWhiteSpace(relPath)) return false;
        var safe = relPath.Replace('\\', '/').TrimStart('/');
        var combined = Path.GetFullPath(Path.Combine(RepoPath, safe.Replace('/', Path.DirectorySeparatorChar)));
        if (combined != RepoPath &&
            !combined.StartsWith(RepoPath + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            return false; // escaped the repo
        fullPath = combined;
        return true;
    }
}
