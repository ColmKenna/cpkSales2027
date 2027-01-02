using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.Directory;

/// <summary>How far a contact is with ordering online.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ContactAccountStatus>))]
internal enum ContactAccountStatus
{
    /// <summary>Nobody has asked for an account.</summary>
    None,

    /// <summary>A rep asked for it, and a manager has still to approve it or to get the invitation sent.</summary>
    AwaitingApproval,

    /// <summary>A manager set it up directly, but the invitation could not be sent.</summary>
    NotSent,

    Declined,

    /// <summary>The invitation was sent and still works.</summary>
    Invited,

    /// <summary>The invitation no longer works, and the contact has not asked for a new one.</summary>
    Expired,

    /// <summary>The invitation no longer works, and the contact asked for a new one.</summary>
    RenewalRequested,

    Active,

    /// <summary>There is an account or an invitation, but it does not work while the contact is inactive.</summary>
    Suspended
}

/// <param name="DeclineReason">Why a manager declined the account, or null when none did.</param>
/// <param name="ExpiresOn">The last day of an invitation that was sent, for the reps, or null when there is none.</param>
/// <param name="CanSetUp">Whether the reader can ask for the account now, for the first time or again.</param>
/// <param name="CanRenew">Whether the reader is the one who sends the new invitation that the contact asked for.</param>
internal sealed record ContactAccount(
    int Id,
    string Name,
    ContactAccountStatus Status,
    string? DeclineReason,
    DateOnly? ExpiresOn,
    bool CanSetUp,
    bool CanRenew);

/// <summary>Reads what a rep who works at a location sees of its contacts' online ordering accounts.</summary>
internal static class ContactAccounts
{
    /// <summary>Lists the contacts of one location. See <see cref="ReadContactAccountsByLocationAsync" />.</summary>
    public static async Task<IReadOnlyList<ContactAccount>> ReadContactAccountsAsync(
        this OrderingDbContext db, int locationId, string repId, DateTimeOffset now, CancellationToken cancellationToken) =>
        [.. (await db.ReadContactAccountsByLocationAsync([locationId], repId, now, cancellationToken))[locationId]];

    /// <summary>
    ///     Lists each location's active contacts by name, and the inactive ones whose account is suspended. A prospect has
    ///     none, because it can't order online yet. An account covers every location of the contact, so it can have been
    ///     requested at another one.
    /// </summary>
    public static async Task<ILookup<int, ContactAccount>> ReadContactAccountsByLocationAsync(
        this OrderingDbContext db, int[] locationIds, string repId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        IQueryable<int> renewable = CustomerAccessEndpoints.RenewalLocations(db, manager: false, repId);
        IQueryable<LocationContact> eligible = CustomerAccessEndpoints.Eligible(db);
        var rows = await (
                from link in db.LocationContacts.AsNoTracking()
                where locationIds.Contains(link.LocationId) && !link.Location.Customer.IsProspect
                join access in db.CustomerAccesses.AsNoTracking() on link.ContactId equals access.ContactId into accesses
                from access in accesses.DefaultIfEmpty()
                orderby link.Contact.Name, link.ContactId
                select new
                {
                    link.LocationId,
                    link.ContactId,
                    link.Contact.Name,
                    link.Contact.IsActive,
                    CanOrder = eligible.Any(e => e.ContactId == link.ContactId && e.LocationId == link.LocationId),
                    State = (AccessState?)access!.State,
                    access.DecisionReason,
                    access.ExpiresAtUtc,
                    EmailSent = (bool?)access.EmailSent,
                    RenewalRequested = (bool?)access.RenewalRequested,
                    IsRepsRequest = db.Reps.Any(rep => rep.Id == access.RequestedBy),
                    CanRenew = db.LocationContacts.Any(l => l.ContactId == access.ContactId && l.LocationId == access.LocationId &&
                            l.Location.PermanentClosures.All(c => c.ReopenedAtUtc != null)) &&
                        renewable.Contains(access.LocationId)
                })
            .ToListAsync(cancellationToken);

        return (
            from row in rows
            let status = row.State switch
            {
                null => ContactAccountStatus.None,
                AccessState.Declined => ContactAccountStatus.Declined,
                AccessState.Pending => ContactAccountStatus.AwaitingApproval,
                _ when !row.IsActive => ContactAccountStatus.Suspended,
                AccessState.Active => ContactAccountStatus.Active,
                // Sending a new invitation can fail, and the contact is still waiting for it then.
                _ when row.RenewalRequested == true => ContactAccountStatus.RenewalRequested,
                _ when row.EmailSent != true => row.IsRepsRequest
                    ? ContactAccountStatus.AwaitingApproval
                    : ContactAccountStatus.NotSent,
                _ => row.ExpiresAtUtc > now ? ContactAccountStatus.Invited : ContactAccountStatus.Expired
            }
            where row.IsActive || status == ContactAccountStatus.Suspended
            select (row.LocationId, Account: new ContactAccount(
                row.ContactId,
                row.Name,
                status,
                status == ContactAccountStatus.Declined ? row.DecisionReason : null,
                status is (ContactAccountStatus.Invited or ContactAccountStatus.Expired) && row.ExpiresAtUtc is { } expires
                    ? BusinessCalendar.DayOf(expires)
                    : null,
                row.CanOrder && status is (ContactAccountStatus.None or ContactAccountStatus.Declined),
                status == ContactAccountStatus.RenewalRequested && row.CanRenew)))
            .ToLookup(row => row.LocationId, row => row.Account);
    }
}
