using System.Collections.Concurrent;
using System.Threading.Channels;
using IdentityServerProject.Configuration;
using IdentityServerProject.Email;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace IdentityServerProject.Admin.UnitTests.Accounts;

public sealed class EmailDeliveryTests
{
    [Theory]
    [InlineData(0, 1, true)]
    [InlineData(2, 3, true)]
    [InlineData(5, 3, false)]
    public async Task Should_RetryThenContinueWithNextEmail_When_ServerFails(
        int failures, int expectedAttempts, bool isDelivered)
    {
        var transport = new StubTransport { FailuresBeforeSuccess = failures };
        using var delivery = CreateDelivery(transport);
        await delivery.StartAsync(CancellationToken.None);

        delivery.Enqueue(new EmailMessage("first@example.com", "First", ""));
        await transport.WaitForAttemptsAsync(expectedAttempts);
        transport.FailuresBeforeSuccess = 0;
        delivery.Enqueue(new EmailMessage("second@example.com", "Second", ""));
        await transport.WaitForAttemptsAsync(expectedAttempts + 1);

        Assert.Equal(isDelivered ? ["First", "Second"] : ["Second"], transport.Delivered.Select(m => m.Subject));
        await delivery.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Should_SendOtherEmails_When_OneIsWaitingToBeTriedAgain()
    {
        var transport = new StubTransport { FailingAddress = "bad@example.com" };
        var clock = new HeldTimeProvider();
        using var delivery = CreateDelivery(transport, clock);
        await delivery.StartAsync(CancellationToken.None);

        delivery.Enqueue(new EmailMessage("bad@example.com", "Bad", ""));
        Assert.Equal(TimeSpan.FromSeconds(5), await clock.NextDelayAsync());
        delivery.Enqueue(new EmailMessage("good@example.com", "Good", ""));
        await transport.WaitForAttemptsAsync(2);
        Assert.Equal(["Good"], transport.Delivered.Select(m => m.Subject));

        clock.EndDelay();
        Assert.Equal(TimeSpan.FromSeconds(10), await clock.NextDelayAsync());
        transport.FailingAddress = null;
        clock.EndDelay();
        await transport.WaitForAttemptsAsync(4);
        Assert.Equal(["Good", "Bad"], transport.Delivered.Select(m => m.Subject));
        await delivery.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Should_SendOtherEmails_When_ServerIsSlowToAcceptOne()
    {
        var transport = new StubTransport { SlowAddress = "slow@example.com" };
        using var delivery = CreateDelivery(transport);
        await delivery.StartAsync(CancellationToken.None);

        delivery.Enqueue(new EmailMessage("slow@example.com", "Slow", ""));
        delivery.Enqueue(new EmailMessage("good@example.com", "Good", ""));
        await transport.WaitForAttemptsAsync(1);

        Assert.Equal(["Good"], transport.Delivered.Select(m => m.Subject));
        await delivery.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Should_StopAtOnce_When_EmailsAreWaitingToBeTriedAgain()
    {
        var transport = new StubTransport { FailuresBeforeSuccess = 1 };
        var clock = new HeldTimeProvider();
        using var delivery = CreateDelivery(transport, clock);
        await delivery.StartAsync(CancellationToken.None);
        delivery.Enqueue(new EmailMessage("a@example.com", "Waiting", ""));
        await clock.NextDelayAsync();

        await delivery.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Empty(transport.Delivered);
        Assert.True(delivery.ExecuteTask!.IsCompleted);
        Assert.False(delivery.ExecuteTask.IsFaulted);
    }

    [Fact]
    public async Task Should_KeepEachTransportUntilTheQueueIsEmpty()
    {
        var transport = new StubTransport();
        int created = 0;
        using ServiceProvider services = new ServiceCollection()
            .AddScoped<IEmailTransport>(_ =>
            {
                Interlocked.Increment(ref created);
                return transport;
            })
            .BuildServiceProvider();
        using var delivery = new EmailDeliveryService(
            services.GetRequiredService<IServiceScopeFactory>(), new InstantTimeProvider(), NullLogger<EmailDeliveryService>.Instance);
        for (int i = 0; i < 50; i++)
            delivery.Enqueue(new EmailMessage($"{i}@example.com", "Hello", ""));

        await delivery.StartAsync(CancellationToken.None);
        await transport.WaitForAttemptsAsync(50);

        Assert.InRange(created, 1, 3);
        await delivery.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Should_SendOncePerKindAndAddress_When_RequestedRepeatedly()
    {
        var transport = new StubTransport();
        using var delivery = CreateDelivery(transport);
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var emails = new AccountEmailSender(delivery, cache, Options.Create(new AccountOptions { ApplicationName = "Contoso" }));
        await delivery.StartAsync(CancellationToken.None);

        emails.SendPasswordReset("a@example.com", "https://one");
        emails.SendPasswordReset("A@EXAMPLE.COM", "https://two");
        emails.SendConfirmation("a@example.com", "https://three");
        emails.SendPasswordReset("b@example.com", "https://four");
        await transport.WaitForAttemptsAsync(3);

        Assert.Equal(["a@example.com", "a@example.com", "b@example.com"], transport.Delivered.Select(m => m.To).Order());
        Assert.Contains(transport.Delivered, message => message.Body.Contains("https://one"));
        Assert.DoesNotContain(transport.Delivered, message => message.Body.Contains("https://two"));
        Assert.All(transport.Delivered, message => Assert.Contains("Contoso", message.Subject));
        await delivery.StopAsync(CancellationToken.None);
    }

    private static EmailDeliveryService CreateDelivery(IEmailTransport transport, TimeProvider? timeProvider = null) =>
        new(
            new ServiceCollection().AddSingleton(transport).BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
            timeProvider ?? new InstantTimeProvider(),
            NullLogger<EmailDeliveryService>.Instance);

    private sealed class StubTransport : IEmailTransport
    {
        private readonly SemaphoreSlim _attempted = new(0);
        private int _attempts;
        private int _finished;

        public int FailuresBeforeSuccess { get; set; }
        public string? FailingAddress { get; set; }

        /// <summary>Emails to this address never finish, and do not count as an attempt.</summary>
        public string? SlowAddress { get; init; }

        public ConcurrentQueue<EmailMessage> Delivered { get; } = new();

        public async Task SendAsync(EmailMessage message, CancellationToken cancellationToken)
        {
            if (message.To == SlowAddress)
                await Task.Delay(Timeout.Infinite, cancellationToken);

            bool isFailure = Interlocked.Increment(ref _attempts) <= FailuresBeforeSuccess || message.To == FailingAddress;
            if (!isFailure)
                Delivered.Enqueue(message);

            // Counted only now, so that a test that waits for the attempt also sees what it delivered.
            Interlocked.Increment(ref _finished);
            _attempted.Release();
            if (isFailure)
                throw new IOException("The server is unavailable.");
        }

        public async Task WaitForAttemptsAsync(int total)
        {
            while (Volatile.Read(ref _finished) < total)
                Assert.True(await _attempted.WaitAsync(TimeSpan.FromSeconds(10)), "No further attempt was made.");
        }
    }

    /// <summary>Runs retry delays at once.</summary>
    private sealed class InstantTimeProvider : TimeProvider
    {
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
            base.CreateTimer(callback, state, TimeSpan.Zero, period);
    }

    /// <summary>Holds each retry delay until the test ends it.</summary>
    private sealed class HeldTimeProvider : TimeProvider
    {
        private readonly Channel<(TimeSpan Delay, Action End)> _started = Channel.CreateUnbounded<(TimeSpan, Action)>();
        private Action? _end;

        public async Task<TimeSpan> NextDelayAsync()
        {
            (TimeSpan delay, _end) = await _started.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
            return delay;
        }

        public void EndDelay() => _end!();

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            _started.Writer.TryWrite((dueTime, () => callback(state)));
            return base.CreateTimer(callback, state, Timeout.InfiniteTimeSpan, period);
        }
    }
}
