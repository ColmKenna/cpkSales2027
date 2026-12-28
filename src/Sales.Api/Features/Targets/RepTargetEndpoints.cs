using Sales.Api.Auth;

namespace Sales.Api.Features.Targets;

/// <summary>Endpoints used by Sales Managers on Set Targets (M-12) to manage rep period and Range targets.</summary>
internal static class RepTargetEndpoints
{
    private sealed record RepTargetInput(string? RepId, decimal? ValueTarget, decimal? UnitsTarget);

    private sealed record SaveRepTargetsRequest(string? Period, IReadOnlyList<RepTargetInput>? Targets);

    private sealed record CarryForwardRepTargetsRequest(
        string? Period, IReadOnlyList<string>? RepIds, bool Everywhere = false);

    private sealed record CarriedForwardRepTargets(string FromPeriodCode, string FromPeriodTitle, int CopiedCount);

    private sealed record LocationTargetInput(int? LocationId, decimal? ValueTarget, decimal? UnitsTarget);

    private sealed record SaveLocationTargetsRequest(string? Period, IReadOnlyList<LocationTargetInput>? Targets);

    private sealed record CarryForwardLocationTargetsRequest(string? Period);

    public static IServiceCollection AddTargetsFeature(this IServiceCollection services)
    {
        services.AddScoped<TargetRepFilter>();
        services.AddScoped<RepTargetStore>();
        services.AddScoped<RepRangeTargetStore>();
        services.AddScoped<LocationTargetStore>();
        services.AddScoped<RepPerformanceStore>();
        services.AddScoped<TeamPerformanceStore>();
        services.AddScoped<LargeBaselineStore>();
        return services;
    }

    public static void MapRepPerformanceEndpoints(this RouteGroupBuilder rep) =>
        rep.MapGet("/performance", GetRepPerformanceAsync);

    public static void MapTargetEndpoints(this RouteGroupBuilder manager)
    {
        manager.MapGet("/performance", GetTeamAsync);
        RouteGroupBuilder reps = manager.MapGroup("/targets/reps");
        reps.MapGet("/", GetRepsAsync);
        reps.MapPut("/", SaveRepsAsync);
        reps.MapPost("/carry-forward", CarryForwardRepsAsync);

        RouteGroupBuilder ranges = manager.MapGroup("/targets/ranges");
        ranges.MapGet("/", GetRangesAsync);
        ranges.MapPut("/{rangeId:int}", SaveRangesAsync);
        ranges.MapPost("/{rangeId:int}/carry-forward", CarryForwardRangesAsync);

        RouteGroupBuilder locations = manager.MapGroup("/targets/locations");
        locations.MapGet("/", ListLocationsAsync);
        locations.MapGet("/{locationId:int}", GetLocationAsync);
        locations.MapPut("/{locationId:int}", SaveLocationAsync);
        locations.MapPost("/{locationId:int}/carry-forward", CarryForwardLocationAsync);
    }

    private static async Task<IResult> GetTeamAsync(
        string? period,
        HttpContext context,
        StaffRoleClient client,
        RepTargetStore store,
        TeamPerformanceStore performance,
        CancellationToken cancellationToken,
        bool everywhere = false,
        bool captured = false)
    {
        if (!TryParseOptionalPeriod(period, out TargetPeriod? parsed, out IResult? error))
            return error!;

        if (await StaffAuthorization.ReadRepsAsync(context, client) is not { } reps)
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

        RepTargetSheet sheet = await store.ReadSheetAsync(
            context.GetStaffMember().Id, reps, parsed, everywhere, cancellationToken);
        return Results.Ok(await performance.ReadAsync(sheet, cancellationToken, captured));
    }

    private static async Task<IResult> GetRepsAsync(
        string? period,
        HttpContext context,
        StaffRoleClient client,
        RepTargetStore store,
        CancellationToken cancellationToken,
        bool everywhere = false)
    {
        if (!TryParseOptionalPeriod(period, out TargetPeriod? parsed, out IResult? error))
            return error!;

        if (await StaffAuthorization.ReadRepsAsync(context, client) is not { } reps)
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

        RepTargetSheet sheet = await store.ReadSheetAsync(
            context.GetStaffMember().Id, reps, parsed, everywhere, cancellationToken);
        return Results.Ok(sheet);
    }

