using FlowPilot.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace FlowPilot.Api.Workflows;

public sealed class ScheduleWorker(IServiceScopeFactory scopes, ExecutionQueue queue, ILogger<ScheduleWorker> logger) : BackgroundService
{
    public static bool IsDue(WorkflowSchedule schedule, DateTimeOffset now) => schedule.Enabled && schedule.NextRunAt <= now;
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var now = DateTimeOffset.UtcNow;
                var due = (await db.WorkflowSchedules.Where(x => x.Enabled && x.NextRunAt <= now).OrderBy(x => x.NextRunAt).Take(200).ToListAsync(stoppingToken));
                foreach (var schedule in due)
                {
                    var workflow = await db.Workflows.SingleOrDefaultAsync(x => x.Id == schedule.WorkflowId && x.OrganisationId == schedule.OrganisationId && x.Status == "Active", stoppingToken);
                    if (workflow is null) { schedule.Enabled = false; await db.SaveChangesAsync(stoppingToken); continue; }
                    var version = await db.WorkflowVersions.SingleAsync(x => x.WorkflowId == workflow.Id && x.OrganisationId == schedule.OrganisationId && x.Version == workflow.CurrentVersion, stoppingToken);
                    var execution = new WorkflowExecution { OrganisationId = schedule.OrganisationId, WorkflowId = workflow.Id, WorkflowVersionId = version.Id, InputJson = "{}" };
                    db.WorkflowExecutions.Add(execution);
                    schedule.NextRunAt = DateTimeOffset.UtcNow.AddMinutes(schedule.IntervalMinutes);
                    await db.SaveChangesAsync(stoppingToken);
                    await queue.EnqueueAsync(execution.Id, stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { logger.LogError(ex, "Schedule poll failed"); }
            await Task.Delay(TimeSpan.FromSeconds(15), stoppingToken);
        }
    }
}
