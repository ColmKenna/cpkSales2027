using Sales.Api.Auth;

namespace Sales.Api.Features.Coverage;

/// <summary>
///     The endpoints a Sales Manager uses to say how far each rep may lower prices. The identity server says who the
///     current reps are.
/// </summary>
internal static class DiscountAllowanceEndpoints
{
    private sealed record RepAllowance(string Id, string Name, string? Email, decimal Percent);

    private sealed record SetAllowance(decimal Percent);

    public static IServiceCollection AddDiscountAllowanceFeature(this IServiceCollection services) =>
        services.AddScoped<DiscountAllowanceStore>();

    public static void MapDiscountAllowanceEndpoints(this RouteGroupBuilder manager)
    {
        RouteGroupBuilder allowances = manager.MapGroup("/discount-allowances");
        allowances.MapGet("/", ListAsync);
        allowances.MapPut("/{repId}", SetAsync);
    }

    private static async Task<IResult> ListAsync(
        HttpContext context, StaffRoleClient client, DiscountAllowanceStore store, CancellationToken cancellationToken)
    {
        if (await StaffAuthorization.ReadRepsAsync(context, client) is not { } reps)
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

        IReadOnlyDictionary<string, decimal> percents = await store.ListAsync(cancellationToken);
        return Results.Ok(reps.Select(rep =>
            new RepAllowance(rep.Id, rep.Name, rep.Email, percents.GetValueOrDefault(rep.Id))));
    }

    private static async Task<IResult> SetAsync(
        string repId,
        SetAllowance request,
        HttpContext context,
        StaffRoleClient client,
        DiscountAllowanceStore store,
        CancellationToken cancellationToken)
    {
        if (!PriceTierRules.IsPercentOff(request.Percent))
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                [nameof(SetAllowance.Percent)] = ["Enter a % from 0 and below 100, with at most two decimal places."]
            });
        if (await StaffAuthorization.ReadRepsAsync(context, client) is not { } reps)
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        if (reps.SingleOrDefault(member => string.Equals(member.Id, repId, StringComparison.Ordinal)) is not { } rep)
            return Results.NotFound();

        await store.SetAsync(rep, request.Percent, cancellationToken);
        return Results.Ok(new RepAllowance(rep.Id, rep.Name, rep.Email, request.Percent));
    }
}
