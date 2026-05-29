using DefinitionServer.Data;

using Microsoft.EntityFrameworkCore;

using Newtonsoft.Json.Linq;

namespace DefinitionServer.Services;

/// <summary>
/// Orchestrates the submit pipeline for every resource kind: authenticate (user + PIN), throttle,
/// then dispatch by kind.
/// <list type="bullet">
///   <item><b>definition</b> / <b>remark</b> — validate, then Tier-2 auto-accept (replace file) or Tier-1 queue for review.</item>
///   <item><b>iconversion</b> — validate, earliest-wins merge into the stored map, always auto-accept; the raw submission is retained for recompute.</item>
/// </list>
/// Every path writes an <see cref="AuditEntry"/>.
/// </summary>
public class SubmissionService {
    public const string VersionMetaKey = "current_version";

    private readonly AppDbContext _db;
    private readonly DefinitionStore _store;
    private readonly ManifestService _manifest;
    private readonly RateLimiter _limiter;

    public SubmissionService(AppDbContext db, DefinitionStore store, ManifestService manifest, RateLimiter limiter) {
        _db = db;
        _store = store;
        _manifest = manifest;
        _limiter = limiter;
    }

    public sealed class Outcome {
        public bool Ok { get; init; }
        public string? Status { get; init; }   // "accepted" | "pending"
        public string? NewVersion { get; init; }
        public string? Message { get; init; }
        public string? Error { get; init; }

        public static Outcome Fail(string error) => new() { Ok = false, Error = error };
    }

    /// <summary>Repo-relative path for a resource kind + key.</summary>
    public static string ResourcePath(string kind, string key) => kind switch {
        "remark" => DefinitionStore.RemarksFile,
        "iconversion" => $"{DefinitionStore.IconVersionsDir}/{key}.json",
        _ => $"{DefinitionStore.DefinitionsDir}/{key}.json",
    };

    public async Task<Outcome> SubmitAsync(string username, string pin, string kind, string key, string json, string? ip) {
        username = (username ?? string.Empty).Trim();
        kind = string.IsNullOrWhiteSpace(kind) ? "definition" : kind.Trim();
        key = (key ?? string.Empty).Trim();
        if (kind == "remark") key = "IconRemarks";

        if (string.IsNullOrEmpty(username) || string.IsNullOrEmpty(key))
            return await RejectAsync(null, username, kind, key, "missing user or key", ip);

        var user = await _db.Users.FirstOrDefaultAsync(u => u.Username == username);
        if (user == null || !user.IsActive)
            return await RejectAsync(user?.Id, username, kind, key, "unknown or inactive user", ip);

        if (_limiter.IsLockedOut(username))
            return await RejectAsync(user.Id, username, kind, key, "too many failed PIN attempts", ip);

        if (!PasswordHasher.Verify(pin ?? string.Empty, user.PinHash)) {
            _limiter.RecordBadPin(username);
            return await RejectAsync(user.Id, username, kind, key, "bad pin", ip);
        }
        _limiter.ResetBadPins(username);

        if (!_limiter.TryConsumeSubmit(username, out var rlError))
            return await RejectAsync(user.Id, username, kind, key, rlError!, ip);

        return kind switch {
            "iconversion" => await SubmitIconVersionsAsync(user, key, json ?? string.Empty, ip),
            "remark" => await SubmitDefinitionLikeAsync(user, kind, key, CanonicalizeRemark(json), ip),
            "definition" => await SubmitDefinitionLikeAsync(user, kind, key, CanonicalizeDefinition(key, json), ip),
            _ => await RejectAsync(user.Id, username, kind, key, $"unknown kind '{kind}'", ip),
        };
    }

    // ---------- definition / remark (review pipeline) ----------

    private static (bool ok, string? error, string? canonical) CanonicalizeDefinition(string key, string? json) {
        var r = DefinitionCanonicalizer.Canonicalize(key, json ?? string.Empty);
        return (r.Ok, r.Error, r.CanonicalJson);
    }

