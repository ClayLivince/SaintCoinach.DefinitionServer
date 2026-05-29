using DefinitionServer.Data;
using DefinitionServer.Services;

using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace DefinitionServer.Pages.Admin;

public class IconVersionsModel : PageModel {
    private readonly AppDbContext _db;
    private readonly SubmissionService _submissions;

    public IconVersionsModel(AppDbContext db, SubmissionService submissions) {
        _db = db;
        _submissions = submissions;
    }

    public sealed class ClientSummary {
        public string ClientType { get; init; } = string.Empty;
        public int Contributions { get; init; }
        public int Contributors { get; init; }
        public DateTime Last { get; init; }
    }

    public List<ClientSummary> Clients { get; private set; } = new();
    public List<IconVersionContribution> Recent { get; private set; } = new();

    [TempData] public string? Message { get; set; }

    public async Task OnGetAsync() {
        Clients = await _db.IconVersionContributions
            .GroupBy(c => c.ClientType)
            .Select(g => new ClientSummary {
                ClientType = g.Key,
                Contributions = g.Count(),
                Contributors = g.Select(c => c.UserId).Distinct().Count(),
                Last = g.Max(c => c.SubmittedAt)
            })
            .ToListAsync();

        Recent = await _db.IconVersionContributions
            .OrderByDescending(c => c.SubmittedAt)
            .Take(50)
            .ToListAsync();
    }

    public async Task<IActionResult> OnPostRecomputeAsync(string clientType) {
        var outcome = await _submissions.RecomputeIconVersionsAsync(clientType, User.Identity?.Name ?? "admin");
        Message = outcome.Ok ? $"Recomputed {clientType} → {outcome.NewVersion}." : $"Recompute failed: {outcome.Error}";
        return RedirectToPage();
    }
}
