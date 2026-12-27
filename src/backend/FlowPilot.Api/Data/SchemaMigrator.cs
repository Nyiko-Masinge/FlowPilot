using Microsoft.EntityFrameworkCore;

namespace FlowPilot.Api.Data;

public static class SchemaMigrator
{
    public const int CurrentVersion = 10;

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
        if (version < 4)
        {
            var connection = db.Database.GetDbConnection();
            var openedHere = connection.State != System.Data.ConnectionState.Open;
            if (openedHere) await connection.OpenAsync(cancellationToken);
            try
            {
                var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                await using (var command = connection.CreateCommand())
                {
                    command.CommandText = "PRAGMA table_info('Organisations')";
                    await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                    while (await reader.ReadAsync(cancellationToken)) columns.Add(reader.GetString(1));
                }
                if (!columns.Contains("TimeZone")) await db.Database.ExecuteSqlRawAsync("ALTER TABLE Organisations ADD COLUMN TimeZone TEXT NOT NULL DEFAULT 'Africa/Johannesburg';", cancellationToken);
                if (!columns.Contains("Locale")) await db.Database.ExecuteSqlRawAsync("ALTER TABLE Organisations ADD COLUMN Locale TEXT NOT NULL DEFAULT 'en-ZA';", cancellationToken);
            }
            finally { if (openedHere) await connection.CloseAsync(); }
            await db.Database.ExecuteSqlRawAsync("INSERT INTO SchemaMigrations (Version, AppliedAt) VALUES (4, {0});", [DateTimeOffset.UtcNow.ToString("O")], cancellationToken);
        }
        if (version < 5)
        {
            await db.Database.ExecuteSqlRawAsync("CREATE TABLE IF NOT EXISTS AgentDefinitions (Id TEXT NOT NULL PRIMARY KEY, OrganisationId TEXT NOT NULL, Name TEXT NOT NULL, Instructions TEXT NOT NULL, Model TEXT NOT NULL, ToolAllowlistJson TEXT NOT NULL, RequiresApprovalForActions INTEGER NOT NULL, IsActive INTEGER NOT NULL, CreatedBy TEXT NOT NULL, CreatedAt TEXT NOT NULL);");
            await db.Database.ExecuteSqlRawAsync("CREATE UNIQUE INDEX IF NOT EXISTS IX_AgentDefinitions_OrganisationId_Name ON AgentDefinitions (OrganisationId, Name);");
            await db.Database.ExecuteSqlRawAsync("CREATE TABLE IF NOT EXISTS AgentRuns (Id TEXT NOT NULL PRIMARY KEY, OrganisationId TEXT NOT NULL, AgentDefinitionId TEXT NOT NULL, Status TEXT NOT NULL, InputJson TEXT NOT NULL, OutputJson TEXT NOT NULL, Error TEXT NULL, InputTokens INTEGER NULL, OutputTokens INTEGER NULL, CreatedAt TEXT NOT NULL, CompletedAt TEXT NULL);");
            await db.Database.ExecuteSqlRawAsync("CREATE INDEX IF NOT EXISTS IX_AgentRuns_OrganisationId_CreatedAt ON AgentRuns (OrganisationId, CreatedAt);");
            await db.Database.ExecuteSqlRawAsync("INSERT INTO SchemaMigrations (Version, AppliedAt) VALUES (5, {0});", [DateTimeOffset.UtcNow.ToString("O")], cancellationToken);
        }
        if (version < 6)
        {
            await db.Database.ExecuteSqlRawAsync("CREATE TABLE IF NOT EXISTS OrganisationTasks (Id TEXT NOT NULL PRIMARY KEY, OrganisationId TEXT NOT NULL, SourceAgentRunId TEXT NOT NULL, CreatedBy TEXT NOT NULL, Title TEXT NOT NULL, Description TEXT NOT NULL, Status TEXT NOT NULL, CreatedAt TEXT NOT NULL);");
            await db.Database.ExecuteSqlRawAsync("CREATE INDEX IF NOT EXISTS IX_OrganisationTasks_OrganisationId_Status_CreatedAt ON OrganisationTasks (OrganisationId, Status, CreatedAt);");
            await db.Database.ExecuteSqlRawAsync("INSERT INTO SchemaMigrations (Version, AppliedAt) VALUES (6, {0});", [DateTimeOffset.UtcNow.ToString("O")], cancellationToken);
        }
        if (version < 7)
        {
            await db.Database.ExecuteSqlRawAsync("CREATE TABLE IF NOT EXISTS WorkflowSchedules (Id TEXT NOT NULL PRIMARY KEY, OrganisationId TEXT NOT NULL, WorkflowId TEXT NOT NULL, IntervalMinutes INTEGER NOT NULL, NextRunAt TEXT NOT NULL, Enabled INTEGER NOT NULL, CreatedAt TEXT NOT NULL);");
            await db.Database.ExecuteSqlRawAsync("CREATE INDEX IF NOT EXISTS IX_WorkflowSchedules_Enabled_NextRunAt ON WorkflowSchedules (Enabled, NextRunAt);");
            await db.Database.ExecuteSqlRawAsync("CREATE TABLE IF NOT EXISTS WebhookTriggers (Id TEXT NOT NULL PRIMARY KEY, OrganisationId TEXT NOT NULL, WorkflowId TEXT NOT NULL, SecretHash TEXT NOT NULL, Enabled INTEGER NOT NULL, CreatedAt TEXT NOT NULL);");
            await db.Database.ExecuteSqlRawAsync("CREATE UNIQUE INDEX IF NOT EXISTS IX_WebhookTriggers_OrganisationId_WorkflowId ON WebhookTriggers (OrganisationId, WorkflowId);");
            await db.Database.ExecuteSqlRawAsync("INSERT INTO SchemaMigrations (Version, AppliedAt) VALUES (7, {0});", [DateTimeOffset.UtcNow.ToString("O")], cancellationToken);
        }
        if (version < 8)
        {
            await db.Database.ExecuteSqlRawAsync("CREATE TABLE IF NOT EXISTS WebhookDeliveries (Id TEXT NOT NULL PRIMARY KEY, TriggerId TEXT NOT NULL, EventId TEXT NOT NULL, ReceivedAt TEXT NOT NULL);");
            await db.Database.ExecuteSqlRawAsync("CREATE UNIQUE INDEX IF NOT EXISTS IX_WebhookDeliveries_TriggerId_EventId ON WebhookDeliveries (TriggerId, EventId);");
            await db.Database.ExecuteSqlRawAsync("INSERT INTO SchemaMigrations (Version, AppliedAt) VALUES (8, {0});", [DateTimeOffset.UtcNow.ToString("O")], cancellationToken);
        }
        if (version < 9)
        {
            await db.Database.ExecuteSqlRawAsync("CREATE TABLE IF NOT EXISTS IntegrationConnections (Id TEXT NOT NULL PRIMARY KEY, OrganisationId TEXT NOT NULL, Provider TEXT NOT NULL, Name TEXT NOT NULL, Status TEXT NOT NULL, EncryptedCredentials TEXT NOT NULL, CreatedAt TEXT NOT NULL, UpdatedAt TEXT NOT NULL);");
            await db.Database.ExecuteSqlRawAsync("CREATE UNIQUE INDEX IF NOT EXISTS IX_IntegrationConnections_OrganisationId_Provider_Name ON IntegrationConnections (OrganisationId, Provider, Name);");
            await db.Database.ExecuteSqlRawAsync("INSERT INTO SchemaMigrations (Version, AppliedAt) VALUES (9, {0});", [DateTimeOffset.UtcNow.ToString("O")], cancellationToken);
        }
        if (version < 10)
        {
            await db.Database.ExecuteSqlRawAsync("CREATE TABLE IF NOT EXISTS AiUsage (Id TEXT NOT NULL PRIMARY KEY, OrganisationId TEXT NOT NULL, UserId TEXT NOT NULL, Feature TEXT NOT NULL, Model TEXT NOT NULL, InputTokens INTEGER NULL, OutputTokens INTEGER NULL, CreatedAt TEXT NOT NULL);");
            await db.Database.ExecuteSqlRawAsync("CREATE INDEX IF NOT EXISTS IX_AiUsage_OrganisationId_CreatedAt ON AiUsage (OrganisationId, CreatedAt);");
            await db.Database.ExecuteSqlRawAsync("INSERT INTO SchemaMigrations (Version, AppliedAt) VALUES (10, {0});", [DateTimeOffset.UtcNow.ToString("O")], cancellationToken);
        }
    }
}
