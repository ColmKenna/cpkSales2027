using IdentityServerProject.Configuration;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Options;
using MimeKit;

namespace IdentityServerProject.Email;

/// <summary>Opens a connection for the first email, and sends the next ones over it too.</summary>
public sealed class SmtpEmailTransport(
    IOptions<EmailOptions> emailOptions,
    IOptions<AccountOptions> accountOptions) : IEmailTransport, IAsyncDisposable
{
    private static readonly TimeSpan GoodbyeTimeout = TimeSpan.FromSeconds(5);

    // Startup validation makes sure the values used below are set.
    private readonly EmailOptions _options = emailOptions.Value;
    private SmtpClient? _client;

    public async Task SendAsync(EmailMessage message, CancellationToken cancellationToken)
    {
        using var mail = new MimeMessage();
        mail.From.Add(new MailboxAddress(accountOptions.Value.ApplicationName, _options.FromAddress!));
        mail.To.Add(new MailboxAddress(null, message.To));
        mail.Subject = message.Subject;
        mail.Body = new TextPart("plain") { Text = message.Body };

        try
        {
            if (_client is null)
            {
                _client = new SmtpClient { Timeout = 15_000 };
                await ConnectAsync(_client, cancellationToken);
            }

            await _client.SendAsync(new SmtpSendRequest(mail), cancellationToken);
        }
        catch
        {
            // The connection may be broken or half way through an email, so the next email opens another.
            _client?.Dispose();
            _client = null;
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_client is null)
            return;

        using var timeout = new CancellationTokenSource(GoodbyeTimeout);
        try
        {
            await _client.DisconnectAsync(quit: true, timeout.Token);
        }
        catch (Exception)
        {
            // Every email was already accepted, so there is nothing to report or to try again.
        }
        finally
        {
            _client.Dispose();
        }
    }

    private async Task ConnectAsync(SmtpClient client, CancellationToken cancellationToken)
    {
        await client.ConnectAsync(_options.Host!, _options.Port, (SecureSocketOptions)_options.Security, cancellationToken);
        if (!string.IsNullOrEmpty(_options.Username))
            await client.AuthenticateAsync(_options.Username, _options.Password!, cancellationToken);
    }
}
