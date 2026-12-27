using System.Text.Json.Nodes;
using FlowPilot.Api.Data;
using FlowPilot.Api.Workflows;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace FlowPilot.Api.Tests;

public sealed class WorkflowEngineTests
{
    [Fact]
    public void ValidLinearDefinitionProducesStableOrder()
    {
        var definition = new WorkflowDefinition(1,
            [new("start", "trigger.manual", null), new("set", "data.set", new JsonObject { ["key"] = "hello", ["value"] = "world" })],
            [new("start", "set")]);

        var result = WorkflowEngine.Validate(definition);

        Assert.True(result.IsValid);
        Assert.Equal(["start", "set"], result.ExecutionOrder);
    }

    [Fact]
    public void CyclesAreRejected()
    {
        var definition = new WorkflowDefinition(1,
            [new("start", "trigger.manual", null), new("a", "action.log", null), new("b", "action.log", null)],
            [new("start", "a"), new("a", "b"), new("b", "a")]);

        Assert.Contains(WorkflowEngine.Validate(definition).Errors, error => error.Contains("cycles"));
    }

    [Fact]
    public void ExecutionAppliesDataSetNode()
    {
        var definition = new WorkflowDefinition(1,
            [new("start", "trigger.manual", null), new("set", "data.set", new JsonObject { ["key"] = "answer", ["value"] = 42 })],
            [new("start", "set")]);

        var (output, steps) = WorkflowEngine.Execute(definition, new JsonObject());

        Assert.Equal(42, (int)output["answer"]!);
        Assert.Equal(2, steps.Count);
    }

    [Fact]
    public void ExecutionResumesAfterCompletedCheckpointWithoutRepeatingEarlierNodes()
    {
        var definition = new WorkflowDefinition(1,
            [new("start", "trigger.manual", null), new("first", "data.set", new JsonObject { ["key"] = "first", ["value"] = true }), new("second", "data.set", new JsonObject { ["key"] = "second", ["value"] = true })],
            [new("start", "first"), new("first", "second")]);
        JsonObject? checkpoint = null;
        Assert.Throws<InvalidOperationException>(() => WorkflowEngine.Execute(definition, new JsonObject(), onStepCompleted: (state, step) =>
        {
            if (step.ToString()!.Contains("first")) { checkpoint = state; throw new InvalidOperationException("simulated worker restart"); }
        }));

        var resumedNodes = new List<string>();
        var (output, _) = WorkflowEngine.Execute(definition, checkpoint!, resumeAfterNodeId: "first", onStepCompleted: (_, step) => resumedNodes.Add(step.ToString()!));

        Assert.True((bool)output["first"]!);
        Assert.True((bool)output["second"]!);
        Assert.Single(resumedNodes);
        Assert.Contains("second", resumedNodes[0]);
    }

    [Theory]
    [InlineData("approved", "true")]
    [InlineData("rejected", "false")]
    public void ConditionExecutesOnlyTheMatchingBranch(string inputValue, string expectedBranch)
    {
        var definition = new WorkflowDefinition(1,
            [
                new("start", "trigger.manual", null),
                new("check", "logic.condition", new JsonObject { ["key"] = "decision", ["equals"] = "approved" }),
                new("yes", "data.set", new JsonObject { ["key"] = "result", ["value"] = "yes" }),
                new("no", "data.set", new JsonObject { ["key"] = "result", ["value"] = "no" })
            ],
            [new("start", "check"), new("check", "yes", "true"), new("check", "no", "false")]);

        var (output, steps) = WorkflowEngine.Execute(definition, new JsonObject { ["decision"] = inputValue });

        Assert.Equal(expectedBranch == "true" ? "yes" : "no", (string)output["result"]!);
        Assert.Contains(steps, step => step.ToString()!.Contains(expectedBranch));
    }

    [Fact]
    public void ConditionRejectsDuplicateBranchConnections()
    {
        var definition = new WorkflowDefinition(1,
            [new("start", "trigger.manual", null), new("check", "logic.condition", new JsonObject { ["key"] = "x", ["equals"] = 1 }), new("a", "action.log", null), new("b", "action.log", null)],
            [new("start", "check"), new("check", "a", "true"), new("check", "b", "true")]);

        Assert.Contains(WorkflowEngine.Validate(definition).Errors, error => error.Contains("branch"));
    }

    [Fact]
    public async Task TenantMembershipAndWorkflowPermissionAreScopedToOrganisation()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;
        await using var db = new AppDbContext(options);
        await db.Database.EnsureCreatedAsync();
        var user = new AppUser { Email = "person@example.com", NormalizedEmail = "PERSON@EXAMPLE.COM", DisplayName = "Person", PasswordHash = "hash" };
        var first = new Organisation { Name = "First", Slug = "first" };
        var second = new Organisation { Name = "Second", Slug = "second" };
        db.AddRange(user, first, second, new OrganisationMember { UserId = user.Id, OrganisationId = first.Id, Role = "TeamMember" });
        await db.SaveChangesAsync();

        Assert.True(await TenantAuthorization.IsMemberAsync(db, first.Id, user.Id));
        Assert.False(await TenantAuthorization.IsMemberAsync(db, second.Id, user.Id));
        Assert.False(await TenantAuthorization.CanManageWorkflowsAsync(db, first.Id, user.Id));
    }

    [Fact]
    public async Task SchemaMigrationIsRecordedAndCanRunMoreThanOnce()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;
        await using var db = new AppDbContext(options);

        await SchemaMigrator.ApplyAsync(db);
        await SchemaMigrator.ApplyAsync(db);

        var version = await db.Database.SqlQueryRaw<int>("SELECT Version AS Value FROM SchemaMigrations ORDER BY Version DESC LIMIT 1").SingleAsync();
        Assert.Equal(SchemaMigrator.CurrentVersion, version);
    }

    [Fact]
    public void DurableJobLeaseRecoveryOnlyClaimsQueuedOrExpiredJobs()
    {
        var now = DateTimeOffset.UtcNow;
        Assert.True(ExecutionWorker.IsClaimable(new DurableJob { Status = "Queued", AvailableAt = now.AddSeconds(-1) }, now));
        Assert.True(ExecutionWorker.IsClaimable(new DurableJob { Status = "Running", LeaseUntil = now.AddSeconds(-1) }, now));
        Assert.False(ExecutionWorker.IsClaimable(new DurableJob { Status = "Running", LeaseUntil = now.AddMinutes(1) }, now));
        Assert.False(ExecutionWorker.IsClaimable(new DurableJob { Status = "Completed", AvailableAt = now.AddSeconds(-5) }, now));
    }

    [Fact]
    public async Task EnqueueCreatesOneDurableJobPerExecution()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var services = new ServiceCollection();
        services.AddDbContext<AppDbContext>(options => options.UseSqlite(connection));
        await using var provider = services.BuildServiceProvider();
        using (var scope = provider.CreateScope()) await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreatedAsync();
        var executionId = Guid.NewGuid();
        var queue = new ExecutionQueue(provider.GetRequiredService<IServiceScopeFactory>());

        await queue.EnqueueAsync(executionId);
        await queue.EnqueueAsync(executionId);

        using var readScope = provider.CreateScope();
        var db = readScope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(1, await db.DurableJobs.CountAsync(x => x.ExecutionId == executionId));
    }
}
