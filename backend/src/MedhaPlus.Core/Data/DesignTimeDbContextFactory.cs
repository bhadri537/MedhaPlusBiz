using MedhaPlus.Core.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace MedhaPlus.Core.Data;

/// <summary>Used by "dotnet ef" to create migrations. The key only affects runtime values, not the schema.</summary>
public class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<AppDbContext>
{
    public AppDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(Environment.GetEnvironmentVariable("ConnectionStrings__Default") ?? "Host=localhost;Database=medhaplus;Username=medhaplus;Password=medhaplus")
            .Options;
        return new AppDbContext(options, new AesGcmFieldEncryptor("design-time-only"));
    }
}
