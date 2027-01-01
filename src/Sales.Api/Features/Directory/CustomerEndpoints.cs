using System.Diagnostics;
using System.Text.Json.Serialization;

namespace Sales.Api.Features.Directory;

/// <summary>
///     Customer service registration and the endpoints Head Office uses to add customers and locations.
/// </summary>
internal static class CustomerEndpoints
{
    private sealed record CreateCustomer(string? Name);

    private sealed record CreateLocation(string? Name, int TownId);

    // An explicit null clears the address. Omitting the field must not clear it by accident.
    private sealed record SetAddress([property: JsonRequired] string? Address, string? Replaces);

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
        customers.MapPut("/{customerId:int}/locations/{locationId:int}/address", SetAddressAsync);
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
        if (NameRules.Validate(request.Name, CustomerDirectory.MaxNameLength, out string name) is { } problem)
            return problem;

        return await store.AddAsync(name, cancellationToken) is { } customer
            ? Results.Created((string?)null, customer)
            : Results.Conflict();
    }

    private static async Task<IResult> CreateLocationAsync(
        int customerId, CreateLocation request, CustomerStore store, CancellationToken cancellationToken)
    {
        if (NameRules.Validate(request.Name, CustomerDirectory.MaxNameLength, out string name) is { } problem)
            return problem;

        AddLocationResult result = await store.AddLocationAsync(customerId, name, request.TownId, cancellationToken);
        return ToResult(result);
    }

    private static async Task<IResult> SetAddressAsync(
        int customerId,
        int locationId,
        SetAddress request,
        CustomerStore store,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        string? address = CustomerDirectory.CleanAddress(request.Address);
        if (address?.Length > CustomerDirectory.MaxAddressLength)
            return ValidationProblems.SingleField(
                nameof(request.Address), $"Use at most {CustomerDirectory.MaxAddressLength} characters.");

        string? replaces = CustomerDirectory.CleanAddress(request.Replaces);
        return await store.SetAddressAsync(
            customerId, locationId, address, replaces, timeProvider.GetUtcNow(), cancellationToken) switch
        {
            SetAddressStatus.Saved => Results.Ok(new { address }),
            SetAddressStatus.LocationNotFound => Results.NotFound(),
            SetAddressStatus.AddressChanged => Results.Conflict(),
            _ => throw new UnreachableException()
        };
    }

    internal static IResult ToResult(AddLocationResult result) =>
        result.Status switch
        {
            AddLocationStatus.Added => Results.Created((string?)null, result.Location),
            AddLocationStatus.CustomerNotFound => Results.NotFound(),
            AddLocationStatus.TownNotFound => ValidationProblems.SingleField(
                nameof(CreateLocation.TownId), "Choose a town."),
            AddLocationStatus.DuplicateName => Results.Conflict(),
            _ => throw new UnreachableException($"Unexpected {nameof(AddLocationStatus)}: {result.Status}.")
        };
}
