using Microsoft.EntityFrameworkCore;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.Directory;

internal static class CustomerAccessEndpoints
{
    internal sealed record Setup(int ContactId, string? Email);

    public static void MapCustomerAccess(this RouteGroupBuilder group, bool manager)
    {
        const string path = "/locations/{locationId:int}/online-ordering";
        group.MapGet(path, async (int locationId, HttpContext context, OrderingDbContext db,
            CoverageStore coverage, CancellationToken token) =>
        {
            if (!manager && !await coverage.IsAssignedAsync(locationId, context.GetStaffMember().Id, token))
                return Results.NotFound();
            var contacts = await Eligible(db, locationId)
                .OrderBy(link => link.Contact.Name)
                .Select(link => new
                {
                    Id = link.ContactId, link.Contact.Name,
                    Unavailable = db.CustomerAccesses.Any(a => a.ContactId == link.ContactId &&
                        a.State != AccessState.Declined && a.EmailSent)
                }).ToListAsync(token);
            return Results.Ok(contacts);
        });

        group.MapPost(path, async (int locationId, Setup input, HttpContext context, OrderingDbContext db,
            CoverageStore coverage, IOrderingMail mail, TimeProvider clock, ILogger<CustomerAccess> logger,
            CancellationToken token) =>
        {
            string actor = context.GetStaffMember().Id;
            string email = input.Email?.Trim() ?? "";
            if (!EmailRules.IsValid(email))
                return ValidationProblems.SingleField("Email", "Enter one valid email address.");
            if ((!manager && !await coverage.IsAssignedAsync(locationId, actor, token)) ||
                !await Eligible(db, locationId).AnyAsync(l => l.ContactId == input.ContactId, token))
                return Results.NotFound();

            return await db.SetUpAccountAsync(
                    input.ContactId, locationId, actor, manager, email, clock.GetUtcNow(), mail, logger, token) switch
                {
                    AccountSetupStatus.Done => Results.Ok(new { input.ContactId }),
                    AccountSetupStatus.MailFailed => Results.StatusCode(StatusCodes.Status503ServiceUnavailable),
                    _ => Results.Conflict()
                };
        });

        group.MapGet("/online-ordering", async (HttpContext context, OrderingDbContext db, CoverageStore coverage,
            CancellationToken token) =>
        {
            string actor = context.GetStaffMember().Id;
            var assigned = RenewalLocations(db, manager, actor);
            var requests = db.CustomerAccesses.AsNoTracking()
                .Where(a => !a.Location.Customer.IsProspect && a.Contact.IsActive);
            var awaiting = db.CustomerAccesses.Where(CustomerAccessDecisions.Awaiting(db));
            var eligible = db.LocationContacts.Where(l => l.Location.PermanentClosures.All(c => c.ReopenedAtUtc != null));
            var workplaces = coverage.AssignedTo(actor);
            // Every manager sees what waits for any of them, and a rep sees their own requests.
            var rows = await requests.Where(a =>
                    a.RenewalRequested && assigned.Contains(a.LocationId) ||
                    (manager || a.RequestedBy == actor) && awaiting.Any(w => w.ContactId == a.ContactId) ||
                    !manager && a.RequestedBy == actor && a.State == AccessState.Declined)
                .Select(a => new
                {
                    a.ContactId, a.Contact.Name, a.LocationId, Location = a.Location.Name,
                    Email = manager ? a.Email : null, a.DecisionReason, a.RenewalRequested, a.RequestedAtUtc,
                    RequestedBy = db.Reps.Where(r => r.Id == a.RequestedBy).Select(r => r.Name).FirstOrDefault(),
                    IsUnsent = a.State == AccessState.Invited && !a.EmailSent,
                    CanInvite = eligible.Any(l => l.LocationId == a.LocationId && l.ContactId == a.ContactId),
                    IsWorkplace = workplaces.Any(l => l.Id == a.LocationId),
                    a.Revision
                }).ToListAsync(token);
            // A manager works through the queue from the request that waits longest. A rep looks for the latest answer.
            var ordered = manager ? rows.OrderBy(a => a.RequestedAtUtc) : rows.OrderByDescending(a => a.RequestedAtUtc);
            return Results.Ok(ordered.Select(a => new
            {
                a.ContactId, a.Name, a.LocationId, a.Location, a.Email, a.DecisionReason, a.RenewalRequested,
                RequestedAt = BusinessCalendar.ToLocal(a.RequestedAtUtc), a.RequestedBy, a.IsUnsent, a.CanInvite,
                CanRequestAgain = a.DecisionReason != null && a.CanInvite && a.IsWorkplace, a.Revision
            }));
        });

        group.MapPost("/online-ordering/{contactId:int}/renew", async (int contactId, HttpContext context,
            OrderingDbContext db, TimeProvider clock, IOrderingMail mail, ILogger<CustomerAccess> logger,
            CancellationToken token) =>
        {
            var assigned = RenewalLocations(db, manager, context.GetStaffMember().Id);
            // OwnersNow is read-only. Track the outer row so the replacement consumes this request.
            var account = await db.CustomerAccesses.Where(a => a.ContactId == contactId &&
                a.State == AccessState.Invited && a.RenewalRequested && assigned.Contains(a.LocationId))
                .AsTracking().SingleOrDefaultAsync(token);
            if (account == null || !await Eligible(db, account.LocationId).AnyAsync(l => l.ContactId == contactId, token))
                return Results.NotFound();

            return await OrderingInvitations.SendAsync(account, db, mail, clock.GetUtcNow(), logger, token);
        });
    }

    internal static IQueryable<int> RenewalLocations(OrderingDbContext db, bool manager, string actor) =>
        db.OwnersNow().Where(owner => manager ? owner.RepId == null : owner.RepId == actor)
            .Select(owner => owner.Location.Id);

    internal static IQueryable<LocationContact> Eligible(OrderingDbContext db, int locationId) =>
        Eligible(db).Where(l => l.LocationId == locationId);

    /// <summary>The contacts who can order online, each with every location where they can.</summary>
    internal static IQueryable<LocationContact> Eligible(OrderingDbContext db) =>
        db.LocationContacts.AsNoTracking().Where(l =>
            l.Contact.IsActive && !l.Location.Customer.IsProspect &&
            l.Location.PermanentClosures.All(c => c.ReopenedAtUtc != null));
}
