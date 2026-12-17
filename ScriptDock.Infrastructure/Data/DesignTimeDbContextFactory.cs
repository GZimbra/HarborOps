using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace ScriptDock.Infrastructure.Data;

/// <summary>Usado apenas pelo <c>dotnet ef</c> para gerar migrations.</summary>
internal sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<ScriptDockDbContext>
{
    public ScriptDockDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<ScriptDockDbContext>().UseSqlite("Data Source=design.db").Options);
}
