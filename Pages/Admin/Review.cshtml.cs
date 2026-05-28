using DefinitionServer.Data;
using DefinitionServer.Services;

using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace DefinitionServer.Pages.Admin;

public class ReviewModel : PageModel {
    private readonly AppDbContext _db;
    private readonly DefinitionStore _store;
    private readonly SubmissionService _submissions;

    public ReviewModel(AppDbContext db, DefinitionStore store, SubmissionService submissions) {
        _db = db;
        _store = store;
        _submissions = submissions;
    }

    public List<PendingSubmission> Pending { get; private set; } = new();
    public PendingSubmission? Selected { get; private set; }
    public string CurrentText { get; private set; } = string.Empty;
    public string ProposedText { get; private set; } = string.Empty;

    [TempData] public string? Message { get; set; }

    public async Task OnGetAsync(int? id) {
        Pending = await _db.PendingSubmissions
            .Where(p => p.Status == SubmissionStatus.Pending)
            .OrderBy(p => p.SubmittedAt)
            .ToListAsync();

        if (id != null) {
            Selected = await _db.PendingSubmissions.FindAsync(id.Value);
            if (Selected != null && Selected.Status == SubmissionStatus.Pending) {
                ProposedText = Selected.CanonicalJson;
                CurrentText = _store.TryReadSheet(Selected.Sheet, out var t) ? t : "(no current file for this sheet)";
            } else {
                Selected = null;
            }
        }
    }

    public async Task<IActionResult> OnPostApproveAsync(int id) {
        var outcome = await _submissions.ApprovePendingAsync(id, User.Identity!.Name ?? "admin");
        Message = outcome.Ok ? $"Approved → {outcome.NewVersion}." : $"Approve failed: {outcome.Error}";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostRejectAsync(int id, string? note) {
        await _submissions.RejectPendingAsync(id, User.Identity!.Name ?? "admin", note ?? string.Empty);
        Message = "Rejected.";
        return RedirectToPage();
    }
}
