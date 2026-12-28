using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Sales.Api.Auth;
using Sales.Api.Data;

namespace Sales.Api.Features.Directory;

/// <summary>A Sales Manager approves or declines the online ordering accounts that reps request.</summary>
internal static class CustomerAccessDecisions
{
    /// <param name="Revision">What the manager saw, so that a request that was changed since isn't decided unseen.</param>
    private sealed record Approval(int Revision);

    private sealed record Decline(int Revision, string? Reason);

    /// <summary>
    ///     A rep's requests that wait for a manager. One that was approved stays among them until its invitation was
    ///     sent, so that a manager can send it again after a failure, or decline it because the address is wrong.
    /// </summary>
    internal static Expression<Func<CustomerAccess, bool>> Awaiting(OrderingDbContext db) =>
        a => a.State == AccessState.Pending ||
            a.State == AccessState.Invited && !a.EmailSent && !a.RenewalRequested && db.Reps.Any(r => r.Id == a.RequestedBy);

    public static void MapCustomerAccessDecisions(this RouteGroupBuilder manager)
    {
        RouteGroupBuilder request = manager.MapGroup("/online-ordering/{contactId:int}");
        request.MapPost("/approval", ApproveAsync);
        request.MapPost("/decline", DeclineAsync);
    }

    private static async Task<IResult> ApproveAsync(int contactId, Approval input, OrderingDbContext db,
        IOrderingMail mail, TimeProvider clock, ILogger<CustomerAccess> logger, CancellationToken token)
    {
        CustomerAccess? account = await FindAsync(db, contactId, input.Revision, token);
        if (account == null ||
            !await CustomerAccessEndpoints.Eligible(db, account.LocationId).AnyAsync(l => l.ContactId == contactId, token))
            return Results.Conflict();

        return await OrderingInvitations.SendAsync(account, db, mail, clock.GetUtcNow(), logger, token);
    }

    private static async Task<IResult> DeclineAsync(int contactId, Decline input, OrderingDbContext db,
        CancellationToken token)
    {
        if (input.Reason?.Trim() is not { Length: > 0 and <= CallLimits.MaxRejectionReasonLength } reason)
            return ValidationProblems.SingleField(
                nameof(Decline.Reason), $"Enter a reason of up to {CallLimits.MaxRejectionReasonLength} characters.");
        if (await FindAsync(db, contactId, input.Revision, token) is not { } account)
            return Results.Conflict();

        account.State = AccessState.Declined;
        account.DecisionReason = reason;
        account.InvitationHash = null;
        account.ExpiresAtUtc = null;
        account.Revision++;
        try { await db.SaveChangesAsync(token); }
        catch (DbUpdateConcurrencyException) { return Results.Conflict(); }
        return Results.Ok(new { account.ContactId });
    }

    private static Task<CustomerAccess?> FindAsync(
        OrderingDbContext db, int contactId, int revision, CancellationToken token) =>
        db.CustomerAccesses.Where(Awaiting(db)).SingleOrDefaultAsync(a => a.ContactId == contactId &&
            a.Revision == revision && a.Contact.IsActive && !a.Location.Customer.IsProspect, token);
}
