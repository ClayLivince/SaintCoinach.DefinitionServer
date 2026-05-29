using System.Collections.Concurrent;

using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace DefinitionServer.Services;

/// <summary>
/// Holds the current manifest (version + per-file SHA-256) in memory, keyed by repo-relative path
/// (e.g. <c>Definitions/Item.json</c>, <c>IconVersions/Global.json</c>, <c>IconRemarks.json</c>).
/// Built once at startup by hashing every stored file, then updated incrementally as submissions
/// are accepted. The version string is decoupled from the game version: <c>yyyymmdd-vNNNN</c>.
/// </summary>
public class ManifestService {
    private readonly ConcurrentDictionary<string, string> _hashes = new(StringComparer.Ordinal);
    private readonly object _versionLock = new();
    private string _version = string.Empty;

    public string Version {
        get { lock (_versionLock) return _version; }
    }

    /// <summary>Rebuild the hash map from disk and set the starting version.</summary>
    public void Initialize(DefinitionStore store, string? persistedVersion) {
        _hashes.Clear();
        foreach (var path in store.ListFiles()) {
            if (store.TryReadFile(path, out var text))
                _hashes[path] = DefinitionCanonicalizer.HashText(text);
        }
        lock (_versionLock)
            _version = string.IsNullOrWhiteSpace(persistedVersion) ? NewVersionFor(DateTime.UtcNow, null) : persistedVersion!;
    }

    public string GetManifestJson() {
        var files = new JObject();
        foreach (var kv in _hashes.OrderBy(k => k.Key, StringComparer.Ordinal))
            files[kv.Key] = kv.Value;

        var manifest = new JObject {
            ["version"] = Version,
            ["files"] = files
        };
        return JsonConvert.SerializeObject(manifest, Formatting.Indented);
    }

    /// <summary>
    /// Apply an accepted file: refresh its hash and bump the version. Returns the new version.
    /// </summary>
    public string ApplyAccepted(string relPath, string content) {
        _hashes[relPath] = DefinitionCanonicalizer.HashText(content);
        lock (_versionLock) {
            _version = NewVersionFor(DateTime.UtcNow, _version);
            return _version;
        }
    }

    private static string NewVersionFor(DateTime utcNow, string? current) {
        var today = utcNow.ToString("yyyyMMdd");
        var n = 1;
        if (current != null) {
            var dash = current.IndexOf("-v", StringComparison.Ordinal);
            if (dash > 0) {
                var datePart = current.Substring(0, dash);
                var numPart = current.Substring(dash + 2);
                if (datePart == today && int.TryParse(numPart, out var existing))
                    n = existing + 1;
            }
        }
        return $"{today}-v{n:D4}";
    }
}
