using System.Security.Cryptography;
using System.Text;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;

namespace Sales.Api.Features.Directory;

internal interface IOrderingMail
{
    Task SendAsync(string? recipient, string path, CancellationToken token);
}

internal sealed class OrderingMail(IConfiguration configuration) : IOrderingMail
{
    public async Task SendAsync(string? recipient, string path, CancellationToken token)
    {
        var settings = configuration.GetSection("OrderingMail");
        string Required(string key) => settings[key] ?? throw new InvalidOperationException($"Missing OrderingMail:{key}");
        var origin = new Uri(Required("Website"));
        if (origin.Scheme != Uri.UriSchemeHttps)
            throw new InvalidOperationException("The ordering website must use HTTPS.");
        var message = new MimeMessage();
        message.From.Add(MailboxAddress.Parse(Required("From")));
        message.To.Add(MailboxAddress.Parse(recipient ?? Required("ManagerInbox")));
        message.Subject = recipient == null ? "Review an online ordering request" : "Set up online ordering";
        message.Body = new TextPart("plain") { Text = $"{message.Subject}\n\n{new Uri(origin, path)}" };
        using var smtp = new SmtpClient();
        var security = settings.GetValue("Security", SecureSocketOptions.StartTls);
        if (security != SecureSocketOptions.StartTls && security != SecureSocketOptions.SslOnConnect &&
            (security != SecureSocketOptions.None || settings["Username"] != null))
            throw new InvalidOperationException("Use TLS for authenticated ordering mail.");
        await smtp.ConnectAsync(Required("Host"), settings.GetValue("Port", 587), security, token);
        if (settings["Username"] is { } user)
            await smtp.AuthenticateAsync(user, Required("Password"), token);
        await smtp.SendAsync(message, token);
        await smtp.DisconnectAsync(true, token);
    }
}

internal static class OrderingInvitations
{
    internal static string Hash(string code) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(code)));

    internal static string Prepare(CustomerAccess account, DateTimeOffset now)
    {
        string code = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        account.InvitationHash = Hash(code);
        account.ExpiresAtUtc = now.AddDays(7);
        account.State = AccessState.Invited;
        return $"/customer/invitation/{account.ContactId}#code={code}";
    }
}
