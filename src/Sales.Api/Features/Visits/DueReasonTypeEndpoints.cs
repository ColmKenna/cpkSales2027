using System.Diagnostics;
namespace Sales.Api.Features.Visits;

/// <summary>The endpoints a Sales Manager uses to maintain the Due Reason Types.</summary>
internal static class DueReasonTypeEndpoints
{
    private sealed record ReasonTypeEntry(string? Name, DueReasonIcon? Icon, DueReasonColour? Colour)
    {
        // JSON can also give either as a number, which need not be one of them.
        public bool HasLook => Icon is { } icon && Enum.IsDefined(icon) && Colour is { } colour && Enum.IsDefined(colour);
    }

    private sealed record SetArchived(bool IsArchived);

    public static void MapDueReasonTypeEndpoints(this RouteGroupBuilder manager)
    {
        RouteGroupBuilder types = manager.MapGroup("/due-reason-types");
        types.MapGet("/", async (DueReasonTypeStore store, CancellationToken cancellationToken) =>
            Results.Ok(await store.ListAsync(cancellationToken)));
        types.MapPost("/", AddAsync);
        types.MapPut("/{id:int}", ChangeAsync);
        types.MapPut("/{id:int}/archived", async (
                int id, SetArchived request, DueReasonTypeStore store, CancellationToken cancellationToken) =>
            await store.SetArchivedAsync(id, request.IsArchived, cancellationToken) is { } type
                ? Results.Ok(type)
                : Results.NotFound());
    }

    /// <summary>Answers 409 when another type has the name.</summary>
    private static async Task<IResult> AddAsync(
        ReasonTypeEntry request, DueReasonTypeStore store, CancellationToken cancellationToken)
    {
        if (NameRules.Validate(request.Name, CampaignRules.MaxReasonTypeNameLength, out string name) is { } problem)
            return problem;
        if (!request.HasLook)
            return Results.BadRequest();

        return await store.AddAsync(name, request.Icon!.Value, request.Colour!.Value, cancellationToken) is { } type
            ? Results.Created((string?)null, type)
            : Results.Conflict();
    }

    /// <summary>Answers 409 when another type has the name.</summary>
    private static async Task<IResult> ChangeAsync(
        int id, ReasonTypeEntry request, DueReasonTypeStore store, CancellationToken cancellationToken)
    {
        if (NameRules.Validate(request.Name, CampaignRules.MaxReasonTypeNameLength, out string name) is { } problem)
            return problem;
        if (!request.HasLook)
            return Results.BadRequest();

        ChangeReasonTypeResult result = await store.ChangeAsync(
            id, name, request.Icon!.Value, request.Colour!.Value, cancellationToken);
        return result.Status switch
        {
            ChangeReasonTypeStatus.NotFound => Results.NotFound(),
            ChangeReasonTypeStatus.DuplicateName => Results.Conflict(),
            ChangeReasonTypeStatus.Saved => Results.Ok(result.Type),
            _ => throw new UnreachableException($"Unexpected {nameof(ChangeReasonTypeStatus)}: {result.Status}.")
        };
    }
}
