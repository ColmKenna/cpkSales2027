using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Sales.Api.Auth;

namespace Sales.Api.Features.Coverage;

/// <summary>
///     Restriction permission service registration and the endpoints a Sales Manager uses to see, grant and
///     remove reps' permissions. The identity server says who the current reps are.
/// </summary>
internal static class RestrictionPermissionEndpoints
{
    private sealed record RepPermissions(string Id, string Name, string? Email, IEnumerable<string> ActiveGroups);

    private sealed record RepPermissionDetails(string Id, string Name, IReadOnlyList<GroupPermission> Groups);

    /// <summary>The names of the rep and the group that a permission was granted or removed for.</summary>
    private sealed record PermissionChange(string Rep, string Group);

    public static IServiceCollection AddRestrictionPermissionFeature(this IServiceCollection services)
    {
        services.TryAddScoped<RepStore>();
        services.AddScoped<RestrictionPermissionStore>();
        return services;
    }

    public static void MapRestrictionPermissionEndpoints(this RouteGroupBuilder manager)
    {
        RouteGroupBuilder permissions = manager.MapGroup("/restriction-permissions");
        permissions.MapGet("/", ListAsync);
        permissions.MapGet("/{repId}", FindAsync);
        permissions.MapPut("/{repId}/{groupId:int}", GrantAsync);
        permissions.MapDelete("/{repId}/{groupId:int}", RemoveAsync);
    }

    private static async Task<IResult> ListAsync(
        HttpContext context, StaffRoleClient client, RestrictionPermissionStore store, CancellationToken cancellationToken)
    {
        if (await StaffAuthorization.ReadRepsAsync(context, client) is not { } reps)
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

        ILookup<string, string> active = await store.ListActiveAsync(cancellationToken);
        return Results.Ok(reps.Select(rep => new RepPermissions(rep.Id, rep.Name, rep.Email, active[rep.Id])));
    }

    private static Task<IResult> FindAsync(
        string repId,
        HttpContext context,
        StaffRoleClient client,
        RestrictionPermissionStore store,
        CancellationToken cancellationToken) =>
        ForRepAsync(repId, context, client, async rep =>
            Results.Ok(new RepPermissionDetails(
                rep.Id, rep.Name, await store.ListForRepAsync(rep.Id, cancellationToken))));

    private static Task<IResult> GrantAsync(
        string repId,
        int groupId,
        HttpContext context,
        StaffRoleClient client,
        RepStore reps,
        RestrictionPermissionStore store,
        CancellationToken cancellationToken) =>
        ForRepAsync(repId, context, client, async rep =>
        {
            await reps.SaveAsync(rep, cancellationToken);
            GrantPermissionResult result = await store.GrantAsync(rep.Id, groupId, cancellationToken);
            return result.Status switch
            {
                GrantPermissionStatus.GroupNotFound => Results.NotFound(),
                GrantPermissionStatus.GroupArchived => Results.Conflict(),
                GrantPermissionStatus.Granted => Results.Ok(new PermissionChange(rep.Name, result.GroupName!)),
                _ => throw new UnreachableException($"Unexpected {nameof(GrantPermissionStatus)}: {result.Status}.")
            };
        });

    private static Task<IResult> RemoveAsync(
        string repId,
        int groupId,
        HttpContext context,
        StaffRoleClient client,
        RestrictionPermissionStore store,
        CancellationToken cancellationToken) =>
        ForRepAsync(repId, context, client, async rep =>
            await store.RemoveAsync(rep.Id, groupId, cancellationToken) is { } group
                ? Results.Ok(new PermissionChange(rep.Name, group))
                : Results.NotFound());

    /// <summary>Answers for a current rep, or says that there is none with the id.</summary>
    private static async Task<IResult> ForRepAsync(
        string repId, HttpContext context, StaffRoleClient client, Func<StaffMember, Task<IResult>> answerAsync)
    {
        if (await StaffAuthorization.ReadRepsAsync(context, client) is not { } reps)
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

        return reps.SingleOrDefault(rep => string.Equals(rep.Id, repId, StringComparison.Ordinal)) is { } rep
            ? await answerAsync(rep)
            : Results.NotFound();
    }
}
