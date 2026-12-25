using System.Diagnostics;

namespace Sales.Api.Features.Directory;

/// <summary>
///     Contact service registration and the endpoints Head Office uses to manage a location's contacts.
/// </summary>
internal static class ContactEndpoints
{
    private sealed record CreateContact(string? Name);

    /// <param name="NewMainContactId">Who replaces the location's main contact as they are marked inactive.</param>
    private sealed record SetActive(bool IsActive, int? NewMainContactId);

    private sealed record ReplaceMainContact(int ContactId, int ReplacesContactId);

    public static IServiceCollection AddContactFeature(this IServiceCollection services)
    {
        services.AddScoped<ContactStore>();
        return services;
    }

    public static void MapContactEndpoints(this RouteGroupBuilder headOffice)
    {
        RouteGroupBuilder location = headOffice.MapGroup("/customers/{customerId:int}/locations/{locationId:int}");
        location.MapGet("/", FindLocationAsync);
        location.MapPost("/contacts", CreateAsync);
        location.MapPut("/contacts/{contactId:int}", LinkAsync);
        location.MapPut("/contacts/{contactId:int}/active", SetActiveAsync);
        location.MapPut("/main-contact", ReplaceMainAsync);
    }

    private static async Task<IResult> FindLocationAsync(
        int customerId, int locationId, ContactStore store, CancellationToken cancellationToken) =>
        await store.FindLocationAsync(customerId, locationId, cancellationToken) is { } location
            ? Results.Ok(location)
            : Results.NotFound();

    private static async Task<IResult> CreateAsync(
        int customerId,
        int locationId,
        CreateContact request,
        ContactStore store,
        CancellationToken cancellationToken)
    {
        if (NameRules.Validate(request.Name, CustomerDirectory.MaxNameLength, out string name) is { } problem)
            return problem;

        AddContactResult result = await store.AddAsync(customerId, locationId, name, cancellationToken);
        return ToResult(result);
    }

    private static async Task<IResult> LinkAsync(
        int customerId, int locationId, int contactId, ContactStore store, CancellationToken cancellationToken)
    {
        LinkContactResult result = await store.LinkAsync(customerId, locationId, contactId, cancellationToken);
        return ToResult(result);
    }

    private static async Task<IResult> SetActiveAsync(
        int customerId,
        int locationId,
        int contactId,
        SetActive request,
        ContactStore store,
        CancellationToken cancellationToken)
    {
        if (request.NewMainContactId is { } newMainId && (request.IsActive || newMainId == contactId))
            return Results.BadRequest();

        SetContactActiveResult result = await store.SetActiveAsync(
            customerId, locationId, contactId, request.IsActive, request.NewMainContactId, cancellationToken);
        return ToResult(result);
    }

    private static async Task<IResult> ReplaceMainAsync(
        int customerId,
        int locationId,
        ReplaceMainContact request,
        ContactStore store,
        CancellationToken cancellationToken)
    {
        ReplaceMainContactResult result = await store.ReplaceMainAsync(
            customerId, locationId, request.ContactId, request.ReplacesContactId, cancellationToken);
        return ToResult(result);
    }

    internal static IResult ToResult(AddContactResult result) =>
        result.Status switch
        {
            AddContactStatus.Added => Results.Created((string?)null, result.Contact),
            AddContactStatus.LocationNotFound => Results.NotFound(),
            AddContactStatus.DuplicateName => Results.Conflict(),
            _ => throw new UnreachableException($"Unexpected {nameof(AddContactStatus)}: {result.Status}.")
        };

    internal static IResult ToResult(LinkContactResult result) =>
        result.Status switch
        {
            LinkContactStatus.Linked => Results.Ok(result.Contact),
            LinkContactStatus.NotFound => Results.NotFound(),
            LinkContactStatus.ContactInactive => Results.Conflict(),
            _ => throw new UnreachableException($"Unexpected {nameof(LinkContactStatus)}: {result.Status}.")
        };

    internal static IResult ToResult(SetContactActiveResult result) =>
        result.Status switch
        {
            SetContactActiveStatus.Saved => Results.Ok(result.Change),
            SetContactActiveStatus.NotFound => Results.NotFound(),
            SetContactActiveStatus.NotReplaced => Results.Conflict(),
            _ => throw new UnreachableException($"Unexpected {nameof(SetContactActiveStatus)}: {result.Status}.")
        };

    internal static IResult ToResult(ReplaceMainContactResult result) =>
        result.Status switch
        {
            ReplaceMainContactStatus.Replaced => Results.Ok(result.Contact),
            ReplaceMainContactStatus.NotFound => Results.NotFound(),
            ReplaceMainContactStatus.MainContactChanged or ReplaceMainContactStatus.ContactInactive =>
                Results.Conflict(),
            _ => throw new UnreachableException($"Unexpected {nameof(ReplaceMainContactStatus)}: {result.Status}.")
        };
}
