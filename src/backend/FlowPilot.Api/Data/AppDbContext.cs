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
    }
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
