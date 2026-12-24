using DirectSigner.Web.Options;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace DirectSigner.Web.Data;

/// <summary>
/// Ensures roles, default SystemSettings, and an initial administrator user exist on startup.
/// </summary>
public static class DatabaseSeeder
{
    public static async Task SeedAsync(IServiceProvider services, CancellationToken ct = default)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        if (db.Database.IsRelational())
        {
            await db.Database.MigrateAsync(ct);
        }
        else
        {
            await db.Database.EnsureCreatedAsync(ct);
        }

        var roleManager = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
        foreach (string roleName in new[] { AppRoles.User, AppRoles.Admin })
        {
            if (!await roleManager.RoleExistsAsync(roleName))
            {
                await roleManager.CreateAsync(new IdentityRole<Guid>(roleName));
            }
        }

        if (!await db.SystemSettings.AnyAsync(ct))
        {
            db.SystemSettings.Add(new SystemSettings
            {
                Id = 1,
                DefaultSignatureLevel = "b-lt",
                ExpiringWarningDays = 30,
                RetentionHours = 24,
                UpdatedAt = DateTimeOffset.UtcNow
            });
            await db.SaveChangesAsync(ct);
        }

        var seedOptions = scope.ServiceProvider.GetRequiredService<IOptions<SeedAdminOptions>>().Value;
        if (!string.IsNullOrWhiteSpace(seedOptions.UserName) && !string.IsNullOrWhiteSpace(seedOptions.Password))
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
            var admins = await userManager.GetUsersInRoleAsync(AppRoles.Admin);
            if (admins.Count == 0 && await userManager.FindByNameAsync(seedOptions.UserName) is null)
            {
                var admin = new AppUser
                {
                    UserName = seedOptions.UserName.Trim(),
                    FullName = seedOptions.FullName.Trim(),
                    IsActive = true,
                    MustChangePassword = true,
                    EmailConfirmed = true,
                    CreatedAt = DateTimeOffset.UtcNow,
                    UpdatedAt = DateTimeOffset.UtcNow
                };
                var result = await userManager.CreateAsync(admin, seedOptions.Password);
                if (result.Succeeded)
                {
                    await userManager.AddToRoleAsync(admin, AppRoles.Admin);
                }
            }
        }
    }
}
