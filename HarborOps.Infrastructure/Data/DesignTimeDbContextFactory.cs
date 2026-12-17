using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace HarborOps.Infrastructure.Data;

/// <summary>Usado apenas pelo <c>dotnet ef</c> para gerar migrations.</summary>
internal sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<HarborOpsDbContext>
{
    public HarborOpsDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<HarborOpsDbContext>().UseSqlite("Data Source=design.db").Options);
}
