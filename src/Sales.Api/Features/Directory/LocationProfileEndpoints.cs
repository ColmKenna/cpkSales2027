using Sales.Api.Features.Catalog;

namespace Sales.Api.Features.Directory;

/// <summary>
///     Location Profile service registration and the endpoints Head Office uses to maintain the profiles' defaults.
///     A change says how many locations it is expected to affect, which the matching impact endpoint tells.
/// </summary>
internal static class LocationProfileEndpoints
{
    private sealed record NameProfile(string? Name);

    private sealed record SetVisits(int? EveryWeeks, int? Minutes, int Locations, int Affected);

    private sealed record SetThreshold(decimal? Threshold, UnitOfMeasure Unit, int Locations, int Affected);

    public static IServiceCollection AddLocationProfileFeature(this IServiceCollection services)
    {
        services.AddScoped<LocationProfileStore>();
        return services;
    }

    public static void MapLocationProfileEndpoints(this RouteGroupBuilder headOffice)
    {
        RouteGroupBuilder profiles = headOffice.MapGroup("/location-profiles");
        profiles.MapGet("/", async (LocationProfileStore store, CancellationToken cancellationToken) =>
            Results.Ok(await store.ListAsync(cancellationToken)));
        profiles.MapPost("/", CreateAsync);
        profiles.MapGet("/{profileId:int}", FindAsync);
        profiles.MapPut("/{profileId:int}/name", RenameAsync);
        profiles.MapPut("/{profileId:int}/visits", SetVisitsAsync);
        profiles.MapGet("/{profileId:int}/visits/impact", PreviewVisitsAsync);
        profiles.MapGet("/{profileId:int}/thresholds/{productId:guid}", FindThresholdAsync);
        profiles.MapPut("/{profileId:int}/thresholds/{productId:guid}", SetThresholdAsync);
        profiles.MapGet("/{profileId:int}/thresholds/{productId:guid}/impact", PreviewThresholdAsync);
    }

    private static async Task<IResult> CreateAsync(
        NameProfile request, LocationProfileStore store, CancellationToken cancellationToken)
    {
        if (NameRules.Validate(request.Name, LocationProfileRules.MaxNameLength, out string name) is { } problem)
            return problem;

        return await store.AddAsync(name, cancellationToken) is { } profile
            ? Results.Created((string?)null, profile)
            : Results.Conflict();
    }

    /// <param name="after">The SKU to list the profile's thresholds after.</param>
    private static async Task<IResult> FindAsync(
        int profileId, string? after, LocationProfileStore store, CancellationToken cancellationToken)
    {
        if (after?.Length > CatalogLimits.MaxSkuLength)
            return Results.BadRequest();
        return await store.FindAsync(profileId, after, cancellationToken) is { } profile
            ? Results.Ok(profile)
            : Results.NotFound();
    }

    /// <summary>Answers 409 when another profile has the name.</summary>
    private static async Task<IResult> RenameAsync(
        int profileId, NameProfile request, LocationProfileStore store, CancellationToken cancellationToken)
    {
        if (NameRules.Validate(request.Name, LocationProfileRules.MaxNameLength, out string name) is { } problem)
            return problem;

        return Answer(await store.RenameAsync(profileId, name, cancellationToken), new NameProfile(name));
    }

    private static async Task<IResult> PreviewVisitsAsync(
        int profileId, int? everyWeeks, int? minutes, LocationProfileStore store, CancellationToken cancellationToken) =>
        CheckVisits(everyWeeks, minutes) ??
        (await store.PreviewVisitsAsync(profileId, everyWeeks, minutes, cancellationToken) is { } impact
            ? Results.Ok(impact)
            : Results.NotFound());

    /// <summary>Answers 409 when the change would affect other numbers of locations than expected.</summary>
    private static async Task<IResult> SetVisitsAsync(
        int profileId, SetVisits request, LocationProfileStore store, CancellationToken cancellationToken) =>
        CheckVisits(request.EveryWeeks, request.Minutes) ??
        Answer(
            await store.SetVisitsAsync(
                profileId,
                request.EveryWeeks,
                request.Minutes,
                new LocationProfileImpact(request.Locations, request.Affected),
                cancellationToken),
            request);

    private static async Task<IResult> FindThresholdAsync(
        int profileId, Guid productId, LocationProfileStore store, CancellationToken cancellationToken) =>
        await store.FindThresholdAsync(profileId, productId, cancellationToken) is { } threshold
            ? Results.Ok(threshold)
            : Results.NotFound();

    /// <param name="threshold">In the unit that the product has now. Without it, the threshold would be taken away.</param>
    private static async Task<IResult> PreviewThresholdAsync(
        int profileId,
        Guid productId,
        decimal? threshold,
        LocationProfileStore store,
        CancellationToken cancellationToken) =>
        CheckThreshold(threshold, isWhole: false) ??
        (await store.PreviewThresholdAsync(profileId, productId, threshold, cancellationToken) is { } impact
            ? Results.Ok(impact)
            : Results.NotFound());

    /// <summary>
    ///     Sets a threshold, or takes it away when it is null. Answers 412 when the product is sold by another unit now,
    ///     and 409 when the change would affect other numbers of locations than expected.
    /// </summary>
    private static async Task<IResult> SetThresholdAsync(
        int profileId,
        Guid productId,
        SetThreshold request,
        LocationProfileStore store,
        CancellationToken cancellationToken) =>
        CheckThreshold(request.Threshold, isWhole: request.Unit == UnitOfMeasure.Each) ??
        Answer(
            await store.SetThresholdAsync(
                profileId,
                productId,
                request.Threshold,
                request.Unit,
                new LocationProfileImpact(request.Locations, request.Affected),
                cancellationToken),
            request);

    private static IResult Answer(ChangeLocationProfileStatus status, object saved) => status switch
    {
        ChangeLocationProfileStatus.Saved => Results.Ok(saved),
        ChangeLocationProfileStatus.NotFound => Results.NotFound(),
        ChangeLocationProfileStatus.UnitChanged => Results.StatusCode(StatusCodes.Status412PreconditionFailed),
        _ => Results.Conflict()
    };

    /// <summary>Refuses a Visit Frequency or Visit Duration that is out of range. A null is fine.</summary>
    internal static IResult? CheckVisits(int? everyWeeks, int? minutes)
    {
        var errors = new Dictionary<string, string[]>();
        if (everyWeeks is { } weeks && !LocationProfileRules.IsVisitEveryWeeks(weeks))
            errors["EveryWeeks"] = [$"Enter 1 to {LocationProfileRules.MaxVisitEveryWeeks} weeks."];
        if (minutes is { } length && !LocationProfileRules.IsVisitMinutes(length))
            errors["Minutes"] =
                [$"Enter {LocationProfileRules.MinVisitMinutes} to {LocationProfileRules.MaxVisitMinutes} minutes."];
        return errors.Count == 0 ? null : Results.ValidationProblem(errors);
    }

    /// <summary>Refuses a Low Stock Threshold that no count can be compared with. A null is fine.</summary>
    internal static IResult? CheckThreshold(decimal? threshold, bool isWhole) =>
        threshold is not { } level || LocationProfileRules.IsThreshold(level, isWhole)
            ? null
            : ValidationProblems.SingleField("Threshold", "Enter a threshold above zero that fits the product's unit.");
}
