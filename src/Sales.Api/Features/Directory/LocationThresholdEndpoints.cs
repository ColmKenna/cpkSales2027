using Sales.Api.Features.Catalog;

namespace Sales.Api.Features.Directory;

/// <summary>
///     Registers the service and endpoints that Head Office uses to give one location its own Low Stock Thresholds.
/// </summary>
internal static class LocationThresholdEndpoints
{
    /// <param name="Threshold">Null to follow the location's profiles again.</param>
    /// <param name="Replaces">The location's own threshold that the caller saw, or null for none.</param>
    private sealed record SetThreshold(decimal? Threshold, UnitOfMeasure Unit, OwnThreshold? Replaces);

    private sealed record SavedThreshold(decimal? Threshold);

    public static IServiceCollection AddLocationThresholdFeature(this IServiceCollection services)
    {
        services.AddScoped<LocationThresholdStore>();
        return services;
    }

    public static void MapLocationThresholdEndpoints(this RouteGroupBuilder headOffice)
    {
        RouteGroupBuilder threshold = headOffice.MapGroup(
            "/customers/{customerId:int}/locations/{locationId:int}/thresholds/{productId:guid}");
        threshold.MapGet("/", FindAsync);
        threshold.MapPut("/", SetAsync);
    }

    private static async Task<IResult> FindAsync(
        int customerId,
        int locationId,
        Guid productId,
        LocationThresholdStore store,
        CancellationToken cancellationToken) =>
        await store.FindAsync(customerId, locationId, productId, cancellationToken) is { } details
            ? Results.Ok(details)
            : Results.NotFound();

    /// <summary>
    ///     Answers 412 when the product is sold by another unit now, and 409 when the location has another threshold of
    ///     its own than the caller saw.
    /// </summary>
    private static async Task<IResult> SetAsync(
        int customerId,
        int locationId,
        Guid productId,
        SetThreshold request,
        LocationThresholdStore store,
        CancellationToken cancellationToken) =>
        LocationProfileEndpoints.CheckThreshold(request.Threshold, isWhole: request.Unit == UnitOfMeasure.Each) ??
        await store.SetAsync(
                customerId, locationId, productId, request.Threshold, request.Unit, request.Replaces, cancellationToken)
            switch
            {
                SetLocationThresholdStatus.Saved => Results.Ok(new SavedThreshold(request.Threshold)),
                SetLocationThresholdStatus.NotFound => Results.NotFound(),
                SetLocationThresholdStatus.UnitChanged => Results.StatusCode(StatusCodes.Status412PreconditionFailed),
                _ => Results.Conflict()
            };
}
