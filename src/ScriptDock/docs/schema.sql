CREATE TABLE IF NOT EXISTS "__EFMigrationsHistory" (
    "MigrationId" TEXT NOT NULL CONSTRAINT "PK___EFMigrationsHistory" PRIMARY KEY,
    "ProductVersion" TEXT NOT NULL
);

BEGIN TRANSACTION;

CREATE TABLE "ScriptTasks" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_ScriptTasks" PRIMARY KEY AUTOINCREMENT,
    "Name" TEXT NOT NULL,
    "Description" TEXT NULL,
    "FilePath" TEXT NOT NULL,
    "Arguments" TEXT NULL,
    "Interpreter" TEXT NOT NULL,
    "CustomInterpreterPath" TEXT NULL,
    "WorkingDirectory" TEXT NULL,
    "TimeoutSeconds" INTEGER NOT NULL,
    "ScheduleType" TEXT NOT NULL,
    "RunAtUtc" TEXT NULL,
    "TimeOfDay" TEXT NULL,
    "DaysOfWeek" INTEGER NOT NULL,
    "IntervalMinutes" INTEGER NULL,
    "CronExpression" TEXT NULL,
    "IsEnabled" INTEGER NOT NULL,
    "LastStatus" TEXT NOT NULL,
    "LastRunAtUtc" TEXT NULL,
    "LastDurationMs" INTEGER NULL,
    "LastExitCode" INTEGER NULL,
    "NextRunAtUtc" TEXT NULL,
    "CreatedAtUtc" TEXT NOT NULL,
    "UpdatedAtUtc" TEXT NOT NULL
);

CREATE TABLE "ExecutionLogs" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_ExecutionLogs" PRIMARY KEY AUTOINCREMENT,
    "ScriptTaskId" INTEGER NOT NULL,
    "Trigger" TEXT NOT NULL,
    "StartedAtUtc" TEXT NOT NULL,
    "FinishedAtUtc" TEXT NULL,
    "DurationMs" INTEGER NULL,
    "Status" TEXT NOT NULL,
    "ExitCode" INTEGER NULL,
    "StdOut" TEXT NOT NULL,
    "StdErr" TEXT NOT NULL,
    "OutputTruncated" INTEGER NOT NULL,
    "ErrorMessage" TEXT NULL,
    "CommandLine" TEXT NULL,
    CONSTRAINT "FK_ExecutionLogs_ScriptTasks_ScriptTaskId" FOREIGN KEY ("ScriptTaskId") REFERENCES "ScriptTasks" ("Id") ON DELETE CASCADE
);

CREATE INDEX "IX_ExecutionLogs_ScriptTaskId_StartedAtUtc" ON "ExecutionLogs" ("ScriptTaskId", "StartedAtUtc");

CREATE INDEX "IX_ScriptTasks_Name" ON "ScriptTasks" ("Name");

INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
VALUES ('20261217120537_InitialCreate', '8.0.34');

COMMIT;

