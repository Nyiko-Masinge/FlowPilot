using Microsoft.EntityFrameworkCore;

namespace FlowPilot.Api.Data;

public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<AppUser> Users => Set<AppUser>();
    public DbSet<Organisation> Organisations => Set<Organisation>();
    public DbSet<OrganisationMember> OrganisationMembers => Set<OrganisationMember>();
    public DbSet<Workflow> Workflows => Set<Workflow>();
    public DbSet<WorkflowVersion> WorkflowVersions => Set<WorkflowVersion>();
    public DbSet<WorkflowExecution> WorkflowExecutions => Set<WorkflowExecution>();
    public DbSet<ExecutionStep> ExecutionSteps => Set<ExecutionStep>();
    public DbSet<DurableJob> DurableJobs => Set<DurableJob>();
    public DbSet<AgentDefinition> AgentDefinitions => Set<AgentDefinition>();
    public DbSet<AgentRun> AgentRuns => Set<AgentRun>();
    public DbSet<OrganisationTask> Tasks => Set<OrganisationTask>();
    public DbSet<WorkflowSchedule> WorkflowSchedules => Set<WorkflowSchedule>();
    public DbSet<WebhookTrigger> WebhookTriggers => Set<WebhookTrigger>();
    public DbSet<WebhookDelivery> WebhookDeliveries => Set<WebhookDelivery>();
    public DbSet<IntegrationConnection> IntegrationConnections => Set<IntegrationConnection>();
    public DbSet<AiUsageRecord> AiUsage => Set<AiUsageRecord>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<AppUser>().HasIndex(x => x.NormalizedEmail).IsUnique();
        model.Entity<Organisation>().HasIndex(x => x.Slug).IsUnique();
        model.Entity<OrganisationMember>().HasKey(x => new { x.OrganisationId, x.UserId });
        model.Entity<OrganisationMember>().HasOne(x => x.Organisation).WithMany().HasForeignKey(x => x.OrganisationId);
        model.Entity<OrganisationMember>().HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId);
        model.Entity<Workflow>().HasIndex(x => new { x.OrganisationId, x.UpdatedAt });
        model.Entity<WorkflowVersion>().HasIndex(x => new { x.OrganisationId, x.WorkflowId, x.Version }).IsUnique();
        model.Entity<WorkflowExecution>().HasIndex(x => new { x.OrganisationId, x.CreatedAt });
        model.Entity<ExecutionStep>().HasIndex(x => new { x.ExecutionId, x.Attempt });
        model.Entity<DurableJob>().HasIndex(x => new { x.Status, x.AvailableAt });
        model.Entity<DurableJob>().HasIndex(x => x.ExecutionId).IsUnique();
        model.Entity<AgentDefinition>().HasIndex(x => new { x.OrganisationId, x.Name }).IsUnique();
        model.Entity<AgentRun>().HasIndex(x => new { x.OrganisationId, x.CreatedAt });
        model.Entity<OrganisationTask>().HasIndex(x => new { x.OrganisationId, x.Status, x.CreatedAt });
        model.Entity<WorkflowSchedule>().HasIndex(x => new { x.Enabled, x.NextRunAt });
        model.Entity<WebhookTrigger>().HasIndex(x => new { x.OrganisationId, x.WorkflowId }).IsUnique();
        model.Entity<WebhookDelivery>().HasIndex(x => new { x.TriggerId, x.EventId }).IsUnique();
        model.Entity<IntegrationConnection>().HasIndex(x => new { x.OrganisationId, x.Provider, x.Name }).IsUnique();
        model.Entity<AiUsageRecord>().HasIndex(x => new { x.OrganisationId, x.CreatedAt });
    }
}

