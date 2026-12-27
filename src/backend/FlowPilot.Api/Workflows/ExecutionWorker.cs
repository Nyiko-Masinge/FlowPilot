using System.Text.Json;
using FlowPilot.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace FlowPilot.Api.Workflows;

public sealed class ExecutionQueue
{
    private readonly IServiceScopeFactory scopeFactory;
    public ExecutionQueue(IServiceScopeFactory scopeFactory) => this.scopeFactory = scopeFactory;
    public async Task EnqueueAsync(Guid executionId, CancellationToken token = default)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        if (!await db.DurableJobs.AnyAsync(x => x.ExecutionId == executionId, token))
            db.DurableJobs.Add(new DurableJob { ExecutionId = executionId });
        await db.SaveChangesAsync(token);
    }
}

public sealed class ExecutionWorker(IServiceScopeFactory scopeFactory, ILogger<ExecutionWorker> logger) : BackgroundService
{
    public static bool IsClaimable(DurableJob job, DateTimeOffset now) =>
        (job.Status == "Queued" && job.AvailableAt <= now) || (job.Status == "Running" && job.LeaseUntil < now);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var id = await ClaimNext(stoppingToken);
            if (id is null) { await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken); continue; }
            await RunWithRetry(id.Value, stoppingToken);
        }
    }

    private async Task<Guid?> ClaimNext(CancellationToken token)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var now = DateTimeOffset.UtcNow;
        var candidates = await db.DurableJobs.Where(x => x.Status == "Queued" || x.Status == "Running").Take(100).ToListAsync(token);
        var job = candidates.Where(x => IsClaimable(x, now)).OrderBy(x => x.CreatedAt).FirstOrDefault();
        if (job is null) return null;
        job.Status = "Running"; job.LeaseOwner = Environment.MachineName + ":" + Environment.ProcessId; job.LeaseUntil = now.AddMinutes(2); job.Attempts++;
        try { await db.SaveChangesAsync(token); } catch (DbUpdateConcurrencyException) { return null; }
        return job.ExecutionId;
    }

    private async Task RunWithRetry(Guid id, CancellationToken token)
    {
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            try { await RunOnce(id, attempt, token); return; }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (TimeoutException ex)
            {
                logger.LogWarning(ex, "Execution {ExecutionId} exceeded its timeout", id);
                using var scope = scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var execution = await db.WorkflowExecutions.FindAsync([id], token);
                if (execution is not null) { execution.Status = "TimedOut"; execution.Error = ex.Message; execution.CompletedAt = DateTimeOffset.UtcNow; }
                var job = await db.DurableJobs.SingleOrDefaultAsync(x => x.ExecutionId == id, token);
                if (job is not null) { job.Status = "Failed"; job.LeaseUntil = null; }
                await db.SaveChangesAsync(token);
                return;
            }
            catch (Exception ex) when (attempt < 3 && !token.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Execution {ExecutionId} failed on attempt {Attempt}", id, attempt);
                await Task.Delay(TimeSpan.FromSeconds(Math.Pow(2, attempt)), token);
                using var scope = scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var execution = await db.WorkflowExecutions.FindAsync([id], token);
                if (execution is null || execution.Status == "Cancelled") return;
                execution.Attempt = attempt;
                await db.SaveChangesAsync(token);
                var job = await db.DurableJobs.SingleOrDefaultAsync(x => x.ExecutionId == id, token);
                if (job is not null) { job.Status = "Queued"; job.AvailableAt = DateTimeOffset.UtcNow.AddSeconds(Math.Pow(2, attempt)); job.LeaseUntil = null; await db.SaveChangesAsync(token); }
                return;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Execution {ExecutionId} failed permanently", id);
                using var scope = scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var execution = await db.WorkflowExecutions.FindAsync([id], token);
                if (execution is not null) { execution.Status = "Failed"; execution.Error = ex.Message; execution.CompletedAt = DateTimeOffset.UtcNow; }
                var job = await db.DurableJobs.SingleOrDefaultAsync(x => x.ExecutionId == id, token);
                if (job is not null) { job.Status = "Failed"; job.LeaseUntil = null; }
                await db.SaveChangesAsync(token);
            }
        }
    }

    private async Task RunOnce(Guid id, int attempt, CancellationToken token)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var execution = await db.WorkflowExecutions.SingleOrDefaultAsync(x => x.Id == id, token);
        if (execution is null || execution.Status == "Cancelled" || execution.Status == "Completed") return;
        execution.Status = "Running"; execution.Attempt = attempt; execution.Error = null;
        await db.SaveChangesAsync(token);
        var version = await db.WorkflowVersions.SingleAsync(x => x.Id == execution.WorkflowVersionId, token);
        var definition = WorkflowEngine.Parse(version.DefinitionJson);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        var previousSteps = await db.ExecutionSteps.Where(x => x.ExecutionId == id && x.Status == "Completed").OrderBy(x => x.StartedAt).ToListAsync(token);
        var checkpoint = previousSteps.LastOrDefault();
        var resumeOutput = checkpoint is null ? System.Text.Json.Nodes.JsonNode.Parse(execution.InputJson) as System.Text.Json.Nodes.JsonObject ?? new() : System.Text.Json.Nodes.JsonNode.Parse(checkpoint.InputJson) as System.Text.Json.Nodes.JsonObject ?? new();
        string? resumeBranch = null;
        if (checkpoint is not null)
        {
            using var priorStep = JsonDocument.Parse(checkpoint.OutputJson);
            if (priorStep.RootElement.TryGetProperty("branch", out var branch)) resumeBranch = branch.GetString();
        }
        (System.Text.Json.Nodes.JsonObject output, IReadOnlyList<object> steps) result;
        try
        {
            result = WorkflowEngine.Execute(definition, resumeOutput, timeout.Token, checkpoint?.NodeId, resumeBranch, (state, step) =>
            {
                db.Entry(execution).Reload();
                if (execution.Status == "Cancelled") throw new OperationCanceledException("Execution was cancelled by a user.");
                var serialized = JsonSerializer.Serialize(step);
                var nodeId = JsonDocument.Parse(serialized).RootElement.GetProperty("nodeId").GetString() ?? "unknown";
                db.ExecutionSteps.Add(new ExecutionStep { OrganisationId = execution.OrganisationId, ExecutionId = id, Attempt = attempt, NodeId = nodeId, Status = "Completed", InputJson = state.ToJsonString(), OutputJson = serialized, CompletedAt = DateTimeOffset.UtcNow });
                db.SaveChanges();
            });
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { throw new TimeoutException("Workflow execution exceeded the 30 second limit."); }
        var (output, steps) = result;
        var completedSteps = await db.ExecutionSteps.Where(x => x.ExecutionId == id && x.Status == "Completed").OrderBy(x => x.StartedAt).Select(x => x.OutputJson).ToListAsync(token);
        var allSteps = completedSteps.Select(json => { using var document = JsonDocument.Parse(json); return document.RootElement.Clone(); }).ToArray();
        execution.Status = "Completed"; execution.ResultJson = JsonSerializer.Serialize(new { output, steps = allSteps }); execution.CompletedAt = DateTimeOffset.UtcNow;
        var job = await db.DurableJobs.SingleOrDefaultAsync(x => x.ExecutionId == id, token);
        if (job is not null) { job.Status = "Completed"; job.LeaseUntil = null; }
        await db.SaveChangesAsync(token);
    }
}
