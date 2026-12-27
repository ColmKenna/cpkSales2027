namespace Sales.Api.Features.Directory;

internal enum AccessState { Pending, Invited, Declined, Active }

internal sealed class CustomerAccess
{
    public required int ContactId { get; init; }
    public Contact Contact { get; init; } = null!;
    public required int LocationId { get; set; }
    public Location Location { get; init; } = null!;
    public required string Email { get; set; }
    public required string RequestedBy { get; set; }
    public DateTimeOffset RequestedAtUtc { get; set; }
    public AccessState State { get; set; }
    public string? DecisionReason { get; set; }
    public string? InvitationHash { get; set; }
    public DateTimeOffset? ExpiresAtUtc { get; set; }
    public bool EmailSent { get; set; }
    public bool RenewalRequested { get; set; }
    public string? PasswordHash { get; set; }
    public string? SessionHash { get; set; }
    public DateTimeOffset? SessionEndsUtc { get; set; }
    public int Failures { get; set; }
    public DateTimeOffset? LockedUntilUtc { get; set; }
    public int Revision { get; set; }
}
