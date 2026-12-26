using Microsoft.EntityFrameworkCore;
using Torii.Api.Data;
using Torii.Api.Services.Tenancy;

namespace Torii.Api.Services.InboundMail;

/// <summary>
/// Every minute, polls the enabled mailboxes whose interval has elapsed, one after the other,
/// each in its own DI scope entered in the mailbox's tenant. Runs in every API instance: with
/// several instances, use a single one for the mailboxes (the locks are in memory).
/// </summary>
public sealed class InboundEmailWorker(
    IServiceScopeFactory scopes,
    InboundMailboxLocks locks,
    ILogger<InboundEmailWorker> logger) : BackgroundService
{
    private static readonly TimeSpan Tick = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Tick);
        try
        {
            do
            {
                try
                {
                    await PollDueMailboxesAsync(stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogError(ex, "Inbound email polling failed.");
                }
            } while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutting down.
        }
    }

    private async Task PollDueMailboxesAsync(CancellationToken ct)
    {
        List<(long Id, long TenantId)> due;
        using (var scope = scopes.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ToriiDbContext>();
            var now = DateTime.UtcNow;
            // Every tenant's mailboxes: the worker runs outside any tenant context.
            var mailboxes = await db.InboundMailboxes
                .IgnoreQueryFilters()
                .AsNoTracking()
                .Where(m => m.IsActive && !m.IsDeleted)
                .Select(m => new { m.Id, m.TenantId, m.LastPolledAt, m.PollIntervalMinutes })
                .ToListAsync(ct);
            due = mailboxes
                .Where(m => m.LastPolledAt is null || m.LastPolledAt.Value.AddMinutes(m.PollIntervalMinutes) <= now.AddSeconds(5))
                .Select(m => (m.Id, m.TenantId))
                .ToList();
        }

        foreach (var (mailboxId, tenantId) in due)
        {
            if (!locks.TryEnter(mailboxId))
                continue; // an administrator is polling it right now
            try
            {
                using var scope = scopes.CreateScope();
                await scope.ServiceProvider.GetRequiredService<TenantContextResolver>().EnterSystemAsync(tenantId, ct);
                await scope.ServiceProvider.GetRequiredService<InboundMailboxPoller>().PollAsync(mailboxId, ct);
            }
            finally
            {
                locks.Release(mailboxId);
            }
        }
    }
}
