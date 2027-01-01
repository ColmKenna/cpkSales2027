using Sales.Tablet.Core.Day;
using Sales.Tablet.Core.Work;

namespace Sales.Tablet.Core.Invitations;

/// <summary>The accounts to order online that the signed-in rep asked for on this tablet.</summary>
public sealed class AccountRequestBook(WorkFiles<CapturedAccountRequest> files, TimeProvider timeProvider)
    : WorkBook<CapturedAccountRequest>("Account request", files, timeProvider)
{
    /// <summary>Asks for an account. Doing it again before that was sent changes nothing. Returns whether it is on the tablet.</summary>
    /// <param name="email">A valid address.</param>
    public async Task<bool> SaveAsync(RepSnapshot snapshot, SnapshotLocation location, ContactAccountDto contact, string email)
    {
        if (FindUnsent(contact.Id) is not null)
            return true;

        CapturedAccountRequest request = Begin(new CapturedAccountRequest
        {
            Id = Guid.NewGuid(),
            RepId = snapshot.RepId,
            SnapshotId = snapshot.Id,
            LocationId = location.Match.Id,
            Location = location.Match.Name,
            Place = LocationWork.PlaceOf(location),
            StartedAt = Now,
            ContactId = contact.Id,
            Name = contact.Name,
            Email = email
        });
        if (await FinishAsync(request))
            return true;

        // The form is still open, so this must not look as if it were kept.
        await DiscardAsync(request);
        return false;
    }

    internal CapturedAccountRequest? FindUnsent(int contactId) =>
        All.FirstOrDefault(request => request.ContactId == contactId && request.IsUnsent);

    /// <summary>
    ///     The contacts of a location, with what became of their accounts since the last Sync. Null in a day saved by an older
    ///     app.
    /// </summary>
    /// <param name="answers">The customers' requests as the server last gave them, which can be newer. Null for none.</param>
    internal ContactAccountDto[]? Update(SnapshotLocation location, RepSnapshot snapshot, RequestList? answers) =>
        location.Contacts?.Select(contact =>
            answers?.ReadAt > snapshot.TakenAt &&
            Array.Find(answers.Requests, request => request.ContactId == contact.Id) is { } answer
                ? contact with
                {
                    Status = answer.RenewalRequested ? "RenewalRequested" : answer.IsAwaiting ? "AwaitingApproval" : "Declined",
                    DeclineReason = answer.DecisionReason,
                    CanSetUp = answer.CanRequestAgain,
                    CanRenew = answer is { RenewalRequested: true, CanInvite: true }
                }
                : All.FirstOrDefault(request => request.ContactId == contact.Id && !request.IsUnsent && request.IsAheadOf(snapshot)) is { } sent
                    ? contact with { Status = sent.Changes.Length == 0 ? "AwaitingApproval" : contact.Status, CanSetUp = false }
                    : contact).ToArray();

    protected override DateTimeOffset SavedAtOf(CapturedAccountRequest item, DateTimeOffset now) => now;
}
