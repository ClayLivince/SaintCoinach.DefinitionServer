using System.ComponentModel.DataAnnotations;

namespace DefinitionServer.Data;

/// <summary>
/// A provisioned contributor. Reads are public; only /submit requires a valid user+PIN.
/// Tier 1 submissions are queued for review; Tier 2 submissions are auto-accepted.
/// Admins also get a password (the PIN alone never grants backend access).
/// </summary>
public class User {
    public int Id { get; set; }

    [Required, MaxLength(64)]
    public string Username { get; set; } = string.Empty;

    /// <summary>PBKDF2 hash of the 4-digit write-gate PIN.</summary>
    public string PinHash { get; set; } = string.Empty;

    /// <summary>Git author identity used when committing this user's accepted submissions.</summary>
    public string GitName { get; set; } = string.Empty;
    public string GitEmail { get; set; } = string.Empty;

    /// <summary>1 = needs review, 2 = auto-accept.</summary>
    public int Tier { get; set; } = 1;

    public bool IsActive { get; set; } = true;
    public bool IsAdmin { get; set; }

    /// <summary>PBKDF2 hash of the backend password. Null for non-admin users.</summary>
    public string? PasswordHash { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public enum SubmissionStatus { Pending = 0, Accepted = 1, Rejected = 2 }

/// <summary>Append-only audit row: one per submit attempt (accepted, queued, or rejected).</summary>
public class AuditEntry {
    public int Id { get; set; }
    public DateTime Timestamp { get; set; } = DateTime.UtcNow;

    public int? UserId { get; set; }
    public string Username { get; set; } = string.Empty;

    /// <summary>Resource kind: "definition" | "remark" | "iconversion".</summary>
    public string Kind { get; set; } = "definition";

    /// <summary>Resource key — sheet name, client type, or "IconRemarks" (human label for the target).</summary>
    public string Sheet { get; set; } = string.Empty;

    public SubmissionStatus Status { get; set; }
    public string? Reason { get; set; }

    /// <summary>Manifest version produced if this submit was accepted.</summary>
    public string? ResultVersion { get; set; }
    public string? CommitHash { get; set; }
    public string? Ip { get; set; }
}

/// <summary>A Tier-1 submission awaiting admin approval. Holds the canonical JSON until approved.</summary>
public class PendingSubmission {
    public int Id { get; set; }
    public DateTime SubmittedAt { get; set; } = DateTime.UtcNow;

    public int UserId { get; set; }
    public string Username { get; set; } = string.Empty;

    /// <summary>Resource kind: "definition" | "remark". (Icon-version submits never queue — they auto-merge.)</summary>
    public string Kind { get; set; } = "definition";

    /// <summary>Resource key — sheet name or "IconRemarks".</summary>
    public string Sheet { get; set; } = string.Empty;

    /// <summary>Canonicalized definition text (already round-tripped through the parser).</summary>
    public string CanonicalJson { get; set; } = string.Empty;

    public string? Ip { get; set; }

    public SubmissionStatus Status { get; set; } = SubmissionStatus.Pending;
    public string? ReviewedBy { get; set; }
    public DateTime? ReviewedAt { get; set; }
    public string? ReviewNote { get; set; }
}

/// <summary>Single-row key/value store (e.g. the current manifest version).</summary>
public class Meta {
    [Key]
    public string Key { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
}

/// <summary>
/// One raw icon-version submission, kept verbatim so the authoritative (earliest-wins) map can be
/// recomputed from scratch — the safeguard against a buggy/malicious client poisoning the history.
/// </summary>
public class IconVersionContribution {
    public int Id { get; set; }
    public DateTime SubmittedAt { get; set; } = DateTime.UtcNow;

    public int UserId { get; set; }
    public string Username { get; set; } = string.Empty;
    public string ClientType { get; set; } = string.Empty;

    /// <summary>Raw submitted map { "&lt;iconId&gt;": "&lt;gameVersion&gt;" } as received.</summary>
    public string Json { get; set; } = string.Empty;

    public int EntryCount { get; set; }
    public string? Ip { get; set; }
}
