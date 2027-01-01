using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.Tablet;

/// <summary>
///     The endpoint that a tablet sends a rep's request to set up online ordering for a contact to. It can arrive long after
///     the rep made it, and more than once.
/// </summary>
internal static class CapturedAccountRequestEndpoints
{
    private sealed record SendAccountRequest(OfflineCapture? Captured, int ContactId, string? Email);

    public static void MapCapturedAccountRequestEndpoints(this RouteGroupBuilder rep) =>
        rep.MapPost("/locations/{locationId:int}/captured-account-requests", SaveAsync);

    private static async Task<IResult> SaveAsync(
        int locationId,
        SendAccountRequest request,
        ClaimsPrincipal user,
        OrderingDbContext db,
        CoverageStore coverage,
        IOrderingMail mail,
        TimeProvider clock,
        ILogger<CustomerAccess> logger,
        CancellationToken cancellationToken)
    {
        string repId = user.FindFirstValue("sub")!;
        string email = request.Email?.Trim() ?? "";
        if (!EmailRules.IsValid(email))
            return ValidationProblems.SingleField(nameof(request.Email), "Enter one valid email address.");
        if (request.Captured is not { } captured || await db.FindCapturedAtAsync(
                repId, captured, locationId, clock.GetUtcNow(), cancellationToken) is not { } capturedAt)
            return ValidationProblems.SingleField(
                nameof(request.Captured), "Name a snapshot of yours that has the location, and when the account was requested.");

        if (!await CustomerAccessEndpoints.Eligible(db, locationId)
                .AnyAsync(link => link.ContactId == request.ContactId, cancellationToken))
            return Results.Ok(new SavedCapture(request.ContactId, [CaptureChange.CannotInvite]));

        // The rep's request of then or a later one has arrived, and a manager may have answered it since. Only one that
        // managers were not told about by email yet goes on.
        bool hasArrived = await db.CustomerAccesses.AnyAsync(
            account => account.ContactId == request.ContactId && account.RequestedBy == repId &&
                account.RequestedAtUtc >= capturedAt && (account.EmailSent || account.State != AccessState.Pending),
            cancellationToken);
        AccountSetupStatus status = hasArrived
            ? AccountSetupStatus.Done
            : await db.SetUpAccountAsync(
                request.ContactId, locationId, repId, isManager: false, email, clock.GetUtcNow(), mail, logger, cancellationToken);
        return status switch
        {
            // A manager decides, so it makes no difference that someone else has the location now.
            AccountSetupStatus.Done => Results.Ok(new SavedCapture(
                request.ContactId,
                await coverage.IsAssignedAsync(locationId, repId, cancellationToken) ? [] : [CaptureChange.LocationReassigned])),
            AccountSetupStatus.Exists => Results.Ok(new SavedCapture(request.ContactId, [CaptureChange.RequestSettled])),

            // The tablet tries again after any other answer than OK.
            _ => Results.StatusCode(StatusCodes.Status503ServiceUnavailable)
        };
    }
}
