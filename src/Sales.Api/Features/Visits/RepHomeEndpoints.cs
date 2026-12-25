using System.Security.Claims;

namespace Sales.Api.Features.Visits;

/// <summary>Visits service registration and the endpoints behind a rep's Home page and planner.</summary>
internal static class RepHomeEndpoints
{
    public static IServiceCollection AddVisitsFeature(this IServiceCollection services)
    {
        services.AddSingleton<BusinessCalendar>();
        services.AddOptions<OrderCutOffOptions>().BindConfiguration(OrderCutOffOptions.SectionName).ValidateOnStart();
        services.AddSingleton<OrderCutOff>();
        services.AddScoped<OrderAcceptanceStore>();
        services.AddHostedService<OrderAcceptanceService>();
        services.AddScoped<HeadOfficeOrderStore>();
        services.AddScoped<DespatchStore>();
        services.AddScoped<RepHomeStore>();
        services.AddScoped<NotSuppliedStore>();
        services.AddScoped<PlannerStore>();
        services.AddScoped<RepLocationStore>();
        services.AddScoped<LocationPositionStore>();
        services.AddScoped<TemporaryClosureStore>();
        services.AddScoped<PermanentClosureStore>();
        services.AddScoped<LocationGapStore>();
        services.AddScoped<VisitPlanStore>();
        services.AddScoped<VisitDueStore>();
        services.AddHostedService<VisitDueService>();
        services.AddScoped<RepProductStore>();
        services.AddScoped<StockSuggestionStore>();
        services.AddScoped<LowStockLevelStore>();
        services.AddScoped<CallStore>();
        services.AddScoped<CallCorrectionStore>();
        services.AddScoped<DraftOrderStore>();
        services.AddScoped<SavedRecordStore>();
        return services;
    }

    private sealed record RepHome(RepDay Today, IReadOnlyList<NotSuppliedOrder> NotSupplied);

    private sealed record ChangedOrder(int Id);

    public static void MapRepHomeEndpoints(this RouteGroupBuilder rep)
    {
        rep.MapGet("/home", ReadAsync);
        rep.MapGet("/planner", ReadPlannerAsync);
        RouteGroupBuilder told = rep.MapGroup("/locations/{locationId:int}/orders/{orderId:int}/told");
        told.MapPut("/", TellAsync);
        told.MapDelete("/", UndoAsync);
    }

    // The caller is the only rep whose home can be asked for.
    private static async Task<IResult> ReadAsync(
        ClaimsPrincipal user, RepHomeStore home, NotSuppliedStore notSupplied, CancellationToken cancellationToken)
    {
        string repId = user.FindFirstValue("sub")!;
        return Results.Ok(new RepHome(
            await home.ReadTodayAsync(repId, cancellationToken),
            await notSupplied.ReadAsync(repId, cancellationToken)));
    }

    /// <param name="week">Any day of the week to read, or null for this week.</param>
    private static async Task<IResult> ReadPlannerAsync(
        DateOnly? week, ClaimsPrincipal user, PlannerStore planner, CancellationToken cancellationToken) =>
        Results.Ok(await planner.ReadAsync(user.FindFirstValue("sub")!, week, cancellationToken));

    private static async Task<IResult> TellAsync(
        int locationId,
        int orderId,
        ClaimsPrincipal user,
        NotSuppliedStore store,
        CancellationToken cancellationToken) =>
        Describe(orderId, await store.TellAsync(locationId, user.FindFirstValue("sub")!, orderId, cancellationToken));

    private static async Task<IResult> UndoAsync(
        int locationId,
        int orderId,
        ClaimsPrincipal user,
        NotSuppliedStore store,
        CancellationToken cancellationToken) =>
        Describe(orderId, await store.UndoAsync(locationId, user.FindFirstValue("sub")!, orderId, cancellationToken));

    private static IResult Describe(int orderId, bool found) =>
        found ? Results.Ok(new ChangedOrder(orderId)) : Results.NotFound();
}
