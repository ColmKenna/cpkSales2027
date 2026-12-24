namespace Sales.Api.Features.Directory;

/// <summary>
///     Customer service registration and the endpoints Head Office uses to add customers and locations.
/// </summary>
internal static class CustomerEndpoints
{
    private sealed record CreateCustomer(string? Name);

    private sealed record CreateLocation(string? Name, int TownId);

    public static IServiceCollection AddCustomerFeature(this IServiceCollection services)
    {
        services.AddScoped<CustomerStore>();
        return services;
    }

    public static void MapCustomerEndpoints(this RouteGroupBuilder headOffice)
    {
        RouteGroupBuilder customers = headOffice.MapGroup("/customers");
        customers.MapGet("/", ListAsync);
        customers.MapPost("/", CreateAsync);
        customers.MapGet("/{customerId:int}", FindAsync);
        customers.MapPost("/{customerId:int}/locations", CreateLocationAsync);
    }

    private static async Task<IResult> ListAsync(
        string? after, CustomerStore store, CancellationToken cancellationToken) =>
        after?.Length > CustomerDirectory.MaxNameLength
            ? Results.BadRequest()
            : Results.Ok(await store.ListAsync(after, cancellationToken));

    private static async Task<IResult> FindAsync(
        int customerId, int? after, CustomerStore store, CancellationToken cancellationToken) =>
        await store.FindAsync(customerId, after, cancellationToken) is { } customer
            ? Results.Ok(customer)
            : Results.NotFound();

    private static async Task<IResult> CreateAsync(
        CreateCustomer request, CustomerStore store, CancellationToken cancellationToken)
    {
        if (DirectoryName.Validate(request.Name, CustomerDirectory.MaxNameLength, out string name) is { } problem)
            return problem;

        return await store.AddAsync(name, cancellationToken) is { } customer
            ? Results.Created((string?)null, customer)
            : Results.Conflict();
    }

    private static async Task<IResult> CreateLocationAsync(
        int customerId, CreateLocation request, CustomerStore store, CancellationToken cancellationToken)
    {
        if (DirectoryName.Validate(request.Name, CustomerDirectory.MaxNameLength, out string name) is { } problem)
            return problem;

        AddLocationResult result = await store.AddLocationAsync(customerId, name, request.TownId, cancellationToken);
        return result.Status switch
        {
            AddLocationStatus.CustomerNotFound => Results.NotFound(),
            AddLocationStatus.TownNotFound => Results.ValidationProblem(new Dictionary<string, string[]>
            {
                [nameof(request.TownId)] = ["Choose a town."]
            }),
            AddLocationStatus.DuplicateName => Results.Conflict(),
            _ => Results.Created((string?)null, result.Location)
        };
    }
}
