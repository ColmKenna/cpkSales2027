using System.Globalization;

namespace Sales;

/// <summary>One of a location's contacts, and how far they are with ordering online.</summary>
/// <param name="Status">
///     None, AwaitingApproval, NotSent, Declined, Invited, Expired, RenewalRequested, Active or Suspended.
/// </param>
/// <param name="ExpiresOn">The last day of an invitation that was sent, or null when there is none.</param>
/// <param name="CanSetUp">Whether the rep can ask for the account now, for the first time or again.</param>
/// <param name="CanRenew">Whether the rep can send the new invitation that the contact asked for, from their home page.</param>
public sealed record ContactAccountDto(
    int Id, string Name, string Status, string? DeclineReason, DateOnly? ExpiresOn, bool CanSetUp, bool CanRenew)
{
    public bool IsDeclined => Status == "Declined";

    public string StatusText => Status switch
    {
        "None" => "Not set up",
        "AwaitingApproval" => "Awaiting approval",
        "NotSent" => "Set up by a manager, but the invitation is not sent yet",
        "Declined" => $"Declined — {DeclineReason}",
        "Invited" => "Invited, but not signed in yet",
        "Expired" => "Invitation expired",
        "RenewalRequested" => "Invitation expired, and they asked for a new one",
        "Active" => "Active",
        "Suspended" => "Suspended, because the contact is inactive",
        _ => Status
    };

    /// <summary>What to know about the invitation, or null when there is nothing to add.</summary>
    public string? InvitationText => Status switch
    {
        "Invited" => $"The invitation expires on {ExpiresText}.",
        "Expired" => $"It expired on {ExpiresText}. They can ask for a new one with the link in their email.",
        _ => null
    };

    private string? ExpiresText => ExpiresOn?.ToString("d MMMM yyyy", CultureInfo.InvariantCulture);
}
