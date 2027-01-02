using System.Security.Cryptography;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Directory;

namespace Sales.Api.Features.SelfService;

internal static class CustomerAuthentication
{
    internal sealed record Credentials(int ContactId, string? Code, string? Password);
    internal static bool ValidPassword(string? password) =>
        password is { Length: >= 12 and <= 128 } && !string.IsNullOrWhiteSpace(password);

    public static void MapCustomerAuthentication(this WebApplication app)
    {
        var group = app.MapGroup("/api/v1/customer").AllowAnonymous();
        group.MapPost("/invitation/{action}", InvitationAsync).RequireRateLimiting("customer-login");
        group.MapPost("/sign-in", LoginAsync).RequireRateLimiting("customer-login");
        group.MapGet("/account", BuyerLocations.ReadAsync);
        group.MapGet("/locations/{locationId:int}/products", BuyerCatalogue.ReadAsync);
        group.MapBuyerOrders();
        group.MapBuyerBranchOrders();
        group.MapBuyerPlacedOrders();
        group.MapBuyerOrderHistory();
        group.MapBuyerRepeatOrders();
        group.MapPost("/sign-out", async (HttpContext http, OrderingDbContext db, TimeProvider clock, CancellationToken token) =>
        {
            if (await CurrentAsync(http, db, clock, token) is { } account)
            {
                account.SessionHash = null;
                account.SessionEndsUtc = null;
                await SaveAsync(db, account, token);
            }
            return Results.Ok(new { signedOut = true });
        });
    }

    private static IQueryable<CustomerAccess> Enabled(OrderingDbContext db) =>
        db.CustomerAccesses.Include(a => a.Contact).Where(a => a.Contact.IsActive && !a.Location.Customer.IsProspect);

    internal static async Task<CustomerAccess?> CurrentAsync(HttpContext http, OrderingDbContext db,
        TimeProvider clock, CancellationToken token)
    {
        if (http.Request.Headers["X-Customer-Session"].ToString() is not { Length: 64 } secret)
            return null;
        var hash = OrderingInvitations.Hash(secret);
        var now = clock.GetUtcNow();
        return await Enabled(db).SingleOrDefaultAsync(a => a.State == AccessState.Active &&
            a.SessionHash == hash && a.SessionEndsUtc > now, token);
    }

    private static async Task<IResult> InvitationAsync(string action, Credentials input, OrderingDbContext db,
        TimeProvider clock, CancellationToken token)
    {
        if (input.Code is not { Length: 64 })
            return Results.NotFound();
        var account = await Enabled(db).SingleOrDefaultAsync(a => a.ContactId == input.ContactId &&
            a.State == AccessState.Invited && a.EmailSent && a.ExpiresAtUtc != null, token);
        if (account == null || account.InvitationHash != OrderingInvitations.Hash(input.Code))
            return Results.NotFound();

        var now = clock.GetUtcNow();
        bool expired = account.ExpiresAtUtc <= now;
        if (action == "check")
            return Results.Ok(new { expired, account.RenewalRequested });
        if (action == "renew" && expired)
        {
            if (!account.RenewalRequested)
            {
                account.RenewalRequested = true;
                account.RequestedAtUtc = now;
                if (!await SaveAsync(db, account, token) && !await db.CustomerAccesses.AsNoTracking()
                    .AnyAsync(a => a.ContactId == input.ContactId && a.RenewalRequested, token))
                    return Results.Conflict();
            }
            return Results.Ok(new { expired, renewalRequested = true });
        }
        if (action == "accept" && (expired || !ValidPassword(input.Password)))
            return Results.BadRequest(new { expired, account.RenewalRequested });
        if (action != "accept")
            return Results.BadRequest();

        account.PasswordHash = new PasswordHasher<CustomerAccess>().HashPassword(account, input.Password!);
        account.State = AccessState.Active;
        account.InvitationHash = null;
        account.ExpiresAtUtc = null;
        return await SignInAsync(account, db, now, token);
    }

    private static async Task<IResult> LoginAsync(Credentials input, OrderingDbContext db, TimeProvider clock,
        CancellationToken token)
    {
        if (!ValidPassword(input.Password))
            return Results.Unauthorized();
        var now = clock.GetUtcNow();
        var account = await Enabled(db).SingleOrDefaultAsync(a => a.ContactId == input.ContactId &&
            a.State == AccessState.Active, token);
        if (account?.PasswordHash == null || account.LockedUntilUtc > now)
            return Results.Unauthorized();
        var hasher = new PasswordHasher<CustomerAccess>();
        var verification = hasher.VerifyHashedPassword(account, account.PasswordHash, input.Password!);
        if (verification == PasswordVerificationResult.Failed)
        {
            if (++account.Failures >= 5)
            {
                account.LockedUntilUtc = now.AddMinutes(15);
                account.Failures = 0;
            }
            await SaveAsync(db, account, token);
            return Results.Unauthorized();
        }
        if (verification == PasswordVerificationResult.SuccessRehashNeeded)
            account.PasswordHash = hasher.HashPassword(account, input.Password!);
        return await SignInAsync(account, db, now, token);
    }

    private static async Task<IResult> SignInAsync(CustomerAccess account, OrderingDbContext db,
        DateTimeOffset now, CancellationToken token)
    {
        string secret = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        account.SessionHash = OrderingInvitations.Hash(secret);
        account.SessionEndsUtc = now.AddHours(12);
        account.Failures = 0;
        account.LockedUntilUtc = null;
        return await SaveAsync(db, account, token) ? Results.Ok(new { secret }) : Results.Conflict();
    }

    private static async Task<bool> SaveAsync(OrderingDbContext db, CustomerAccess account, CancellationToken token)
    {
        account.Revision++;
        try { await db.SaveChangesAsync(token); }
        catch (DbUpdateConcurrencyException) { return false; }
        return true;
    }
}
