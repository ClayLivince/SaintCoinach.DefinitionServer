using Microsoft.EntityFrameworkCore;

namespace DefinitionServer.Data;

public class AppDbContext : DbContext {
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

    public DbSet<User> Users => Set<User>();
    public DbSet<AuditEntry> AuditEntries => Set<AuditEntry>();
    public DbSet<PendingSubmission> PendingSubmissions => Set<PendingSubmission>();
    public DbSet<IconVersionContribution> IconVersionContributions => Set<IconVersionContribution>();
    public DbSet<Meta> Meta => Set<Meta>();

    protected override void OnModelCreating(ModelBuilder b) {
        b.Entity<User>().HasIndex(u => u.Username).IsUnique();
        b.Entity<AuditEntry>().HasIndex(a => a.Timestamp);
        b.Entity<PendingSubmission>().HasIndex(p => p.Status);
        b.Entity<IconVersionContribution>().HasIndex(c => c.ClientType);
    }
}
