using Sales.Api.Auth;

namespace Sales.Api.Features.Tablet;

/// <summary>The endpoint that a rep's tablet downloads their day from. The caller is always the rep.</summary>
internal static class SnapshotEndpoints
{
    private const string Path = "/snapshots";

    public static IServiceCollection AddTabletFeature(this IServiceCollection services)
    {
        // Compressing over HTTPS can give away a secret that is in a response beside text that an attacker chose. The
        // snapshot has no secrets, and it is the only response that is compressed.
        services.AddResponseCompression(options => options.EnableForHttps = true);
        services.AddOptions<SyncReminderOptions>().BindConfiguration(SyncReminderOptions.SectionName).ValidateOnStart();
        services.AddScoped<SnapshotPricingStore>();
        services.AddScoped<SnapshotLocationStore>();
        services.AddScoped<SnapshotStore>();
        services.AddSingleton<SnapshotReader>();
        services.AddScoped<CapturedOrderStore>();
        services.AddScoped<CapturedMoveStore>();
        services.AddScoped<CapturedSequenceStore>();
        services.AddScoped<BranchOrderHandoverStore>();
        return services;
    }

    /// <summary>A day of 500 locations is several megabytes of JSON, and a tablet can be on a slow connection.</summary>
    public static void UseSnapshotCompression(this IApplicationBuilder app) =>
        app.UseWhen(
            context => HttpMethods.IsPost(context.Request.Method) &&
                context.Request.Path.Value?.EndsWith(Path, StringComparison.OrdinalIgnoreCase) == true,
            branch => branch.UseResponseCompression());

    // Taking one is recorded, so it is a POST.
    public static void MapSnapshotEndpoints(this RouteGroupBuilder rep) =>
        rep.MapPost(Path, async (HttpContext context, SnapshotStore store, CancellationToken cancellationToken) =>
            Results.Ok(await store.TakeAsync(context.GetStaffMember(), cancellationToken)));
}