    private static async Task<IResult> SaveRepsAsync(
        SaveRepTargetsRequest request,
        HttpContext context,
        StaffRoleClient client,
        RepTargetStore store,
        CancellationToken cancellationToken)
    {
        if (!TargetPeriod.TryParse(request.Period, out TargetPeriod period))
            return ValidationProblems.SingleField(
                nameof(SaveRepTargetsRequest.Period), "Enter a valid period such as 2026-Q4 or 2026-10.");

        if (!TryValidateEntries(request.Targets, out List<RepTargetEntry> entries, out IResult? error))
            return error!;

        if (await StaffAuthorization.ReadRepsAsync(context, client) is not { } reps)
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

        SavedRepTargets? saved = await store.SaveAsync(
            context.GetStaffMember().Id, reps, period, entries, cancellationToken);
        return saved is null ? Results.NotFound() : Results.Ok(saved);
    }

    private static async Task<IResult> CarryForwardRepsAsync(
        CarryForwardRepTargetsRequest request,
        HttpContext context,
        StaffRoleClient client,
        RepTargetStore store,
        CancellationToken cancellationToken)
    {
        if (!TargetPeriod.TryParse(request.Period, out TargetPeriod period))
            return ValidationProblems.SingleField(
                nameof(CarryForwardRepTargetsRequest.Period), "Enter a valid period such as 2026-Q4 or 2026-10.");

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

    private static async Task<IResult> GetRangesAsync(
        string? period,
        HttpContext context,
        StaffRoleClient client,
        RepRangeTargetStore store,
        CancellationToken cancellationToken,
        int? rangeId = null,
        bool everywhere = false)
    {
        if (!TryParseOptionalPeriod(period, out TargetPeriod? parsed, out IResult? error))
            return error!;

        if (await StaffAuthorization.ReadRepsAsync(context, client) is not { } reps)
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

        RepRangeTargetSheet? sheet = await store.ReadSheetAsync(
            context.GetStaffMember().Id, reps, rangeId, parsed, everywhere, cancellationToken);
        return sheet is null ? Results.NotFound() : Results.Ok(sheet);
    }

    private static async Task<IResult> SaveRangesAsync(
        int rangeId,
        SaveRepTargetsRequest request,
        HttpContext context,
        StaffRoleClient client,
        RepRangeTargetStore store,
        CancellationToken cancellationToken)
    {
        if (!TargetPeriod.TryParse(request.Period, out TargetPeriod period))
            return ValidationProblems.SingleField(
                nameof(SaveRepTargetsRequest.Period), "Enter a valid period such as 2026-Q4 or 2026-10.");

        if (!TryValidateEntries(request.Targets, out List<RepTargetEntry> entries, out IResult? error))
            return error!;

        if (await StaffAuthorization.ReadRepsAsync(context, client) is not { } reps)
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

        SaveRepRangeResult result = await store.SaveAsync(
            context.GetStaffMember().Id, reps, rangeId, period, entries, cancellationToken);
        return result.Status switch
        {
            SaveRepRangeStatus.Saved => Results.Ok(result.Saved),
            SaveRepRangeStatus.ArchivedRange =>
                Results.Conflict(new { detail = "This Range is archived, so its targets cannot be edited." }),
            _ => Results.NotFound()
        };
    }

    private static async Task<IResult> CarryForwardRangesAsync(
        int rangeId,
        CarryForwardRepTargetsRequest request,
        HttpContext context,
        StaffRoleClient client,
        RepRangeTargetStore store,
        CancellationToken cancellationToken)
    {
        if (!TargetPeriod.TryParse(request.Period, out TargetPeriod period))
            return ValidationProblems.SingleField(
                nameof(CarryForwardRepTargetsRequest.Period), "Enter a valid period such as 2026-Q4 or 2026-10.");

        if (await StaffAuthorization.ReadRepsAsync(context, client) is not { } reps)
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

        CarryForwardRangeResult result = await store.CarryForwardAsync(
            context.GetStaffMember().Id, reps, rangeId, period, request.RepIds, request.Everywhere, cancellationToken);
        return result.Status switch
        {
            CarryForwardRangeStatus.Copied => Results.Ok(new CarriedForwardRepTargets(
                result.FromPeriodCode!, result.FromPeriodTitle!, result.CopiedCount)),
            CarryForwardRangeStatus.ArchivedRange =>
                Results.Conflict(new { detail = "This Range is archived, so its targets cannot be edited." }),
            CarryForwardRangeStatus.NoPriorTargets =>
                Results.Conflict(new { detail = "The previous period has no targets for this Range to carry forward." }),
            _ => Results.NotFound()
        };
    }

    private static async Task<IResult> ListLocationsAsync(
        string? period,
        string? search,
        HttpContext context,
        LocationTargetStore store,
        CancellationToken cancellationToken,
        bool everywhere = false,
        bool onlyTargeted = false,
        int? after = null)
    {
        if (!TryParseOptionalPeriod(period, out TargetPeriod? parsed, out IResult? error))
            return error!;

        LocationTargetPage? page = await store.ListAsync(
            context.GetStaffMember().Id, parsed, search, everywhere, onlyTargeted, after, cancellationToken);
        return page is null ? Results.NotFound() : Results.Ok(page);
    }

    private static async Task<IResult> GetLocationAsync(
        int locationId,
        LocationTargetStore store,
        CancellationToken cancellationToken,
        string? period = null)
    {
        if (!TryParseOptionalPeriod(period, out TargetPeriod? parsed, out IResult? error))
            return error!;

        LocationTargetDetails? details = await store.ReadAsync(locationId, parsed, cancellationToken);
        return details is null ? Results.NotFound() : Results.Ok(details);
    }

    private static async Task<IResult> SaveLocationAsync(
        int locationId,
        SaveLocationTargetsRequest request,
        HttpContext context,
        LocationTargetStore store,
        CancellationToken cancellationToken)
    {
        if (!TargetPeriod.TryParse(request.Period, out TargetPeriod period))
            return ValidationProblems.SingleField(
                nameof(SaveLocationTargetsRequest.Period), "Enter a valid period such as 2026-Q4 or 2026-10.");

        if (request.Targets is null)
            return ValidationProblems.SingleField(
                nameof(SaveLocationTargetsRequest.Targets), "Send at least the list of locations to update.");

        var errors = new Dictionary<string, string[]>();
        var seen = new HashSet<int>();
        var entries = new List<LocationTargetEntry>(request.Targets.Count);
        for (int i = 0; i < request.Targets.Count; i++)
        {
            LocationTargetInput input = request.Targets[i];
            if (input.LocationId is not { } id || id <= 0)
            {
                errors[$"Targets[{i}].LocationId"] = ["Location id is required."];
                continue;
            }

            if (!seen.Add(id))
            {
                errors[$"Targets[{i}].LocationId"] = ["Each location may appear only once."];
                continue;
            }

            ValidateAmounts($"Targets[{i}]", input.ValueTarget, input.UnitsTarget, errors);
            entries.Add(new LocationTargetEntry(id, input.ValueTarget, input.UnitsTarget));
        }

        if (errors.Count > 0)
            return Results.ValidationProblem(errors);

        SaveLocationTargetsResult result = await store.SaveAsync(
            context.GetStaffMember().Id, locationId, period, entries, cancellationToken);
        return result.Status switch
        {
            SaveLocationTargetsStatus.Saved => Results.Ok(result.Saved),
            SaveLocationTargetsStatus.LocationClosed =>
                Results.Conflict(new { detail = "This Location is closed for good, so its targets cannot be edited." }),
            SaveLocationTargetsStatus.InvalidMemberLocation =>
                ValidationProblems.SingleField(
                    nameof(SaveLocationTargetsRequest.Targets), "Only this Location and its open branches may be updated here."),
            _ => Results.NotFound()
        };
    }

    private static async Task<IResult> CarryForwardLocationAsync(
        int locationId,
        CarryForwardLocationTargetsRequest request,
        HttpContext context,
        LocationTargetStore store,
        CancellationToken cancellationToken)
    {
        if (!TargetPeriod.TryParse(request.Period, out TargetPeriod period))
            return ValidationProblems.SingleField(
                nameof(CarryForwardLocationTargetsRequest.Period), "Enter a valid period such as 2026-Q4 or 2026-10.");

        CarryForwardLocationResult result = await store.CarryForwardAsync(
            context.GetStaffMember().Id, locationId, period, cancellationToken);
        return result.Status switch
        {
            CarryForwardLocationStatus.Copied => Results.Ok(new CarriedForwardRepTargets(
                result.FromPeriodCode!, result.FromPeriodTitle!, result.CopiedCount)),
            CarryForwardLocationStatus.LocationClosed =>
                Results.Conflict(new { detail = "This Location is closed for good, so its targets cannot be edited." }),
            CarryForwardLocationStatus.NoPriorTargets =>
                Results.Conflict(new { detail = "The previous period has no targets for this Location or chain to carry forward." }),
            _ => Results.NotFound()
        };
    }

    private static void ValidateAmounts(
        string prefix, decimal? valueTarget, decimal? unitsTarget, Dictionary<string, string[]> errors)
    {
        if (valueTarget is { } value && !TargetRules.IsValidValueTarget(value))
            errors[$"{prefix}.ValueTarget"] =
                [$"Enter an amount above zero and up to {TargetRules.MaxValueTarget:N2}, with at most 2 decimal places, or leave blank."];

        if (unitsTarget is { } units && !TargetRules.IsValidUnitsTarget(units))
            errors[$"{prefix}.UnitsTarget"] =
                [$"Enter a quantity above zero and up to {TargetRules.MaxUnitsTarget:0}, with at most {Quantities.MaxDecimals} decimal places, or leave blank."];
    }

    private static async Task<IResult> GetRepPerformanceAsync(
        HttpContext context,
        RepPerformanceStore store,
        CancellationToken cancellationToken,
        string? period = null)
    {
        if (!TryParseOptionalPeriod(period, out TargetPeriod? parsed, out IResult? error))
            return error!;

        return Results.Ok(await store.ReadAsync(context.GetStaffMember().Id, parsed, cancellationToken));
    }

    private static bool TryParseOptionalPeriod(string? period, out TargetPeriod? parsed, out IResult? error)
    {
        parsed = null;
        error = null;
        if (string.IsNullOrWhiteSpace(period))
            return true;

        if (!TargetPeriod.TryParse(period, out TargetPeriod value))
        {
            error = ValidationProblems.SingleField(nameof(period), "Enter a valid period such as 2026-Q4 or 2026-10.");
            return false;
        }

        parsed = value;
        return true;
    }

    private static bool TryValidateEntries(
        IReadOnlyList<RepTargetInput>? targets, out List<RepTargetEntry> entries, out IResult? error)
    {
        entries = [];
        error = null;
        if (targets is null)
        {
            error = ValidationProblems.SingleField(
                nameof(SaveRepTargetsRequest.Targets), "Send at least the list of reps to update.");
            return false;
        }

        var errors = new Dictionary<string, string[]>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        entries = new List<RepTargetEntry>(targets.Count);
        for (int i = 0; i < targets.Count; i++)
        {
            RepTargetInput input = targets[i];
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

            ValidateAmounts($"Targets[{i}]", input.ValueTarget, input.UnitsTarget, errors);
            entries.Add(new RepTargetEntry(input.RepId, input.ValueTarget, input.UnitsTarget));
        }

        if (errors.Count > 0)
        {
            error = Results.ValidationProblem(errors);
            return false;
        }

        return true;
    }
}
