using System.Security.Claims;
using IdentityServerProject.Configuration;
using IdentityServerProject.Data;
using Microsoft.EntityFrameworkCore;

namespace IdentityServerProject.Security;

internal static class RoleMembers
{
    /// <summary>
    ///     Lists the accounts in a role that can sign in, for callers whose own current role allows it. A role
    ///     that does not exist is refused like any other, so the answer does not reveal which roles there are.
    /// </summary>
    public static async Task<IResult> ReadAsync(
        string? role,
        HttpContext context,
        ApplicationDbContext db,
        IConfiguration configuration,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        context.Response.Headers.CacheControl = "no-store";
        string? subject = context.User.FindFirstValue("sub");
        if (string.IsNullOrWhiteSpace(subject))
            return Results.Unauthorized();

        RoleDirectoryOptions[] directories =
            configuration.GetSection(RoleDirectoryOptions.SectionName).Get<RoleDirectoryOptions[]>() ?? [];
        string[] readers = directories
            .Where(directory => directory.Role.Length > 0 && directory.Role == role)
            .Select(directory => directory.ReadableBy)
            .ToArray();
        if (readers.Length == 0)
            return Results.StatusCode(StatusCodes.Status403Forbidden);

        // The caller's stored roles decide. The token's role claims can predate an administrator's changes.
        DateTimeOffset now = clock.GetUtcNow();
        var held = await MembersOf(db, readers).Where(user => user.Id == subject)
            .Select(user => new { user.LockoutEnd })
            .ToListAsync(cancellationToken);
        if (!held.Any(user => CanSignIn(user.LockoutEnd, now)))
            return Results.StatusCode(StatusCodes.Status403Forbidden);

        // Read in full, not in pages: the caller chooses one of these people by name.
        var members = await MembersOf(db, [role!])
            .OrderBy(user => user.NormalizedFullName ?? user.NormalizedEmail)
            .ThenBy(user => user.Id)
            .Select(user => new { user.Id, user.FullName, user.Email, user.LockoutEnd })
            .ToListAsync(cancellationToken);
        return Results.Ok(members
            .Where(user => CanSignIn(user.LockoutEnd, now))
            .Select(user => new { sub = user.Id, name = user.FullName, email = user.Email }));
    }

    private static IQueryable<ApplicationUser> MembersOf(ApplicationDbContext db, string[] roles) =>
        db.Users.AsNoTracking().Where(user => user.EmailConfirmed && (
            from membership in db.UserRoles
            join role in db.Roles on membership.RoleId equals role.Id
            where membership.UserId == user.Id && roles.Contains(role.Name)
            select role.Id).Any());

    private static bool CanSignIn(DateTimeOffset? lockoutEnd, DateTimeOffset now) => !(lockoutEnd > now);
}
