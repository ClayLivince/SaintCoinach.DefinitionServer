using DefinitionServer.Data;
using DefinitionServer.Services;

using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace DefinitionServer.Pages.Admin;

public class UsersModel : PageModel {
    private readonly AppDbContext _db;
    public UsersModel(AppDbContext db) => _db = db;

    public List<User> Users { get; private set; } = new();

    [TempData] public string? Message { get; set; }
    [TempData] public string? Error { get; set; }

    public async Task OnGetAsync() {
        Users = await _db.Users.OrderBy(u => u.Username).ToListAsync();
    }

    public async Task<IActionResult> OnPostAddAsync(string username, string pin, string gitName, string gitEmail,
            int tier, bool isAdmin, string? password) {
        username = (username ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(pin)) {
            Error = "Username and PIN are required.";
            return RedirectToPage();
        }
        if (await _db.Users.AnyAsync(u => u.Username == username)) {
            Error = $"User '{username}' already exists.";
            return RedirectToPage();
        }
        if (isAdmin && string.IsNullOrWhiteSpace(password)) {
            Error = "Admin users need a backend password.";
            return RedirectToPage();
        }

        _db.Users.Add(new User {
            Username = username,
            PinHash = PasswordHasher.Hash(pin),
            GitName = string.IsNullOrWhiteSpace(gitName) ? username : gitName,
            GitEmail = string.IsNullOrWhiteSpace(gitEmail) ? "unknown@localhost" : gitEmail,
            Tier = tier is 1 or 2 ? tier : 1,
            IsAdmin = isAdmin,
            PasswordHash = isAdmin ? PasswordHasher.Hash(password!) : null,
            IsActive = true
        });
        await _db.SaveChangesAsync();
        Message = $"Added user '{username}'.";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostToggleActiveAsync(int id) {
        var u = await _db.Users.FindAsync(id);
        if (u != null) { u.IsActive = !u.IsActive; await _db.SaveChangesAsync(); Message = $"{u.Username}: active = {u.IsActive}."; }
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostSetTierAsync(int id, int tier) {
        var u = await _db.Users.FindAsync(id);
        if (u != null && tier is 1 or 2) { u.Tier = tier; await _db.SaveChangesAsync(); Message = $"{u.Username}: tier = {tier}."; }
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostResetPinAsync(int id, string pin) {
        var u = await _db.Users.FindAsync(id);
        if (u != null && !string.IsNullOrWhiteSpace(pin)) { u.PinHash = PasswordHasher.Hash(pin); await _db.SaveChangesAsync(); Message = $"{u.Username}: PIN reset."; }
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostDeleteAsync(int id) {
        var u = await _db.Users.FindAsync(id);
        if (u != null) { _db.Users.Remove(u); await _db.SaveChangesAsync(); Message = $"Deleted '{u.Username}'."; }
        return RedirectToPage();
    }
}
