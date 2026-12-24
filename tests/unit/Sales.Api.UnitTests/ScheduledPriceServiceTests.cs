using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Platform.IntegrationTests;

namespace Sales.Api.UnitTests;

public sealed class ScheduledPriceServiceTests
{
    private static readonly DateTimeOffset Midnight = new(2027, 6, 30, 23, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Should_StartThePriceWhenItsDayBegins_When_TheServiceRuns()
    {
        await using OrderingTestDatabase database = await OrderingTestDatabase.CreateAsync();
        await using OrderingDbContext db = database.CreateContext();
        var clock = new FakeTimeProvider(Midnight.AddSeconds(-20));
        Guid product = (await new CatalogStore(db, clock).TryAddAsync("SUN-200", "SPF30", 12m)).Item!.Id;
        await new ProductStore(db, clock).SchedulePriceAsync(product, 13m, new DateOnly(2027, 7, 1));
        var logger = new RecordingLogger<ScheduledPriceService>();
        int attempts = 0;
        await using ServiceProvider services = new ServiceCollection()
            .AddScoped(_ => Interlocked.Increment(ref attempts) == 1
                ? throw new InvalidOperationException("The database is away.")
                : new ProductStore(database.CreateContext(), clock))
            .BuildServiceProvider();
        using var service = new ScheduledPriceService(
            services.GetRequiredService<IServiceScopeFactory>(), clock, logger);

        // The first attempt fails, which must not stop the ones after it.
        await service.StartAsync(TestContext.Current.CancellationToken);
        await WaitUntilAsync(() => logger.Entries.Count == 1);
        Assert.Equal(LogLevel.Error, Assert.Single(logger.Entries).Level);
        Assert.Equal(12m, await ReadPriceAsync());

        // The wait ends when the day begins, not a minute after the last attempt.
        await WaitUntilAsync(() =>
        {
            if (clock.GetUtcNow() < Midnight)
                clock.Advance(TimeSpan.FromSeconds(20));
            return logger.Entries.Count == 2;
        });
        await service.StopAsync(TestContext.Current.CancellationToken);

        Assert.Equal((LogLevel.Information, "Started 1 scheduled prices."),
            (logger.Entries[1].Level, logger.Entries[1].Message));
        Assert.Equal(13m, await ReadPriceAsync());

        Task<decimal> ReadPriceAsync() =>
            db.CatalogItems.Where(item => item.Id == product).Select(item => item.UnitPrice).SingleAsync();
    }

    private static async Task WaitUntilAsync(Func<bool> isDone)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        while (!isDone())
            await Task.Delay(20, timeout.Token);
    }
}
