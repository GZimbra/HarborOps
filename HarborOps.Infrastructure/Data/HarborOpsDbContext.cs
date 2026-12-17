using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using HarborOps.Core.Models;

namespace HarborOps.Infrastructure.Data;

/// <summary>
/// DbContext não é thread-safe: nunca injete uma instância compartilhada.
/// Use <see cref="IDbContextFactory{TContext}"/> e crie um contexto curto por operação.
/// </summary>
public class HarborOpsDbContext(DbContextOptions<HarborOpsDbContext> options) : DbContext(options)
{
    public DbSet<ScriptTask> ScriptTasks => Set<ScriptTask>();
    public DbSet<ExecutionLog> ExecutionLogs => Set<ExecutionLog>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<ScriptTask>(e =>
        {
            e.ToTable("ScriptTasks");
            e.HasKey(x => x.Id);
            e.Property(x => x.Name).HasMaxLength(200).IsRequired();
            e.Property(x => x.Description).HasMaxLength(20000);
            e.Property(x => x.FilePath).HasMaxLength(1024).IsRequired();
            e.Property(x => x.Arguments).HasMaxLength(4000);
            e.Property(x => x.CustomInterpreterPath).HasMaxLength(1024);
            e.Property(x => x.WorkingDirectory).HasMaxLength(1024);
            e.Property(x => x.CronExpression).HasMaxLength(200);
            e.Property(x => x.ExternalWindowsTaskPath).HasMaxLength(512);
            e.Property(x => x.NotifyByEmailOnError).HasDefaultValue(true);
            e.Property(x => x.EmailRecipientsOverride).HasMaxLength(1000);
            e.HasIndex(x => x.Name);
            e.HasMany(x => x.Executions)
                .WithOne(x => x.ScriptTask)
                .HasForeignKey(x => x.ScriptTaskId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<ExecutionLog>(e =>
        {
            e.ToTable("ExecutionLogs");
            e.HasKey(x => x.Id);
            e.Property(x => x.CommandLine).HasMaxLength(8000);
            e.Property(x => x.ErrorMessage).HasMaxLength(4000);
            // Consulta típica: últimas execuções de um script.
            e.HasIndex(x => new { x.ScriptTaskId, x.StartedAtUtc });
        });
    }

    protected override void ConfigureConventions(ModelConfigurationBuilder c)
    {
        // SQLite não guarda DateTimeKind; tudo é gravado em UTC e relido como Utc.
        c.Properties<DateTime>().HaveConversion<UtcDateTimeConverter>();
        c.Properties<DateTime?>().HaveConversion<NullableUtcDateTimeConverter>();
        // Enums como texto: banco legível e resistente a reordenação dos valores.
        c.Properties<InterpreterType>().HaveConversion<string>().HaveMaxLength(20);
        c.Properties<ScheduleType>().HaveConversion<string>().HaveMaxLength(20);
        c.Properties<ExecutionStatus>().HaveConversion<string>().HaveMaxLength(20);
        c.Properties<ExecutionTrigger>().HaveConversion<string>().HaveMaxLength(20);
    }

    private sealed class UtcDateTimeConverter() : ValueConverter<DateTime, DateTime>(
        v => v.Kind == DateTimeKind.Utc ? v : v.ToUniversalTime(),
        v => DateTime.SpecifyKind(v, DateTimeKind.Utc));

    private sealed class NullableUtcDateTimeConverter() : ValueConverter<DateTime?, DateTime?>(
        v => v.HasValue ? (v.Value.Kind == DateTimeKind.Utc ? v.Value : v.Value.ToUniversalTime()) : v,
        v => v.HasValue ? DateTime.SpecifyKind(v.Value, DateTimeKind.Utc) : v);
}
