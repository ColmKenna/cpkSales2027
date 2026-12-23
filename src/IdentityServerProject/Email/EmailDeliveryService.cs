using System.Threading.Channels;

namespace IdentityServerProject.Email;

/// <summary>
///     Sends queued emails in the background. The account pages answer without waiting, so neither the
///     response time nor a mail server failure shows whether an address has an account. Queued emails are
///     lost if the application stops, and the user can ask for another.
/// </summary>
public sealed class EmailDeliveryService(
    IServiceScopeFactory scopeFactory,
    TimeProvider timeProvider,
    ILogger<EmailDeliveryService> logger) : BackgroundService
{
    private const int MaxAttempts = 3;

    /// <summary>
    ///     Enough that one slow email does not hold up the others. Some mail services refuse more than three
    ///     connections from one account.
    /// </summary>
    private const int SenderCount = 3;

    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(5);

    private readonly Channel<QueuedEmail> _queue = Channel.CreateBounded<QueuedEmail>(1_000);

    public void Enqueue(EmailMessage message) => Enqueue(new QueuedEmail(message, Attempt: 1));

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.WhenAll(Enumerable.Range(0, SenderCount).Select(_ => SendQueuedAsync(stoppingToken)));

    private void Enqueue(QueuedEmail email)
    {
        if (!_queue.Writer.TryWrite(email))
            logger.LogError("The email queue is full. The email '{Subject}' was not sent.", email.Message.Subject);
    }

    private async Task SendQueuedAsync(CancellationToken stoppingToken)
    {
        while (await _queue.Reader.WaitToReadAsync(stoppingToken))
        {
            // Kept until the queue is empty, so that one connection can carry many emails.
            await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
            IEmailTransport transport = scope.ServiceProvider.GetRequiredService<IEmailTransport>();
            while (_queue.Reader.TryRead(out QueuedEmail? email))
                await TrySendAsync(transport, email, stoppingToken);
        }
    }

    private async Task TrySendAsync(IEmailTransport transport, QueuedEmail email, CancellationToken stoppingToken)
    {
        try
        {
            await transport.SendAsync(email.Message, stoppingToken);
        }
        catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
        {
            if (email.Attempt == MaxAttempts)
            {
                logger.LogError(exception, "The email '{Subject}' was not sent after {Attempts} attempts.",
                    email.Message.Subject, MaxAttempts);
                return;
            }

            logger.LogWarning(exception, "Attempt {Attempt} to send the email '{Subject}' failed.",
                email.Attempt, email.Message.Subject);

            // Not awaited, so the sender continues with the next email during the delay.
            _ = RetryLaterAsync(email, stoppingToken);
        }
    }

    private async Task RetryLaterAsync(QueuedEmail email, CancellationToken stoppingToken)
    {
        await Task.Delay(RetryDelay * email.Attempt, timeProvider, stoppingToken)
            .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        if (!stoppingToken.IsCancellationRequested)
            Enqueue(email with { Attempt = email.Attempt + 1 });
    }

    private sealed record QueuedEmail(EmailMessage Message, int Attempt);
}
