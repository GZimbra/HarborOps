using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ScriptDock.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class InitialCreate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ScriptTasks",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Name = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    Description = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: true),
                    FilePath = table.Column<string>(type: "TEXT", maxLength: 1024, nullable: false),
                    Arguments = table.Column<string>(type: "TEXT", maxLength: 4000, nullable: true),
                    Interpreter = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    CustomInterpreterPath = table.Column<string>(type: "TEXT", maxLength: 1024, nullable: true),
                    WorkingDirectory = table.Column<string>(type: "TEXT", maxLength: 1024, nullable: true),
                    TimeoutSeconds = table.Column<int>(type: "INTEGER", nullable: false),
                    ScheduleType = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    RunAtUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    TimeOfDay = table.Column<TimeSpan>(type: "TEXT", nullable: true),
                    DaysOfWeek = table.Column<int>(type: "INTEGER", nullable: false),
                    IntervalMinutes = table.Column<int>(type: "INTEGER", nullable: true),
                    CronExpression = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    IsEnabled = table.Column<bool>(type: "INTEGER", nullable: false),
                    LastStatus = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    LastRunAtUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    LastDurationMs = table.Column<long>(type: "INTEGER", nullable: true),
                    LastExitCode = table.Column<int>(type: "INTEGER", nullable: true),
                    NextRunAtUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ScriptTasks", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ExecutionLogs",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ScriptTaskId = table.Column<int>(type: "INTEGER", nullable: false),
                    Trigger = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    StartedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    FinishedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    DurationMs = table.Column<long>(type: "INTEGER", nullable: true),
                    Status = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    ExitCode = table.Column<int>(type: "INTEGER", nullable: true),
                    StdOut = table.Column<string>(type: "TEXT", nullable: false),
                    StdErr = table.Column<string>(type: "TEXT", nullable: false),
                    OutputTruncated = table.Column<bool>(type: "INTEGER", nullable: false),
                    ErrorMessage = table.Column<string>(type: "TEXT", maxLength: 4000, nullable: true),
                    CommandLine = table.Column<string>(type: "TEXT", maxLength: 8000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExecutionLogs", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ExecutionLogs_ScriptTasks_ScriptTaskId",
                        column: x => x.ScriptTaskId,
                        principalTable: "ScriptTasks",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ExecutionLogs_ScriptTaskId_StartedAtUtc",
                table: "ExecutionLogs",
                columns: new[] { "ScriptTaskId", "StartedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_ScriptTasks_Name",
                table: "ScriptTasks",
                column: "Name");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ExecutionLogs");

            migrationBuilder.DropTable(
                name: "ScriptTasks");
        }
    }
}
