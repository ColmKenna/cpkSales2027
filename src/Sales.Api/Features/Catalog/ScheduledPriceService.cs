using Sales.Api.Features.Visits;

namespace Sales.Api.Features.Catalog;

/// <summary>
///     Starts scheduled prices when their day begins in Ireland. It also looks every minute, which catches up after the
///     application was stopped or the database could not be reached.
/// </summary>
internal sealed class ScheduledPriceService(
    IServiceScopeFactory scopeFactory,
    TimeProvider timeProvider,
    ILogger<ScheduledPriceService> logger) : BackgroundService
{
    private static readonly TimeSpan MaxWait = TimeSpan.FromMinutes(1);

    private readonly BusinessCalendar _calendar = new(timeProvider);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            // Read first, so that a day that begins during the attempt is not waited past.
            DateTimeOffset nextDay = BusinessCalendar.StartOf(_calendar.Today.AddDays(1));
            await StartDuePricesAsync(stoppingToken);

            TimeSpan untilNextDay = nextDay - timeProvider.GetUtcNow();
            TimeSpan wait = untilNextDay < MaxWait ? untilNextDay : MaxWait;
            if (wait > TimeSpan.Zero)
                await Task.Delay(wait, timeProvider, stoppingToken);
        }
    }

    private async Task StartDuePricesAsync(CancellationToken stoppingToken)
    {
        try
        {
            await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
            int started = await scope.ServiceProvider.GetRequiredService<ProductStore>()
                .StartDuePricesAsync(cancellationToken: stoppingToken);
            if (started > 0)
                logger.LogInformation("Started {Count} scheduled prices.", started);
        }
        catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
        {
            // An unhandled error would stop the whole application. The next attempt starts the same prices.
            logger.LogError(exception, "Scheduled prices that are due could not be started. Trying again shortly.");
        }
    }
}
