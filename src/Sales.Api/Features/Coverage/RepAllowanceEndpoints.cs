using Sales.Api.Auth;

namespace Sales.Api.Features.Coverage;

/// <summary>
///     The endpoints a Sales Manager uses to say how far each rep may lower prices, and how much they may give free of
///     charge. The identity server says who the current reps are.
/// </summary>
internal static class RepAllowanceEndpoints
{
    private sealed record RepAllowance(string Id, string Name, string? Email, decimal Percent, int FreePerMonth);

    private sealed record SetAllowance(decimal? Percent, int? FreePerMonth);

    public static IServiceCollection AddRepAllowanceFeature(this IServiceCollection services) =>
        services.AddScoped<RepAllowanceStore>();

    public static void MapRepAllowanceEndpoints(this RouteGroupBuilder manager)
    {
        RouteGroupBuilder allowances = manager.MapGroup("/allowances");
        allowances.MapGet("/", ListAsync);
        allowances.MapPut("/{repId}", SetAsync);
    }

    private static async Task<IResult> ListAsync(
        HttpContext context, StaffRoleClient client, RepAllowanceStore store, CancellationToken cancellationToken)
    {
        if (await StaffAuthorization.ReadRepsAsync(context, client) is not { } reps)
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

        IReadOnlyDictionary<string, Allowances> allowances = await store.ListAsync(cancellationToken);
        return Results.Ok(reps.Select(rep => Describe(rep, allowances.GetValueOrDefault(rep.Id))));
    }

    private static async Task<IResult> SetAsync(
        string repId,
        SetAllowance request,
        HttpContext context,
        StaffRoleClient client,
        RepAllowanceStore store,
        CancellationToken cancellationToken)
    {
        if (request.Percent is not { } percent || !PriceTierRules.IsPercentOff(percent))
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                [nameof(SetAllowance.Percent)] = ["Enter a % from 0 and below 100, with at most two decimal places."]
            });
        if (request.FreePerMonth is not (>= 0 and <= CallLimits.MaxFreePerMonth and var freePerMonth))
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                [nameof(SetAllowance.FreePerMonth)] = [$"Enter a whole number from 0 to {CallLimits.MaxFreePerMonth}."]
            });
        if (await StaffAuthorization.ReadRepsAsync(context, client) is not { } reps)
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        if (reps.SingleOrDefault(member => string.Equals(member.Id, repId, StringComparison.Ordinal)) is not { } rep)
            return Results.NotFound();

        var allowances = new Allowances(percent, freePerMonth);
        await store.SetAsync(rep, allowances, cancellationToken);
        return Results.Ok(Describe(rep, allowances));
    }

    private static RepAllowance Describe(StaffMember rep, Allowances allowances) =>
        new(rep.Id, rep.Name, rep.Email, allowances.DiscountPercent, allowances.FreePerMonth);
}
