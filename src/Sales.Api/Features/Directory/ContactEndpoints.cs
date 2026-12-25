namespace Sales.Api.Features.Directory;

/// <summary>
///     Contact service registration and the endpoints Head Office uses to manage a location's contacts.
/// </summary>
internal static class ContactEndpoints
{
    private sealed record CreateContact(string? Name);

    private sealed record SetActive(bool IsActive);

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
        return result.Status switch
        {
            AddContactStatus.LocationNotFound => Results.NotFound(),
            AddContactStatus.DuplicateName => Results.Conflict(),
            _ => Results.Created((string?)null, result.Contact)
        };
    }

    private static async Task<IResult> LinkAsync(
        int customerId, int locationId, int contactId, ContactStore store, CancellationToken cancellationToken)
    {
        LinkContactResult result = await store.LinkAsync(customerId, locationId, contactId, cancellationToken);
        return result.Status switch
        {
            LinkContactStatus.NotFound => Results.NotFound(),
            LinkContactStatus.ContactInactive => Results.Conflict(),
            _ => Results.Ok(result.Contact)
        };
    }

    private static async Task<IResult> SetActiveAsync(
        int customerId,
        int locationId,
        int contactId,
        SetActive request,
        ContactStore store,
        CancellationToken cancellationToken)
    {
        SetContactActiveResult result = await store.SetActiveAsync(
            customerId, locationId, contactId, request.IsActive, cancellationToken);
        return result.Status switch
        {
            SetContactActiveStatus.NotFound => Results.NotFound(),
            SetContactActiveStatus.IsMainContact => Results.Conflict(),
            _ => Results.Ok(result.Contact)
        };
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
        return result.Status switch
        {
            ReplaceMainContactStatus.NotFound => Results.NotFound(),
            ReplaceMainContactStatus.MainContactChanged or ReplaceMainContactStatus.ContactInactive =>
                Results.Conflict(),
            _ => Results.Ok(result.Contact)
        };
    }
}
