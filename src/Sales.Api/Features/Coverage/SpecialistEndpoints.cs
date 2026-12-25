using System.Security.Claims;
using Sales.Api.Auth;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.Coverage;

/// <summary>The endpoints a Sales Manager uses to attach reps to locations as specialists.</summary>
internal static class SpecialistEndpoints
{
    /// <summary>A group as entered. Every part is optional, but one is needed. Area is a region or a county.</summary>
    private sealed record EnteredGroup(string? Customer, EnteredArea? Area, string? Town, int? BrandId, int[]? ProfileIds);

    private sealed record EnteredArea(CoverageLevel Level, int Id);

    private sealed record EnteredScope(string? RepId, EnteredGroup?[]? Groups);

    /// <summary>Preview is null until a current rep is chosen and the groups have no problems.</summary>
    private sealed record SpecialistForm(
        IReadOnlyList<StaffMember> Reps,
        ScopeChoices Choices,
        StaffMember? Rep,
        IReadOnlyList<ScopeProblem> Problems,
        ScopePreview? Preview);

    private sealed record SavedSpecialist(int Id);

    public static void MapSpecialistEndpoints(this RouteGroupBuilder manager)
    {
        RouteGroupBuilder specialists = manager.MapGroup("/territories/specialists");
        specialists.MapGet("/", ListAsync);
        specialists.MapGet("/{id:int}", FindAsync);
        specialists.MapPost("/preview", PreviewAsync);
        specialists.MapPost("/", AssignAsync);
        specialists.MapDelete("/{id:int}", EndAsync);
    }

    private static async Task<IResult> ListAsync(SpecialistStore store, CancellationToken cancellationToken) =>
        Results.Ok((await store.ListAsync(cancellationToken)).Select(ToLocal));

    private static async Task<IResult> FindAsync(int id, SpecialistStore store, CancellationToken cancellationToken) =>
        await store.FindAsync(id, cancellationToken) is { } details
            ? Results.Ok(details with { Assignment = ToLocal(details.Assignment) })
            : Results.NotFound();

    private static async Task<IResult> PreviewAsync(
        EnteredScope request,
        HttpContext context,
        StaffRoleClient staff,
        SpecialistStore store,
        CancellationToken cancellationToken)
    {
        if (Read(request) is not { } entries)
            return Results.BadRequest();
        if (await StaffAuthorization.ReadRepsAsync(context, staff) is not { } reps)
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

        StaffMember? rep = TransferEndpoints.Find(reps, request.RepId);
        ScopeChoices choices = await store.ReadChoicesAsync(cancellationToken);
        (IReadOnlyList<ScopeGroup> groups, IReadOnlyList<ScopeProblem> problems) =
            await store.ResolveAsync(entries, cancellationToken);
        return Results.Ok(new SpecialistForm(
            reps,
            choices,
            rep,
            problems,
            rep is null || problems.Count > 0 || groups.Count == 0
                ? null
                : await store.PreviewAsync(rep.Id, groups, cancellationToken)));
    }

    /// <summary>Saves the assignment. It is a conflict when the preview would now show a problem instead.</summary>
    private static async Task<IResult> AssignAsync(
        EnteredScope request,
        HttpContext context,
        StaffRoleClient staff,
        SpecialistStore store,
        CancellationToken cancellationToken)
    {
        if (Read(request) is not { Count: > 0 } entries)
            return Results.BadRequest();
        if (await StaffAuthorization.ReadRepsAsync(context, staff) is not { } reps)
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        if (TransferEndpoints.Find(reps, request.RepId) is not { } rep)
            return Results.Conflict();

        (IReadOnlyList<ScopeGroup> groups, IReadOnlyList<ScopeProblem> problems) =
            await store.ResolveAsync(entries, cancellationToken);
        return problems.Count > 0
            ? Results.Conflict()
            : Results.Ok(new SavedSpecialist(await store.AssignAsync(
                rep, groups, context.User.FindFirstValue("sub")!, cancellationToken)));
    }

    private static async Task<IResult> EndAsync(
        int id, ClaimsPrincipal user, SpecialistStore store, CancellationToken cancellationToken) =>
        await store.EndAsync(id, user.FindFirstValue("sub")!, cancellationToken) is { } ended
            ? Results.Ok(ToLocal(ended))
            : Results.NotFound();

    /// <summary>Returns null when no form could have sent this.</summary>
    private static List<ScopeGroupEntry>? Read(EnteredScope request)
    {
        if (request.Groups is not { Length: <= SpecialistLimits.MaxGroups } groups)
            return null;

        List<ScopeGroupEntry> entries = [];
        foreach (EnteredGroup? group in groups)
        {
            if (group is null || group.Customer?.Length > CustomerDirectory.MaxNameLength ||
                group.Town?.Length > GeographyLevel.MaxNameLength)
                return null;
            entries.Add(new ScopeGroupEntry(
                group.Customer,
                group.Area is { } area ? new PlaceKey(area.Level, area.Id) : null,
                group.Town,
                group.BrandId,
                group.ProfileIds ?? []));
        }

        return entries;
    }

    // Managers read the times as they were in Ireland.
    internal static SpecialistSummary ToLocal(SpecialistSummary assignment) => assignment with
    {
        At = BusinessCalendar.ToLocal(assignment.At),
        EndedAt = assignment.EndedAt is { } ended ? BusinessCalendar.ToLocal(ended) : null
    };
}