    private static (bool ok, string? error, string? canonical) CanonicalizeRemark(string? json) =>
        IconResources.CanonicalizeRemark(json ?? string.Empty);

    private async Task<Outcome> SubmitDefinitionLikeAsync(User user, string kind, string key,
            (bool ok, string? error, string? canonical) canon, string? ip) {
        if (!canon.ok)
            return await RejectAsync(user.Id, user.Username, kind, key, canon.error!, ip);

        if (user.Tier >= 2)
            return await AcceptResourceAsync(user.Username, user.GitName, user.GitEmail, kind, key,
                                             canon.canonical!, reviewedBy: null, ip: ip, userId: user.Id);

        _db.PendingSubmissions.Add(new PendingSubmission {
            UserId = user.Id,
            Username = user.Username,
            Kind = kind,
            Sheet = key,
            CanonicalJson = canon.canonical!,
            Ip = ip,
            Status = SubmissionStatus.Pending
        });
        await _db.SaveChangesAsync();
        await AuditAsync(user.Id, user.Username, kind, key, SubmissionStatus.Pending, "queued for review", null, null, ip);
        return new Outcome { Ok = true, Status = "pending", Message = "Submitted for review." };
    }

    // ---------- icon versions (auto-merge, earliest-wins) ----------

    private async Task<Outcome> SubmitIconVersionsAsync(User user, string clientType, string json, string? ip) {
        var (ok, error, incoming) = IconResources.ParseVersionMap(json);
        if (!ok)
            return await RejectAsync(user.Id, user.Username, "iconversion", clientType, error!, ip);

        // Always retain the raw contribution so the map can be recomputed later.
        _db.IconVersionContributions.Add(new IconVersionContribution {
            UserId = user.Id,
            Username = user.Username,
            ClientType = clientType,
            Json = json,
            EntryCount = incoming!.Count,
            Ip = ip
        });
        await _db.SaveChangesAsync();

        var path = ResourcePath("iconversion", clientType);
        var current = _store.TryReadFile(path, out var t) && !string.IsNullOrWhiteSpace(t)
            ? JObject.Parse(t) : new JObject();
        var (merged, changed) = IconResources.MergeEarliest(current, incoming);

        string version;
        string? commitHash = null;
        if (changed) {
            var text = IconResources.SerializeVersionMap(merged);
            var commit = _store.WriteAndCommit(path, text, user.GitName, user.GitEmail,
                $"{path}: icon versions from {user.Username}");
            commitHash = commit.CommitHash;
            version = commit.Committed ? _manifest.ApplyAccepted(path, text) : _manifest.Version;
            if (commit.Committed) await SetMetaAsync(VersionMetaKey, version);
        } else {
            version = _manifest.Version;
        }

        await AuditAsync(user.Id, user.Username, "iconversion", clientType, SubmissionStatus.Accepted,
                         changed ? $"merged {incoming.Count} entries" : "no new earliest versions",
                         version, commitHash, ip);

        return new Outcome { Ok = true, Status = "accepted", NewVersion = version,
                             Message = changed ? "Merged." : "No new earliest versions." };
    }

    /// <summary>Rebuild a client type's authoritative map from all retained raw contributions.</summary>
    public async Task<Outcome> RecomputeIconVersionsAsync(string clientType, string adminUsername) {
        var contributions = await _db.IconVersionContributions
            .Where(c => c.ClientType == clientType)
            .OrderBy(c => c.SubmittedAt)
            .ToListAsync();

        var merged = new JObject();
        foreach (var c in contributions) {
            try {
                var (ok, _, map) = IconResources.ParseVersionMap(c.Json);
                if (ok) (merged, _) = IconResources.MergeEarliest(merged, map!);
            } catch { /* skip a malformed contribution */ }
        }

        var path = ResourcePath("iconversion", clientType);
        var text = IconResources.SerializeVersionMap(merged);
        var commit = _store.WriteAndCommit(path, text, "DefinitionServer", "server@localhost",
            $"{path}: recomputed by {adminUsername}");
        var version = commit.Committed ? _manifest.ApplyAccepted(path, text) : _manifest.Version;
        if (commit.Committed) await SetMetaAsync(VersionMetaKey, version);

        await AuditAsync(null, adminUsername, "iconversion", clientType, SubmissionStatus.Accepted,
                         "recomputed from raw contributions", version, commit.CommitHash, null);
        return new Outcome { Ok = true, Status = "accepted", NewVersion = version };
    }

