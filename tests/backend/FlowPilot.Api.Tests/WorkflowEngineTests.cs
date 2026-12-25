using System.Text.Json.Nodes;
using FlowPilot.Api.Data;
using FlowPilot.Api.Workflows;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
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

        var version = await db.Database.SqlQueryRaw<int>("SELECT Version AS Value FROM SchemaMigrations").SingleAsync();
        Assert.Equal(SchemaMigrator.CurrentVersion, version);
    }
}
