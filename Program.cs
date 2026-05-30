using DefinitionServer.Data;
using DefinitionServer.Services;

using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;

using Newtonsoft.Json.Linq;

var builder = WebApplication.CreateBuilder(args);

string ResolvePath(string configured, string fallback) {
    var p = string.IsNullOrWhiteSpace(configured) ? fallback : configured;
    return Path.IsPathRooted(p) ? p : Path.GetFullPath(Path.Combine(builder.Environment.ContentRootPath, p));
}

var cfg = builder.Configuration;
var repoPath = ResolvePath(cfg["Server:DefinitionsRepoPath"] ?? "", "App_Data/definitions");
var dbPath = ResolvePath(cfg["Server:DatabasePath"] ?? "", "App_Data/server.db");
var seedPath = ResolvePath(cfg["Server:SeedDefinitionsPath"] ?? "", "../../SaintCoinach/Definitions");
var maxSubmitBytes = cfg.GetValue<long?>("Server:MaxSubmitBytes") ?? 33_554_432; // 32 MB (icon-version maps can be large)

Directory.CreateDirectory(Path.GetDirectoryName(dbPath)!);

var rateOptions = new RateLimitOptions();
cfg.GetSection("RateLimit").Bind(rateOptions);

builder.Services.AddDbContext<AppDbContext>(o => o.UseSqlite($"Data Source={dbPath}"));
builder.Services.AddSingleton(new DefinitionStore(repoPath));
builder.Services.AddSingleton<ManifestService>();
builder.Services.AddSingleton(new RateLimiter(rateOptions));
builder.Services.AddScoped<SubmissionService>();

builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(o => {
        o.LoginPath = "/Admin/Login";
        o.AccessDeniedPath = "/Admin/Login";
        o.ExpireTimeSpan = TimeSpan.FromHours(8);
    });
builder.Services.AddAuthorization(o =>
    o.AddPolicy("Admin", p => p.RequireAuthenticatedUser().RequireClaim("admin", "true")));

builder.Services.AddRazorPages(o => o.Conventions.AuthorizeFolder("/Admin", "Admin"))
    .AddRazorPagesOptions(o => o.Conventions.AllowAnonymousToPage("/Admin/Login"));

var app = builder.Build();

// ---- Startup: seed storage + DB, build manifest ----
var store = app.Services.GetRequiredService<DefinitionStore>();
store.EnsureSeeded(seedPath);

using (var scope = app.Services.CreateScope()) {
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    db.Database.EnsureCreated();
    SeedAdmin(db, cfg);

    var manifest = app.Services.GetRequiredService<ManifestService>();
    var version = db.Meta.Find(SubmissionService.VersionMetaKey)?.Value;
    manifest.Initialize(store, version);
    if (version == null) {
        db.Meta.Add(new Meta { Key = SubmissionService.VersionMetaKey, Value = manifest.Version });
        db.SaveChanges();
    }
}

// Every response is dynamic (the manifest must always be fresh, and file URLs are stable but
// their content changes per version). Tell any proxy/CDN never to cache, so a cached manifest
// can't make clients miss updates — even where there's no CDN cache rule to rely on.
app.Use(async (ctx, next) => {
    ctx.Response.Headers.CacheControl = "no-store, no-cache, must-revalidate";
    ctx.Response.Headers.Pragma = "no-cache";
    await next();
});

app.UseAuthentication();
app.UseAuthorization();
app.MapRazorPages();

app.MapGet("/", () => Results.Redirect("/Admin"));

// ---- Public API (honors the contract in Godbert/Repositories/DefinitionSyncClient.cs) ----

app.MapGet("/manifest.json", (ManifestService manifest) =>
    Results.Content(manifest.GetManifestJson(), "application/json"));

// Generic file fetch by repo-relative path, e.g. /files/Definitions/Item.json,
// /files/IconVersions/Global.json, /files/IconRemarks.json.
app.MapGet("/files/{**path}", (string path, DefinitionStore store) =>
    store.TryReadFile(path, out var text)
        ? Results.Content(text, "application/json")
        : Results.NotFound());

app.MapPost("/submit", async (HttpRequest req, SubmissionService submissions) => {
    if (req.ContentLength is > 0 && req.ContentLength > maxSubmitBytes)
        return Results.Json(new { ok = false, error = "too large" });

    string body;
    using (var reader = new StreamReader(req.Body)) {
        body = await reader.ReadToEndAsync();
    }
    if (body.Length > maxSubmitBytes)
        return Results.Json(new { ok = false, error = "too large" });

    JObject obj;
    try {
        obj = JObject.Parse(body);
    } catch {
        return Results.Json(new { ok = false, error = "invalid request body" });
    }

    var ip = req.HttpContext.Connection.RemoteIpAddress?.ToString();
    var kind = (string?)obj["kind"] ?? "definition";
    var key = (string?)obj["key"] ?? (string?)obj["sheet"] ?? string.Empty; // 'sheet' kept for definition back-compat
    var outcome = await submissions.SubmitAsync(
        (string?)obj["user"] ?? "", (string?)obj["pin"] ?? "", kind, key, (string?)obj["json"] ?? "", ip);

    return outcome.Ok
        ? Results.Json(new { ok = true, status = outcome.Status, newVersion = outcome.NewVersion, message = outcome.Message })
        : Results.Json(new { ok = false, error = outcome.Error });
});

app.Run();

// ---- Local helpers ----
static void SeedAdmin(AppDbContext db, IConfiguration cfg) {
    var username = cfg["Admin:Username"];
    var password = cfg["Admin:Password"];
    if (string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(password))
        return;
    if (db.Users.Any(u => u.Username == username))
        return;

    db.Users.Add(new User {
        Username = username,
        PasswordHash = PasswordHasher.Hash(password),
        PinHash = PasswordHasher.Hash(cfg["Admin:Pin"] ?? "0000"),
        GitName = cfg["Admin:GitName"] ?? username,
        GitEmail = cfg["Admin:GitEmail"] ?? "admin@localhost",
        Tier = 2,
        IsActive = true,
        IsAdmin = true
    });
    db.SaveChanges();
}
