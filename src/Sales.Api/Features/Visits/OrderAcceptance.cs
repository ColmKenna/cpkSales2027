using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;

namespace Sales.Api.Features.Visits;

/// <summary>Accepts the pending orders whose cut-off has passed, which releases them to the warehouse.</summary>
internal sealed class OrderAcceptanceStore(OrderingDbContext db, OrderCutOff cutOff, TimeProvider timeProvider)
{
    /// <summary>
    ///     Returns how many orders it accepted. It is one statement, so several servers can run it at once, and a
    ///     rep's change that is being saved meanwhile either comes first or is refused by the higher revision.
    /// </summary>
    public Task<int> AcceptDueAsync(CancellationToken cancellationToken = default)
    {
        DateTimeOffset due = cutOff.LatestUtc;
        DateTimeOffset now = timeProvider.GetUtcNow();
        return db.LocationOrders
            .Where(order => order.State == LocationOrderState.Pending && order.SubmittedAtUtc < due)
            .ExecuteUpdateAsync(
                order => order
                    .SetProperty(o => o.State, LocationOrderState.Accepted)
                    .SetProperty(o => o.AcceptedAtUtc, now)
                    .SetProperty(o => o.Revision, o => o.Revision + 1),
                cancellationToken);
    }
}

/// <summary>
///     Accepts orders at each cut-off. It also looks every minute, which catches up after the application was stopped
///     or the database could not be reached, and finds an order whose submission was still being saved at the cut-off.
/// </summary>
internal sealed class OrderAcceptanceService(
    IServiceScopeFactory scopeFactory,
    OrderCutOff cutOff,
    TimeProvider timeProvider,
    ILogger<OrderAcceptanceService> logger) : BackgroundService
{
    private static readonly TimeSpan MaxWait = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            await AcceptDueAsync(stoppingToken);

            DateTimeOffset now = timeProvider.GetUtcNow();
            TimeSpan untilCutOff = cutOff.NextAfter(now) - now;
            await Task.Delay(untilCutOff < MaxWait ? untilCutOff : MaxWait, timeProvider, stoppingToken);
        }
    }

    private async Task AcceptDueAsync(CancellationToken stoppingToken)
    {
        try
        {
            await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
            int accepted = await scope.ServiceProvider.GetRequiredService<OrderAcceptanceStore>()
                .AcceptDueAsync(stoppingToken);
            if (accepted > 0)
                logger.LogInformation("Accepted {Count} orders at the order cut-off.", accepted);
        }
        catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
        {
            // An unhandled error would stop the whole application. The next attempt accepts the same orders.
            logger.LogError(exception, "Orders due at the order cut-off could not be accepted. Trying again shortly.");
        }
    }
}