public sealed class WorkflowSchedule
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrganisationId { get; set; }
    public Guid WorkflowId { get; set; }
    public int IntervalMinutes { get; set; }
    public DateTimeOffset NextRunAt { get; set; }
    public bool Enabled { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class WebhookTrigger
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrganisationId { get; set; }
    public Guid WorkflowId { get; set; }
    public string SecretHash { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class WebhookDelivery
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid TriggerId { get; set; }
    public string EventId { get; set; } = "";
    public DateTimeOffset ReceivedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class IntegrationConnection
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrganisationId { get; set; }
    public string Provider { get; set; } = "";
    public string Name { get; set; } = "";
    public string Status { get; set; } = "NeedsSetup";
    public string EncryptedCredentials { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class AiUsageRecord
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrganisationId { get; set; }
    public Guid UserId { get; set; }
    public string Feature { get; set; } = "";
    public string Model { get; set; } = "";
    public int? InputTokens { get; set; }
    public int? OutputTokens { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class AgentDefinition
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrganisationId { get; set; }
    public string Name { get; set; } = "";
    public string Instructions { get; set; } = "";
    public string Model { get; set; } = "gpt-4o-mini";
    public string ToolAllowlistJson { get; set; } = "[]";
    public bool RequiresApprovalForActions { get; set; } = true;
    public bool IsActive { get; set; } = true;
    public Guid CreatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class AgentRun
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrganisationId { get; set; }
    public Guid AgentDefinitionId { get; set; }
    public string Status { get; set; } = "Queued";
    public string InputJson { get; set; } = "{}";
    public string OutputJson { get; set; } = "{}";
    public string? ProposedTaskJson { get; set; }
    public string? Decision { get; set; }
    public Guid? DecidedBy { get; set; }
    public DateTimeOffset? DecidedAt { get; set; }
    public string? Error { get; set; }
    public int? InputTokens { get; set; }
    public int? OutputTokens { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? CompletedAt { get; set; }
}

public sealed class OrganisationTask
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrganisationId { get; set; }
    public Guid SourceAgentRunId { get; set; }
    public Guid CreatedBy { get; set; }
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    public string Status { get; set; } = "Open";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class Workflow
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrganisationId { get; set; }
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string Status { get; set; } = "Draft";
    public int CurrentVersion { get; set; } = 1;
    public Guid CreatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class WorkflowVersion
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrganisationId { get; set; }
    public Guid WorkflowId { get; set; }
    public int Version { get; set; }
    public string DefinitionJson { get; set; } = "{}";
    public string ValidationErrorsJson { get; set; } = "[]";
    public Guid CreatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class WorkflowExecution
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrganisationId { get; set; }
    public Guid WorkflowId { get; set; }
    public Guid WorkflowVersionId { get; set; }
    public string Status { get; set; } = "Queued";
    public string InputJson { get; set; } = "{}";
    public string ResultJson { get; set; } = "{}";
    public string? Error { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? CompletedAt { get; set; }
    public int Attempt { get; set; }
}

public sealed class ExecutionStep
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrganisationId { get; set; }
    public Guid ExecutionId { get; set; }
    public string NodeId { get; set; } = "";
    public int Attempt { get; set; }
    public string Status { get; set; } = "Running";
    public string InputJson { get; set; } = "{}";
    public string OutputJson { get; set; } = "{}";
    public string? Error { get; set; }
    public DateTimeOffset StartedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? CompletedAt { get; set; }
}

public sealed class DurableJob
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ExecutionId { get; set; }
    public string Status { get; set; } = "Queued";
    public int Attempts { get; set; }
    public DateTimeOffset AvailableAt { get; set; } = DateTimeOffset.UtcNow;
    public string? LeaseOwner { get; set; }
    public DateTimeOffset? LeaseUntil { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class AppUser
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Email { get; set; } = "";
    public string NormalizedEmail { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string PasswordHash { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class Organisation
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public string Slug { get; set; } = "";
    public string TimeZone { get; set; } = "Africa/Johannesburg";
    public string Locale { get; set; } = "en-ZA";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class OrganisationMember
{
    public Guid OrganisationId { get; set; }
    public Organisation Organisation { get; set; } = null!;
    public Guid UserId { get; set; }
    public AppUser User { get; set; } = null!;
    public string Role { get; set; } = "Owner";
    public DateTimeOffset JoinedAt { get; set; } = DateTimeOffset.UtcNow;
}