    // ---------- review queue (definition / remark) ----------

    public async Task<Outcome> ApprovePendingAsync(int pendingId, string adminUsername) {
        var pending = await _db.PendingSubmissions.FindAsync(pendingId);
        if (pending == null || pending.Status != SubmissionStatus.Pending)
            return Outcome.Fail("pending submission not found");

        var user = await _db.Users.FindAsync(pending.UserId);
        var outcome = await AcceptResourceAsync(pending.Username,
            user?.GitName ?? pending.Username, user?.GitEmail ?? "unknown@localhost",
            pending.Kind, pending.Sheet, pending.CanonicalJson,
            reviewedBy: adminUsername, ip: pending.Ip, userId: pending.UserId);

        pending.Status = SubmissionStatus.Accepted;
        pending.ReviewedBy = adminUsername;
        pending.ReviewedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        return outcome;
    }

    public async Task RejectPendingAsync(int pendingId, string adminUsername, string note) {
        var pending = await _db.PendingSubmissions.FindAsync(pendingId);
        if (pending == null || pending.Status != SubmissionStatus.Pending)
            return;

        pending.Status = SubmissionStatus.Rejected;
        pending.ReviewedBy = adminUsername;
        pending.ReviewedAt = DateTime.UtcNow;
        pending.ReviewNote = note;
        await _db.SaveChangesAsync();
        await AuditAsync(pending.UserId, pending.Username, pending.Kind, pending.Sheet, SubmissionStatus.Rejected,
                         $"rejected by {adminUsername}: {note}", null, null, pending.Ip);
    }

    // ---------- shared accept + audit ----------

    private async Task<Outcome> AcceptResourceAsync(string username, string gitName, string gitEmail,
            string kind, string key, string canonical, string? reviewedBy, string? ip, int? userId) {
        var path = ResourcePath(kind, key);
        var message = reviewedBy == null
            ? $"{path}: submit by {username}"
            : $"{path}: submit by {username} (approved by {reviewedBy})";

        var commit = _store.WriteAndCommit(path, canonical, gitName, gitEmail, message);

        string version;
        if (commit.Committed) {
            version = _manifest.ApplyAccepted(path, canonical);
            await SetMetaAsync(VersionMetaKey, version);
        } else {
            version = _manifest.Version; // identical content — no bump
        }

        await AuditAsync(userId, username, kind, key, SubmissionStatus.Accepted,
                         commit.Committed ? null : "no change", version, commit.CommitHash, ip);
        return new Outcome { Ok = true, Status = "accepted", NewVersion = version };
    }

    private async Task<Outcome> RejectAsync(int? userId, string username, string kind, string key, string reason, string? ip) {
        await AuditAsync(userId, username, kind, key, SubmissionStatus.Rejected, reason, null, null, ip);
        return Outcome.Fail(reason);
    }

    private async Task AuditAsync(int? userId, string username, string kind, string key, SubmissionStatus status,
            string? reason, string? version, string? commit, string? ip) {
        _db.AuditEntries.Add(new AuditEntry {
            UserId = userId,
            Username = username,
            Kind = kind,
            Sheet = key,
            Status = status,
            Reason = reason,
            ResultVersion = version,
            CommitHash = commit,
            Ip = ip
        });
        await _db.SaveChangesAsync();
    }

    private async Task SetMetaAsync(string key, string value) {
        var row = await _db.Meta.FindAsync(key);
        if (row == null)
            _db.Meta.Add(new Meta { Key = key, Value = value });
        else
            row.Value = value;
        await _db.SaveChangesAsync();
    }
}
