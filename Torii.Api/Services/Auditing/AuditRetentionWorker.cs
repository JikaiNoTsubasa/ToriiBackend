using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Torii.Api.Data;
using Torii.Api.Models;

namespace Torii.Api.Services.Auditing;

/// <summary>Audit log options, bound to the "Audit" configuration section.</summary>
public class AuditOptions
{
    /// <summary>Days an entry is kept (R47); 0 keeps them forever.</summary>
    public int RetentionDays { get; set; } = 365;
}

/// <summary>
/// Once a day, deletes the audit entries older than <see cref="AuditOptions.RetentionDays"/> (R47)
/// and records the purge as one AUDIT_PURGED entry. The only deletion of the audit log: the
/// append-only trigger lets it through because the transaction sets <c>torii.audit_purge</c>.
/// </summary>
public sealed class AuditRetentionWorker(
    IServiceScopeFactory scopes,
    IOptions<AuditOptions> options,
    ILogger<AuditRetentionWorker> logger) : BackgroundService
{
    private static readonly TimeSpan Period = TimeSpan.FromDays(1);
    private static readonly TimeSpan FirstRunDelay = TimeSpan.FromMinutes(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(FirstRunDelay, stoppingToken);
            using var timer = new PeriodicTimer(Period);
            do
            {
                try
                {
                    await PurgeAsync(stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogError(ex, "Audit log purge failed.");
                }
            } while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutting down.
        }
    }

    private async Task PurgeAsync(CancellationToken ct)
    {
        var days = options.Value.RetentionDays;
        if (days <= 0)
            return;

        var before = DateTime.UtcNow.AddDays(-days);
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ToriiDbContext>();

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlRawAsync("SET LOCAL torii.audit_purge = 'on'", ct);
        var purged = await db.AuditLogs.Where(a => a.OccurredAt < before).ExecuteDeleteAsync(ct);
        await transaction.CommitAsync(ct);

        if (purged == 0)
            return;
        logger.LogInformation("Audit log purge: {Count} entries older than {Before:O} deleted.", purged, before);
        await scope.ServiceProvider.GetRequiredService<AuditWriter>()
            .WriteAsync(AuditAction.AUDIT_PURGED, nameof(AuditLog), details: new { purged, before, retentionDays = days }, ct: ct);
    }
}
