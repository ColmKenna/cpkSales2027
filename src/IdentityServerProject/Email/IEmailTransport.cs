namespace IdentityServerProject.Email;

/// <summary>
///     Delivers one email at a time. Replace this to use an email service that has its own API. Each sender
///     asks for its own instance when emails are waiting, and disposes it when there are no more.
/// </summary>
public interface IEmailTransport
{
    Task SendAsync(EmailMessage message, CancellationToken cancellationToken);
}
