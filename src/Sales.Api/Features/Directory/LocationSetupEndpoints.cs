namespace Sales.Api.Features.Directory;

/// <summary>
///     Registers the services and endpoints that Head Office uses to add Location Types, and to set each location's
///     type, profiles and Master Location.
/// </summary>
internal static class LocationSetupEndpoints
{
    private sealed record NameType(string? Name);

    private sealed record Setup(int? TypeId, int[]? ProfileIds, int? MasterLocationId)
    {
        public LocationSetup ToSetup() => new(TypeId, [.. (ProfileIds ?? []).Distinct()], MasterLocationId);
    }

    /// <param name="Replaces">The setup that the caller saw.</param>
    private sealed record ReplaceSetup(int? TypeId, int[]? ProfileIds, int? MasterLocationId, Setup? Replaces);

    public static IServiceCollection AddLocationSetupFeature(this IServiceCollection services)
    {
        services.AddScoped<LocationTypeStore>();
        services.AddScoped<LocationSetupStore>();
        return services;
    }

    public static void MapLocationSetupEndpoints(this RouteGroupBuilder headOffice)
    {
        RouteGroupBuilder types = headOffice.MapGroup("/location-types");
        types.MapGet("/", async (LocationTypeStore store, CancellationToken cancellationToken) =>
            Results.Ok(await store.ListAsync(cancellationToken)));
        types.MapPost("/", CreateTypeAsync);

        RouteGroupBuilder location = headOffice.MapGroup("/customers/{customerId:int}/locations/{locationId:int}");
        location.MapGet("/overview", FindOverviewAsync);
        location.MapGet("/setup", FindAsync);
        location.MapPut("/setup", SetAsync);
    }

    private static async Task<IResult> CreateTypeAsync(
        NameType request, LocationTypeStore store, CancellationToken cancellationToken)
    {
        if (NameRules.Validate(request.Name, CustomerDirectory.MaxNameLength, out string name) is { } problem)
            return problem;

        return await store.AddAsync(name, cancellationToken) is { } type
            ? Results.Created((string?)null, type)
            : Results.Conflict();
    }

    /// <param name="after">The SKU to list the thresholds after.</param>
    private static async Task<IResult> FindOverviewAsync(
        int customerId, int locationId, string? after, LocationSetupStore store, CancellationToken cancellationToken)
    {
        if (after?.Length > CatalogLimits.MaxSkuLength)
            return Results.BadRequest();
        return await store.FindOverviewAsync(customerId, locationId, after, cancellationToken) is { } overview
            ? Results.Ok(overview)
            : Results.NotFound();
    }

    private static async Task<IResult> FindAsync(
        int customerId, int locationId, LocationSetupStore store, CancellationToken cancellationToken) =>
        await store.FindAsync(customerId, locationId, cancellationToken) is { } choices
            ? Results.Ok(choices)
            : Results.NotFound();

    /// <summary>
    ///     Answers 409 when the location has another setup than the caller saw, or when the Master Location would be a
    ///     branch itself, which another request can cause.
    /// </summary>
    private static async Task<IResult> SetAsync(
        int customerId,
        int locationId,
        ReplaceSetup request,
        LocationSetupStore store,
        CancellationToken cancellationToken)
    {
        if (request.Replaces is null)
            return Refuse(nameof(request.Replaces), "Send the setup that this one replaces.");

        LocationSetup setup = new Setup(request.TypeId, request.ProfileIds, request.MasterLocationId).ToSetup();
        return await store.SetAsync(customerId, locationId, setup, request.Replaces.ToSetup(), cancellationToken) switch
        {
            SetLocationSetupStatus.Saved => Results.Ok(setup),
            SetLocationSetupStatus.LocationNotFound => Results.NotFound(),
            SetLocationSetupStatus.UnknownType => Refuse(nameof(request.TypeId), "Choose a Location Type."),
            SetLocationSetupStatus.UnknownProfile => Refuse(nameof(request.ProfileIds), "Choose Location Profiles."),
            SetLocationSetupStatus.MasterNotAllowed => Refuse(
                nameof(request.MasterLocationId), "Choose another Location of the same Customer."),
            _ => Results.Conflict()
        };
    }

    private static IResult Refuse(string field, string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });
}
