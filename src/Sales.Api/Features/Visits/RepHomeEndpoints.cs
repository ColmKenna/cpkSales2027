using System.Security.Claims;

namespace Sales.Api.Features.Visits;

/// <summary>Visits service registration and the endpoint behind a rep's Home page.</summary>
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
        services.AddScoped<RepLocationStore>();
        services.AddScoped<RepProductStore>();
        services.AddScoped<StockSuggestionStore>();
        services.AddScoped<CallStore>();
        services.AddScoped<CallCorrectionStore>();
        services.AddScoped<DraftOrderStore>();
        services.AddScoped<SavedRecordStore>();
        return services;
    }

    public static void MapRepHomeEndpoints(this RouteGroupBuilder rep) => rep.MapGet("/home", ReadAsync);

    // The caller is the only rep whose day can be asked for.
    private static async Task<IResult> ReadAsync(
        ClaimsPrincipal user, RepHomeStore store, CancellationToken cancellationToken) =>
        Results.Ok(await store.ReadTodayAsync(user.FindFirstValue("sub")!, cancellationToken));
}
