using Sales.Api.Features.Visits;

namespace Sales.Api.Features.Catalog;

/// <summary>
///     Starts scheduled prices when their day begins in Ireland. It also looks every minute, which catches up after the
///     application was stopped or the database could not be reached.
/// </summary>
internal sealed class ScheduledPriceService(
    IServiceScopeFactory scopeFactory,
    TimeProvider timeProvider,
    ILogger<ScheduledPriceService> logger) : PollingService(scopeFactory, timeProvider, logger)
{
    protected override DateTimeOffset NextRun(DateTimeOffset started, DateTimeOffset finished) =>
        BusinessCalendar.StartOf(BusinessCalendar.DayOf(started).AddDays(1));

    protected override Task<int> PollAsync(IServiceProvider services, CancellationToken token) =>
        services.GetRequiredService<ProductStore>().StartDuePricesAsync(cancellationToken: token);

    protected override void LogSuccess(int count) =>
        logger.LogInformation("Started {Count} scheduled prices.", count);

    protected override void LogFailure(Exception exception) =>
        logger.LogError(exception, "Scheduled prices that are due could not be started. Trying again shortly.");
}
