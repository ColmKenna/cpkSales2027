using Sales.Api.Auth;

namespace Sales.Api.Features.Targets;

/// <summary>Endpoints used by Sales Managers on Set Targets (M-12) to manage rep period targets.</summary>
internal static class RepTargetEndpoints
{
    private sealed record RepTargetInput(string? RepId, decimal? ValueTarget, decimal? UnitsTarget);

    private sealed record SaveRepTargetsRequest(string? Period, IReadOnlyList<RepTargetInput>? Targets);

    private sealed record CarryForwardRepTargetsRequest(
        string? Period, IReadOnlyList<string>? RepIds, bool Everywhere = false);

    private sealed record CarriedForwardRepTargets(string FromPeriodCode, string FromPeriodTitle, int CopiedCount);

    public static IServiceCollection AddTargetsFeature(this IServiceCollection services) =>
        services.AddScoped<RepTargetStore>();

    public static void MapTargetEndpoints(this RouteGroupBuilder manager)
    {
        RouteGroupBuilder reps = manager.MapGroup("/targets/reps");
        reps.MapGet("/", GetAsync);
        reps.MapPut("/", SaveAsync);
        reps.MapPost("/carry-forward", CarryForwardAsync);
    }

    private static async Task<IResult> GetAsync(
        string? period,
        HttpContext context,
        StaffRoleClient client,
        RepTargetStore store,
        CancellationToken cancellationToken,
        bool everywhere = false)
    {
        TargetPeriod? parsed = null;
        if (!string.IsNullOrWhiteSpace(period))
        {
            if (!TargetPeriod.TryParse(period, out TargetPeriod value))
                return Problem(nameof(period), "Enter a valid period such as 2026-Q4 or 2026-10.");
            parsed = value;
        }

        if (await StaffAuthorization.ReadRepsAsync(context, client) is not { } reps)
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

        RepTargetSheet sheet = await store.ReadSheetAsync(
            context.GetStaffMember().Id, reps, parsed, everywhere, cancellationToken);
        return Results.Ok(sheet);
    }

    private static async Task<IResult> SaveAsync(
        SaveRepTargetsRequest request,
        HttpContext context,
        StaffRoleClient client,
        RepTargetStore store,
        CancellationToken cancellationToken)
    {
        if (!TargetPeriod.TryParse(request.Period, out TargetPeriod period))
            return Problem(nameof(SaveRepTargetsRequest.Period), "Enter a valid period such as 2026-Q4 or 2026-10.");

        if (request.Targets is null)
            return Problem(nameof(SaveRepTargetsRequest.Targets), "Send at least the list of reps to update.");

        var errors = new Dictionary<string, string[]>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var entries = new List<RepTargetEntry>(request.Targets.Count);
        for (int i = 0; i < request.Targets.Count; i++)
        {
            RepTargetInput input = request.Targets[i];
            if (string.IsNullOrWhiteSpace(input.RepId))
            {
                errors[$"Targets[{i}].RepId"] = ["Rep id is required."];
                continue;
            }

            if (!seen.Add(input.RepId))
            {
                errors[$"Targets[{i}].RepId"] = ["Each rep may appear only once."];
                continue;
            }

            if (input.ValueTarget is { } value && !TargetRules.IsValidValueTarget(value))
                errors[$"Targets[{i}].ValueTarget"] =
                    [$"Enter an amount above zero and up to {TargetRules.MaxValueTarget:N2}, with at most 2 decimal places, or leave blank."];

            if (input.UnitsTarget is { } units && !TargetRules.IsValidUnitsTarget(units))
                errors[$"Targets[{i}].UnitsTarget"] =
                    [$"Enter a quantity above zero and up to {TargetRules.MaxUnitsTarget:0}, with at most {Quantities.MaxDecimals} decimal places, or leave blank."];

            entries.Add(new RepTargetEntry(input.RepId, input.ValueTarget, input.UnitsTarget));
        }

        if (errors.Count > 0)
            return Results.ValidationProblem(errors);

        if (await StaffAuthorization.ReadRepsAsync(context, client) is not { } reps)
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

        SavedRepTargets? saved = await store.SaveAsync(
            context.GetStaffMember().Id, reps, period, entries, cancellationToken);
        return saved is null ? Results.NotFound() : Results.Ok(saved);
    }

    private static async Task<IResult> CarryForwardAsync(
        CarryForwardRepTargetsRequest request,
        HttpContext context,
        StaffRoleClient client,
        RepTargetStore store,
        CancellationToken cancellationToken)
    {
        if (!TargetPeriod.TryParse(request.Period, out TargetPeriod period))
            return Problem(nameof(CarryForwardRepTargetsRequest.Period), "Enter a valid period such as 2026-Q4 or 2026-10.");

        if (await StaffAuthorization.ReadRepsAsync(context, client) is not { } reps)
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

        CarryForwardResult result = await store.CarryForwardAsync(
            context.GetStaffMember().Id, reps, period, request.RepIds, request.Everywhere, cancellationToken);
        return result.Status switch
        {
            CarryForwardStatus.Copied => Results.Ok(new CarriedForwardRepTargets(
                result.FromPeriodCode!, result.FromPeriodTitle!, result.CopiedCount)),
            CarryForwardStatus.UnknownRep => Results.NotFound(),
            _ => Results.Conflict(new { detail = "The previous period has no targets for these reps to carry forward." })
        };
    }

    private static IResult Problem(string field, string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });
}
