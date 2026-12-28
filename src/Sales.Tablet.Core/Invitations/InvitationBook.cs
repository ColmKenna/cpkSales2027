using Sales.Tablet.Core.Day;
using Sales.Tablet.Core.Work;

namespace Sales.Tablet.Core.Invitations;

/// <summary>The invitations that the signed-in rep approved on this tablet.</summary>
public sealed class InvitationBook(WorkFiles<CapturedInvitation> files, TimeProvider timeProvider)
    : WorkBook<CapturedInvitation>("Invitation", files, timeProvider)
{
    /// <summary>Approves another invitation. Doing it again before that was sent changes nothing.</summary>
    public async Task ApproveAsync(RepSnapshot snapshot, CustomerRequest request)
    {
        if (FindUnsent(request.ContactId) is not null)
            return;

        CapturedInvitation approved = Begin(new CapturedInvitation
        {
            Id = Guid.NewGuid(),
            RepId = snapshot.RepId,
            SnapshotId = snapshot.Id,
            LocationId = request.LocationId,
            Location = request.Location,
            Place = snapshot.FindLocation(request.LocationId) is { } location ? LocationWork.PlaceOf(location) : "",
            StartedAt = Now,
            ContactId = request.ContactId,
            Name = request.Name
        });

        // There is no page to save it again from, so it must not look as if it were kept.
        if (!await FinishAsync(approved))
            await DiscardAsync(approved);
    }

    internal CapturedInvitation? FindUnsent(int contactId) =>
        All.FirstOrDefault(invitation => invitation.ContactId == contactId && invitation.IsUnsent);

    protected override DateTimeOffset SavedAtOf(CapturedInvitation item, DateTimeOffset now) => now;
}
