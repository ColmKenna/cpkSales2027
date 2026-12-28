using Microsoft.EntityFrameworkCore;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.Tablet;

/// <summary>
///     The endpoint that a tablet sends a rep's approval to, for a customer whose invitation to order online expired and who
///     asked for another. It can arrive long after the rep approved it, and more than once.
/// </summary>
internal static class CapturedInvitationEndpoints
{
    public static void MapCapturedInvitationEndpoints(this RouteGroupBuilder rep) =>
        rep.MapPost("/online-ordering/{contactId:int}/captured-invitations", SendAsync);

    private static async Task<IResult> SendAsync(
        int contactId,
        HttpContext context,
        OrderingDbContext db,
        TimeProvider clock,
        IOrderingMail mail,
        ILogger<CustomerAccess> logger,
        CancellationToken cancellationToken)
    {
        CustomerAccess? account = await db.CustomerAccesses.AsTracking()
            .SingleOrDefaultAsync(a => a.ContactId == contactId, cancellationToken);
        if (account is null)
            return Results.NotFound();

        // What a customer asked a rep who has the location no more is only for the one who has it now.
        if (!await CustomerAccessEndpoints.RenewalLocations(db, manager: false, context.GetStaffMember().Id)
                .ContainsAsync(account.LocationId, cancellationToken) ||
            !await CustomerAccessEndpoints.Eligible(db, account.LocationId)
                .AnyAsync(link => link.ContactId == contactId, cancellationToken))
            return Results.Ok(new SavedCapture(contactId, [CaptureChange.CannotInvite]));
        if (account is not { State: AccessState.Invited, RenewalRequested: true })
            return Results.Ok(new SavedCapture(contactId, [CaptureChange.RequestSettled]));

        // The tablet tries again after any other answer than OK. The request waits until an invitation was sent.
        return await OrderingInvitations.TrySendAsync(
                account, db, mail, clock.GetUtcNow(), logger, cancellationToken) == InvitationStatus.Sent
            ? Results.Ok(new SavedCapture(contactId, []))
            : Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
    }
}
