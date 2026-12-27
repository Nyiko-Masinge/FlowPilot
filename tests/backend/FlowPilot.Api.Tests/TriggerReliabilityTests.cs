using FlowPilot.Api.Data;
using FlowPilot.Api.Workflows;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace FlowPilot.Api.Tests;

public sealed class TriggerReliabilityTests
{
    [Fact]
    public void WebhookSignatureAcceptsValidPayloadAndRejectsTampering()
    {
        const string key = "test-only-secret";
        const string timestamp = "1790000000";
        const string eventId = "evt_12345678";
        const string body = "{\"value\":1}";
        var now = DateTimeOffset.FromUnixTimeSeconds(long.Parse(timestamp));
        var signature = WebhookSignature.Create(key, timestamp, eventId, body);

        Assert.True(WebhookSignature.Verify(key, timestamp, eventId, body, signature, now));
        Assert.False(WebhookSignature.Verify(key, timestamp, eventId, body + " ", signature, now));
        Assert.False(WebhookSignature.Verify(key, timestamp, eventId, body, signature, now.AddMinutes(6)));
        Assert.False(WebhookSignature.Verify(key, timestamp, "short", body, signature, now));
    }

    [Fact]
    public async Task WebhookDeliveryIndexRejectsReplayedEventId()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;
        await using var db = new AppDbContext(options);
        await db.Database.EnsureCreatedAsync();
        var triggerId = Guid.NewGuid();
        db.WebhookDeliveries.Add(new WebhookDelivery { TriggerId = triggerId, EventId = "evt_replay_123" });
        await db.SaveChangesAsync();
        db.WebhookDeliveries.Add(new WebhookDelivery { TriggerId = triggerId, EventId = "evt_replay_123" });

        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public void ScheduleIsDueOnlyWhenEnabledAndAtOrPastNextRun()
    {
        var now = DateTimeOffset.UtcNow;
        var schedule = new WorkflowSchedule { Enabled = true, NextRunAt = now };

        Assert.True(ScheduleWorker.IsDue(schedule, now));
        schedule.NextRunAt = now.AddSeconds(1);
        Assert.False(ScheduleWorker.IsDue(schedule, now));
        schedule.Enabled = false;
        Assert.False(ScheduleWorker.IsDue(schedule, now.AddMinutes(1)));
    }
}
