using System.ComponentModel.DataAnnotations;
using System.Net.Mail;

namespace Sales;

internal static class EmailRules
{
    public const int MaxLength = 254;

    /// <summary>Whether it is one email address and nothing else.</summary>
    public static bool IsValid(string email) =>
        email.Length <= MaxLength && !email.Any(char.IsWhiteSpace) && new EmailAddressAttribute().IsValid(email) &&
        MailAddress.TryCreate(email, out MailAddress? address) && address.Address == email;
}
