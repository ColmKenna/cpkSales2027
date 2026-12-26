using System.Security.Claims;
using IdentityServerProject.Data;
using Microsoft.EntityFrameworkCore;

namespace IdentityServerProject.Security;

internal static class CurrentRoles
{
    // The access token identifies the caller. Its role claims can predate an administrator's changes.
    public static async Task<IResult> ReadAsync(
        HttpContext context,
        ApplicationDbContext db,
        ICurrentRolesCache cache,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        context.Response.Headers.CacheControl = "no-store";
        string? subject = context.User.FindFirstValue("sub");
        if (string.IsNullOrWhiteSpace(subject))
            return Results.Unauthorized();

        CurrentRolesSnapshot? account = await cache.GetOrFetchAsync(
            subject,
            async ct =>
            {
                var row = await db.Users.AsNoTracking()
                    .Where(user => user.Id == subject)
                    .Select(user => new
                    {
                        user.Id,
                        user.FullName,
                        user.Email,
                        user.EmailConfirmed,
                        user.LockoutEnd,
                        Roles = (from membership in db.UserRoles
                                 join role in db.Roles on membership.RoleId equals role.Id
                                 where membership.UserId == user.Id
                                 select role.Name).ToArray()
                    })
                    .SingleOrDefaultAsync(ct);

                return row is null
                    ? null
                    : new CurrentRolesSnapshot(
                        row.Id,
                        row.FullName,
                        row.Email,
                        row.EmailConfirmed,
                        row.LockoutEnd,
                        Array.AsReadOnly(row.Roles));
            },
            cancellationToken);

        if (account is null || account.Id != subject || !account.EmailConfirmed || account.LockoutEnd > clock.GetUtcNow())
            return Results.StatusCode(StatusCodes.Status403Forbidden);

        return Results.Ok(new { sub = account.Id, name = account.FullName, email = account.Email, account.Roles });
    }
}
