using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace DirectSigner.Web.Data;

/// <summary>
/// Enables EF Core CLI tooling (dotnet ef migrations add) without requiring live database connectivity.
/// </summary>
public sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<AppDbContext>
{
    public AppDbContext CreateDbContext(string[] args)
    {
        var optionsBuilder = new DbContextOptionsBuilder<AppDbContext>();
        optionsBuilder.UseNpgsql("Host=localhost;Database=ss_direct_signer;Username=ss_direct_signer;Password=design_time");
        return new AppDbContext(optionsBuilder.Options);
    }
}
