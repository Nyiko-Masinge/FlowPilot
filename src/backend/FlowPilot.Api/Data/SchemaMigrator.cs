using Microsoft.EntityFrameworkCore;

namespace FlowPilot.Api.Data;

public static class SchemaMigrator
{
    public const int CurrentVersion = 3;

    public static async Task ApplyAsync(AppDbContext db, CancellationToken cancellationToken = default)
    {
        await db.Database.ExecuteSqlRawAsync("CREATE TABLE IF NOT EXISTS SchemaMigrations (Version INTEGER NOT NULL PRIMARY KEY, AppliedAt TEXT NOT NULL);", cancellationToken);
        var applied = await db.Database.SqlQueryRaw<int>("SELECT Version AS Value FROM SchemaMigrations ORDER BY Version DESC LIMIT 1").ToListAsync(cancellationToken);
        var version = applied.FirstOrDefault();
        if (version >= CurrentVersion) return;

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.Database.ExecuteSqlRawAsync("""
            CREATE TABLE IF NOT EXISTS Users (
                Id TEXT NOT NULL CONSTRAINT PK_Users PRIMARY KEY,
                Email TEXT NOT NULL,
                NormalizedEmail TEXT NOT NULL,
                DisplayName TEXT NOT NULL,
                PasswordHash TEXT NOT NULL,
                CreatedAt TEXT NOT NULL
            );
            CREATE UNIQUE INDEX IF NOT EXISTS IX_Users_NormalizedEmail ON Users (NormalizedEmail);
            CREATE TABLE IF NOT EXISTS Organisations (
                Id TEXT NOT NULL CONSTRAINT PK_Organisations PRIMARY KEY,
                Name TEXT NOT NULL,
                Slug TEXT NOT NULL,
                CreatedAt TEXT NOT NULL
            );
            CREATE UNIQUE INDEX IF NOT EXISTS IX_Organisations_Slug ON Organisations (Slug);
            CREATE TABLE IF NOT EXISTS OrganisationMembers (
                OrganisationId TEXT NOT NULL,
                UserId TEXT NOT NULL,
                Role TEXT NOT NULL,
                JoinedAt TEXT NOT NULL,
                CONSTRAINT PK_OrganisationMembers PRIMARY KEY (OrganisationId, UserId),
                CONSTRAINT FK_OrganisationMembers_Organisations_OrganisationId FOREIGN KEY (OrganisationId) REFERENCES Organisations (Id) ON DELETE CASCADE,
                CONSTRAINT FK_OrganisationMembers_Users_UserId FOREIGN KEY (UserId) REFERENCES Users (Id) ON DELETE CASCADE
            );
            CREATE TABLE IF NOT EXISTS Workflows (
                Id TEXT NOT NULL CONSTRAINT PK_Workflows PRIMARY KEY,
                OrganisationId TEXT NOT NULL,
                Name TEXT NOT NULL,
                Description TEXT NOT NULL,
                Status TEXT NOT NULL,
                CurrentVersion INTEGER NOT NULL,
                CreatedBy TEXT NOT NULL,
                CreatedAt TEXT NOT NULL,
                UpdatedAt TEXT NOT NULL,
                CONSTRAINT FK_Workflows_Organisations_OrganisationId FOREIGN KEY (OrganisationId) REFERENCES Organisations (Id) ON DELETE RESTRICT
            );
            CREATE INDEX IF NOT EXISTS IX_Workflows_OrganisationId_UpdatedAt ON Workflows (OrganisationId, UpdatedAt);
            CREATE TABLE IF NOT EXISTS WorkflowVersions (
                Id TEXT NOT NULL CONSTRAINT PK_WorkflowVersions PRIMARY KEY,
                OrganisationId TEXT NOT NULL,
                WorkflowId TEXT NOT NULL,
                Version INTEGER NOT NULL,
                DefinitionJson TEXT NOT NULL,
                ValidationErrorsJson TEXT NOT NULL,
                CreatedBy TEXT NOT NULL,
                CreatedAt TEXT NOT NULL,
                CONSTRAINT AK_WorkflowVersions_OrganisationId_WorkflowId_Version UNIQUE (OrganisationId, WorkflowId, Version),
                CONSTRAINT FK_WorkflowVersions_Workflows_WorkflowId FOREIGN KEY (WorkflowId) REFERENCES Workflows (Id) ON DELETE RESTRICT
            );
            CREATE TABLE IF NOT EXISTS WorkflowExecutions (
                Id TEXT NOT NULL CONSTRAINT PK_WorkflowExecutions PRIMARY KEY,
                OrganisationId TEXT NOT NULL,
                WorkflowId TEXT NOT NULL,
                WorkflowVersionId TEXT NOT NULL,
                Status TEXT NOT NULL,
                InputJson TEXT NOT NULL,
                ResultJson TEXT NOT NULL,
                Error TEXT NULL,
                CreatedAt TEXT NOT NULL,
                CompletedAt TEXT NULL,
                CONSTRAINT FK_WorkflowExecutions_Workflows_WorkflowId FOREIGN KEY (WorkflowId) REFERENCES Workflows (Id) ON DELETE RESTRICT,
                CONSTRAINT FK_WorkflowExecutions_WorkflowVersions_WorkflowVersionId FOREIGN KEY (WorkflowVersionId) REFERENCES WorkflowVersions (Id) ON DELETE RESTRICT
            );
            CREATE INDEX IF NOT EXISTS IX_WorkflowExecutions_OrganisationId_CreatedAt ON WorkflowExecutions (OrganisationId, CreatedAt);
            """, cancellationToken);
        await db.Database.ExecuteSqlRawAsync("INSERT INTO SchemaMigrations (Version, AppliedAt) VALUES (1, {0});", [DateTimeOffset.UtcNow.ToString("O")], cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        if (version < 2)
        {
            await db.Database.ExecuteSqlRawAsync("CREATE TABLE IF NOT EXISTS ExecutionSteps (Id TEXT NOT NULL PRIMARY KEY, OrganisationId TEXT NOT NULL, ExecutionId TEXT NOT NULL, NodeId TEXT NOT NULL, Attempt INTEGER NOT NULL, Status TEXT NOT NULL, InputJson TEXT NOT NULL, OutputJson TEXT NOT NULL, Error TEXT NULL, StartedAt TEXT NOT NULL, CompletedAt TEXT NULL);");
            await db.Database.ExecuteSqlRawAsync("CREATE INDEX IF NOT EXISTS IX_ExecutionSteps_ExecutionId_Attempt ON ExecutionSteps (ExecutionId, Attempt);");
            await db.Database.ExecuteSqlRawAsync("INSERT INTO SchemaMigrations (Version, AppliedAt) VALUES (2, {0});", [DateTimeOffset.UtcNow.ToString("O")], cancellationToken);
        }
        if (version < 3)
        {
            await db.Database.ExecuteSqlRawAsync("CREATE TABLE IF NOT EXISTS DurableJobs (Id TEXT NOT NULL PRIMARY KEY, ExecutionId TEXT NOT NULL, Status TEXT NOT NULL, Attempts INTEGER NOT NULL, AvailableAt TEXT NOT NULL, LeaseOwner TEXT NULL, LeaseUntil TEXT NULL, CreatedAt TEXT NOT NULL);");
            await db.Database.ExecuteSqlRawAsync("CREATE UNIQUE INDEX IF NOT EXISTS IX_DurableJobs_ExecutionId ON DurableJobs (ExecutionId);");
            await db.Database.ExecuteSqlRawAsync("CREATE INDEX IF NOT EXISTS IX_DurableJobs_Status_AvailableAt ON DurableJobs (Status, AvailableAt);");
            await db.Database.ExecuteSqlRawAsync("INSERT INTO SchemaMigrations (Version, AppliedAt) VALUES (3, {0});", [DateTimeOffset.UtcNow.ToString("O")], cancellationToken);
        }
    }
}
