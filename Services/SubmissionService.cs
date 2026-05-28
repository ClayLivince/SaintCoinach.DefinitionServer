using DefinitionServer.Data;

using Microsoft.EntityFrameworkCore;

namespace DefinitionServer.Services;

/// <summary>
/// Orchestrates the submit pipeline: authenticate (user + PIN), throttle, validate/canonicalize,
/// then either auto-accept (Tier 2) or queue for review (Tier 1). Also drives admin approve/reject.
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

    public async Task<Outcome> SubmitAsync(string username, string pin, string sheet, string json, string? ip) {
        username = (username ?? string.Empty).Trim();
        sheet = (sheet ?? string.Empty).Trim();

        if (string.IsNullOrEmpty(username) || string.IsNullOrEmpty(sheet))
            return await RejectAsync(null, username, sheet, "missing user or sheet", ip);

        var user = await _db.Users.FirstOrDefaultAsync(u => u.Username == username);
        if (user == null || !user.IsActive)
            return await RejectAsync(user?.Id, username, sheet, "unknown or inactive user", ip);

        if (_limiter.IsLockedOut(username))
            return await RejectAsync(user.Id, username, sheet, "too many failed PIN attempts", ip);

        if (!PasswordHasher.Verify(pin ?? string.Empty, user.PinHash)) {
            _limiter.RecordBadPin(username);
            return await RejectAsync(user.Id, username, sheet, "bad pin", ip);
        }
        _limiter.ResetBadPins(username);

        if (!_limiter.TryConsumeSubmit(username, out var rlError))
            return await RejectAsync(user.Id, username, sheet, rlError!, ip);

        var canon = DefinitionCanonicalizer.Canonicalize(sheet, json ?? string.Empty);
        if (!canon.Ok)
            return await RejectAsync(user.Id, username, sheet, canon.Error!, ip);

        if (user.Tier >= 2)
            return await AcceptAsync(user.Username, user.GitName, user.GitEmail, sheet, canon.CanonicalJson!,
                                     reviewedBy: null, ip: ip, userId: user.Id);

        // Tier 1 → queue for review.
        _db.PendingSubmissions.Add(new PendingSubmission {
            UserId = user.Id,
            Username = user.Username,
            Sheet = sheet,
            CanonicalJson = canon.CanonicalJson!,
            Ip = ip,
            Status = SubmissionStatus.Pending
        });
        await _db.SaveChangesAsync();
        await AuditAsync(user.Id, user.Username, sheet, SubmissionStatus.Pending, "queued for review", null, null, ip);

        return new Outcome { Ok = true, Status = "pending", Message = "Submitted for review." };
    }

    /// <summary>Approve a queued submission, committing it under the original submitter's identity.</summary>
    public async Task<Outcome> ApprovePendingAsync(int pendingId, string adminUsername) {
        var pending = await _db.PendingSubmissions.FindAsync(pendingId);
        if (pending == null || pending.Status != SubmissionStatus.Pending)
            return Outcome.Fail("pending submission not found");

        var user = await _db.Users.FindAsync(pending.UserId);
        var outcome = await AcceptAsync(pending.Username,
            user?.GitName ?? pending.Username, user?.GitEmail ?? "unknown@localhost",
            pending.Sheet, pending.CanonicalJson, reviewedBy: adminUsername, ip: pending.Ip, userId: pending.UserId);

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
        await AuditAsync(pending.UserId, pending.Username, pending.Sheet, SubmissionStatus.Rejected,
                         $"rejected by {adminUsername}: {note}", null, null, pending.Ip);
    }

    private async Task<Outcome> AcceptAsync(string username, string gitName, string gitEmail,
            string sheet, string canonicalJson, string? reviewedBy, string? ip, int? userId) {
        var message = reviewedBy == null
            ? $"{sheet}: submit by {username}"
            : $"{sheet}: submit by {username} (approved by {reviewedBy})";

        var commit = _store.WriteAndCommit(sheet, canonicalJson, gitName, gitEmail, message);

        string version;
        if (commit.Committed) {
            version = _manifest.ApplyAccepted(sheet, canonicalJson);
            await SetMetaAsync(VersionMetaKey, version);
        } else {
            version = _manifest.Version; // identical content — no bump
        }

        await AuditAsync(userId, username, sheet, SubmissionStatus.Accepted,
                         commit.Committed ? null : "no change", version, commit.CommitHash, ip);

        return new Outcome { Ok = true, Status = "accepted", NewVersion = version };
    }

    private async Task<Outcome> RejectAsync(int? userId, string username, string sheet, string reason, string? ip) {
        await AuditAsync(userId, username, sheet, SubmissionStatus.Rejected, reason, null, null, ip);
        return Outcome.Fail(reason);
    }

    private async Task AuditAsync(int? userId, string username, string sheet, SubmissionStatus status,
            string? reason, string? version, string? commit, string? ip) {
        _db.AuditEntries.Add(new AuditEntry {
            UserId = userId,
            Username = username,
            Sheet = sheet,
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
