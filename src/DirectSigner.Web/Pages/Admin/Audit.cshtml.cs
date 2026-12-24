using DirectSigner.Web.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace DirectSigner.Web.Pages.Admin;

public sealed class AuditModel(AppDbContext db) : PageModel
{
    public List<AuditLog> Entries { get; private set; } = [];

    [BindProperty(SupportsGet = true)]
    public string? UserFilter { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? EventFilter { get; set; }

    public async Task OnGetAsync(CancellationToken ct = default)
    {
        var query = db.AuditLogs.AsNoTracking().AsQueryable();

        if (!string.IsNullOrWhiteSpace(UserFilter))
        {
            string u = UserFilter.Trim().ToLower();
            query = query.Where(a => a.UserName != null && a.UserName.ToLower().Contains(u));
        }

        if (!string.IsNullOrWhiteSpace(EventFilter))
        {
            string ev = EventFilter.Trim().ToLower();
            query = query.Where(a => a.EventType.ToLower().Contains(ev));
        }

        Entries = await query
            .OrderByDescending(a => a.Timestamp)
            .Take(200)
            .ToListAsync(ct);
    }
}
