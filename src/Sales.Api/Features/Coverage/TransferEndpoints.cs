using System.Security.Claims;
using Sales.Api.Auth;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.Coverage;

/// <summary>The endpoints a Sales Manager uses to move areas from one rep to another.</summary>
internal static class TransferEndpoints
{
    /// <summary>Why someone who is no longer a rep can't keep the visits of locations that they lose.</summary>
    internal const string NotARepText = "Visits can only stay with a current rep.";

    /// <summary>What a manager has chosen so far. Agreed is only needed to transfer.</summary>
    /// <param name="Visits">What happens to the open visits. Null when nobody was asked.</param>
    private sealed record Transfer(
        string? FromRepId, string? ToRepId, PlaceKey[]? Places, AgreedTransfer? Agreed, VisitChoice? Visits);

    /// <summary>
    ///     Who areas can come from and go to, and what the chosen rep holds. Impact is null until places are chosen, or
    ///     when the rep does not hold them all any more.
    /// </summary>
    private sealed record TransferForm(
        IReadOnlyList<StaffMember> Holders,
        IReadOnlyList<StaffMember> Reps,
        StaffMember? From,
        StaffMember? To,
        IReadOnlyList<HeldArea> Areas,
        TransferImpact? Impact);

    public static void MapTransferEndpoints(this RouteGroupBuilder manager)
    {
        RouteGroupBuilder transfers = manager.MapGroup("/territories/transfers");
        transfers.MapPost("/preview", PreviewAsync);
        transfers.MapPost("/", TransferAsync);
    }

    // Reads only. It is a POST because the places can be too many for an address.
    private static async Task<IResult> PreviewAsync(
        Transfer request,
        HttpContext context,
        StaffRoleClient staff,
        TransferStore store,
        CancellationToken cancellationToken)
    {
        if (!HasKnownLevels(request.Places))
            return Results.BadRequest();
        if (await StaffAuthorization.ReadRepsAsync(context, staff) is not { } reps)
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

        IReadOnlyList<StaffMember> holders = await ReadHoldersAsync(store, reps, cancellationToken);
        StaffMember? from = Find(holders, request.FromRepId) ?? Find(reps, request.FromRepId);
        StaffMember? to = Find(reps, request.ToRepId);
        IReadOnlyList<HeldArea> areas = from is null ? [] : await store.ListAreasAsync(from.Id, cancellationToken);
        TransferImpact? impact = from is not null && to is not null && from.Id != to.Id
            ? await store.PreviewAsync(from.Id, request.Places ?? [], cancellationToken)
            : null;
        return Results.Ok(new TransferForm(holders, reps, from, to, areas, impact));
    }

    private static async Task<IResult> TransferAsync(
        Transfer request,
        HttpContext context,
        StaffRoleClient staff,
        TransferStore store,
        CancellationToken cancellationToken)
    {
        if (request is not { FromRepId: { } fromRepId, Places: { Length: > 0 } places, Agreed: { RegionIds: not null } agreed } ||
            !HasKnownLevels(places) || fromRepId == request.ToRepId)
            return Results.BadRequest();
        if (await StaffAuthorization.ReadRepsAsync(context, staff) is not { } reps)
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        if (Find(reps, request.ToRepId) is not { } to)
            return ValidationProblems.SingleField(nameof(request.ToRepId), "Choose a current rep.");
        if (request.Visits is { LeavesAny: true } && Find(reps, fromRepId) is null)
            return ValidationProblems.SingleField(nameof(request.Visits), NotARepText);

        TransferStatus status = await store.TransferAsync(
            fromRepId, to, places, agreed, context.User.FindFirstValue("sub")!, request.Visits, cancellationToken);
        return status == TransferStatus.Transferred ? Results.Ok(to) : Results.Conflict();
    }

    private static bool HasKnownLevels(PlaceKey[]? places) =>
        places is null || Array.TrueForAll(places, place => Enum.IsDefined(place.Level));

    /// <summary>Lists everyone who holds something, whether or not they are among the current reps.</summary>
    internal static async Task<IReadOnlyList<StaffMember>> ReadHoldersAsync(
        TransferStore store, IReadOnlyList<StaffMember> reps, CancellationToken cancellationToken) =>
    [
        // A current rep has an email address, which tells two with one name apart.
        .. (await store.ListHoldersAsync(cancellationToken)).Select(holder => Find(reps, holder.Id) ?? holder)
    ];

    internal static StaffMember? Find(IReadOnlyList<StaffMember> people, string? id) =>
        people.FirstOrDefault(person => string.Equals(person.Id, id, StringComparison.Ordinal));
}
