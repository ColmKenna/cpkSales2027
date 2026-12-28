namespace Sales.Api.Features;

/// <summary>Each attempt gets a fresh scope. An unavailable database must not stop the host.</summary>
internal abstract class PollingService(IServiceScopeFactory scopeFactory, TimeProvider clock, ILogger logger)
    : BackgroundService
{
    private static readonly TimeSpan MaxWait = TimeSpan.FromMinutes(1);

    protected abstract Task<int> PollAsync(IServiceProvider services, CancellationToken token);
    protected abstract void LogSuccess(int count);
    protected abstract void LogFailure(Exception exception);

    protected virtual DateTimeOffset NextRun(DateTimeOffset started, DateTimeOffset finished) => finished + MaxWait;

    protected sealed override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            DateTimeOffset started = clock.GetUtcNow();
            try
            {
                await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
                int count = await PollAsync(scope.ServiceProvider, stoppingToken);
                if (count > 0)
                    LogSuccess(count);
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                LogFailure(exception);
            }

            DateTimeOffset finished = clock.GetUtcNow();
            TimeSpan wait = NextRun(started, finished) - finished;
            if (wait > TimeSpan.Zero)
                await Task.Delay(wait < MaxWait ? wait : MaxWait, clock, stoppingToken);
        }
    }
}
