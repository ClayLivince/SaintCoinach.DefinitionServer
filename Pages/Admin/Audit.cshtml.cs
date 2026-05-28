using DefinitionServer.Data;

using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace DefinitionServer.Pages.Admin;

public class AuditModel : PageModel {
    private readonly AppDbContext _db;
    public AuditModel(AppDbContext db) => _db = db;

    public List<AuditEntry> Entries { get; private set; } = new();
    public string? FilterUser { get; private set; }
    public string? FilterSheet { get; private set; }

    public async Task OnGetAsync(string? user, string? sheet) {
        FilterUser = user;
        FilterSheet = sheet;

        var q = _db.AuditEntries.AsQueryable();
        if (!string.IsNullOrWhiteSpace(user))
            q = q.Where(a => a.Username.Contains(user));
        if (!string.IsNullOrWhiteSpace(sheet))
            q = q.Where(a => a.Sheet.Contains(sheet));

        Entries = await q.OrderByDescending(a => a.Timestamp).Take(300).ToListAsync();
    }
}
