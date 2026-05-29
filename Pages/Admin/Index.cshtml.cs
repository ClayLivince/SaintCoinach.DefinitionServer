using DefinitionServer.Data;
using DefinitionServer.Services;

using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace DefinitionServer.Pages.Admin;

public class IndexModel : PageModel {
    private readonly AppDbContext _db;
    private readonly ManifestService _manifest;
    private readonly DefinitionStore _store;

    public IndexModel(AppDbContext db, ManifestService manifest, DefinitionStore store) {
        _db = db;
        _manifest = manifest;
        _store = store;
    }

    public string Version { get; private set; } = string.Empty;
    public string RepoPath { get; private set; } = string.Empty;
    public int SheetCount { get; private set; }
    public int UserCount { get; private set; }
    public int PendingCount { get; private set; }
    public List<AuditEntry> RecentAudit { get; private set; } = new();

    public async Task OnGetAsync() {
        Version = _manifest.Version;
        RepoPath = _store.RepoPath;
        SheetCount = _store.ListFiles().Count(p => p.StartsWith(Services.DefinitionStore.DefinitionsDir + "/", StringComparison.Ordinal));
        UserCount = await _db.Users.CountAsync();
        PendingCount = await _db.PendingSubmissions.CountAsync(p => p.Status == SubmissionStatus.Pending);
        RecentAudit = await _db.AuditEntries.OrderByDescending(a => a.Timestamp).Take(15).ToListAsync();
    }
}
