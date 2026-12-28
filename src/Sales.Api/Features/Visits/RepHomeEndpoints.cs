using System.Security.Claims;
using Sales.Api.Features.Directory;
using Sales.Api.Features.SelfService;

namespace Sales.Api.Features.Visits;

/// <summary>Visits service registration and the endpoints behind a rep's Home page and planner.</summary>
internal static class RepHomeEndpoints
{
    public static IServiceCollection AddVisitsFeature(this IServiceCollection services)
    {
        services.AddSingleton<BusinessCalendar>();
        services.AddOptions<OrderCutOffOptions>().BindConfiguration(OrderCutOffOptions.SectionName).ValidateOnStart();
        services.AddSingleton<OrderCutOff>();
        services.AddOptions<OnlineOrderOptions>().BindConfiguration(OnlineOrderOptions.SectionName).ValidateOnStart();
        services.AddScoped<OrderAcceptanceStore>();
        services.AddScoped<OrderHoldStore>();
        services.AddHostedService<OrderAcceptanceService>();
        services.AddScoped<HeadOfficeOrderStore>();
        services.AddScoped<DespatchStore>();
        services.AddScoped<RepHomeStore>();
        services.AddScoped<NotSuppliedStore>();
        services.AddScoped<PlannerStore>();
        services.AddScoped<CycleEndStore>();
        services.AddScoped<VisitScheduleStore>();
        services.AddScoped<PlannedAbsenceStore>();
        services.AddScoped<AbsenceVisitStore>();
        services.AddScoped<TeamCoverStore>();
        services.AddScoped<TeamVisitStore>();
        services.AddScoped<ScheduleConflictStore>();
        services.AddScoped<CampaignStore>();
        services.AddScoped<CampaignChangeStore>();
        services.AddScoped<OneOffStore>();
        services.AddScoped<DueReasonTypeStore>();
        services.AddScoped<ChainStore>();
        services.AddScoped<MultiBranchOrderStore>();
        services.AddScoped<BuyerBranchOrderStore>();
        services.AddScoped<RangeProposalStore>();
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

    /// <param name="CycleDecisions">How many visits in the Cycle End Digest wait for a decision.</param>
    private sealed record RepHome(
        RepDay Today,
        IReadOnlyList<UpcomingVisit> Upcoming,
        IReadOnlyList<NotSuppliedOrder> NotSupplied,
        IReadOnlyList<CoveredVisit> Covering,
        IReadOnlyList<LeftVisit> Left,
        int CycleDecisions);

    private sealed record ChangedOrder(int Id);

    /// <param name="From">The day that the visit is moved from, or null when it still needs a day.</param>
    /// <param name="Day">The day to visit on, or null to only take the visit off its day.</param>
    /// <param name="IsLateConfirmed">Whether the rep knows that the day is after the deadline.</param>
    /// <param name="OneOffId">The single one-off to move, or null for the location's other visits.</param>
    private sealed record SetVisitDay(DateOnly? From, DateOnly? Day, bool IsLateConfirmed, int? OneOffId);

    /// <param name="Day">The day that the visit is on.</param>
    /// <param name="Minutes">Null for what the visit takes unless the rep says so.</param>
    /// <param name="OneOffId">The single one-off to change, or null for the location's other visits.</param>
    private sealed record SetVisitDuration(DateOnly? Day, int? Minutes, int? OneOffId);

    /// <param name="DueBy">The deadline that the rep must confirm to be late for, or null when the day was saved.</param>
    /// <param name="TownId">The location's town, when the day was saved.</param>
    /// <param name="Campaigns">Those that the rep would be late for.</param>
    /// <param name="OneOff">The single one-off that the rep would be late for, or null.</param>
    private sealed record ScheduledVisit(
        string Location, DateOnly? DueBy, int? TownId, IReadOnlyList<CampaignSummary> Campaigns, OneOffSummary? OneOff);

    /// <param name="Day">The day that the caller saw, which has to be today still.</param>
    /// <param name="BeforeId">The location to visit right after this one, or null to visit this one last.</param>
    /// <param name="OneOffId">The single one-off to move, or null for the location's other visits.</param>
    /// <param name="BeforeOneOffId">The single one-off there to visit right after this one, or null for its other visits.</param>
    private sealed record SetVisitSequence(DateOnly? Day, int? BeforeId, int? OneOffId, int? BeforeOneOffId);

    public static void MapRepHomeEndpoints(this RouteGroupBuilder rep)
    {
        rep.MapGet("/home", ReadAsync);
        rep.MapPut("/home/visits/{locationId:int}/sequence", MoveInSequenceAsync);
        rep.MapGet("/planner", ReadPlannerAsync);
        rep.MapPut("/planner/locations/{locationId:int}/day", ScheduleAsync);
        rep.MapPut("/planner/locations/{locationId:int}/duration", SetDurationAsync);
        RouteGroupBuilder told = rep.MapGroup("/locations/{locationId:int}/orders/{orderId:int}/told");
        told.MapPut("/", TellAsync);
        told.MapDelete("/", UndoAsync);
    }

    // The caller is the only rep whose home can be asked for.
    private static async Task<IResult> ReadAsync(
        ClaimsPrincipal user,
        RepHomeStore home,
        NotSuppliedStore notSupplied,
        CycleEndStore cycleEnd,
        CancellationToken cancellationToken)
    {
        string repId = user.FindFirstValue("sub")!;
        return Results.Ok(new RepHome(
            await home.ReadTodayAsync(repId, cancellationToken),
            await home.ReadUpcomingAsync(repId, cancellationToken),
            await notSupplied.ReadAsync(repId, cancellationToken),
            await home.ReadCoveringAsync(repId, cancellationToken),
            await home.ReadLeftAsync(repId, cancellationToken),
            await cycleEnd.CountWaitingAsync(repId, cancellationToken)));
    }

    /// <summary>Answers 409 when either location is not one of the caller's visits for today any more.</summary>
    private static async Task<IResult> MoveInSequenceAsync(
        int locationId,
        SetVisitSequence request,
        ClaimsPrincipal user,
        VisitScheduleStore store,
        CancellationToken cancellationToken)
    {
        if (request.Day is not { } day)
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                [nameof(request.Day)] = ["Give the day of the visits."]
            });
        return await store.MoveInSequenceAsync(
            new VisitStop(locationId, request.OneOffId),
            user.FindFirstValue("sub")!,
            day,
            request.BeforeId is { } beforeId ? new VisitStop(beforeId, request.BeforeOneOffId) : null,
            cancellationToken) is { } moved
            ? Results.Ok(moved)
            : Results.Conflict();
    }

    /// <param name="week">Any day of the week to read, or null for this week.</param>
    private static async Task<IResult> ReadPlannerAsync(
        DateOnly? week,
        ClaimsPrincipal user,
        PlannerStore planner,
        ScheduleConflictStore conflicts,
        CancellationToken cancellationToken)
    {
        string repId = user.FindFirstValue("sub")!;
        RepPlanner read = await planner.ReadAsync(repId, week, cancellationToken: cancellationToken);
        return Results.Ok(read with { Conflicts = await conflicts.ListOpenAsync(repId, cancellationToken) });
    }

    /// <summary>Answers 409 when the visit is not on the day that the caller saw, or is not theirs to make any more.</summary>
    private static async Task<IResult> ScheduleAsync(
        int locationId,
        SetVisitDay request,
        ClaimsPrincipal user,
        VisitScheduleStore store,
        CancellationToken cancellationToken) =>
        Describe(await store.SetDayAsync(
            locationId,
            user.FindFirstValue("sub")!,
            request.From,
            request.Day,
            request.IsLateConfirmed,
            request.OneOffId,
            cancellationToken));

    /// <summary>Answers 409 when no visit is on that day any more.</summary>
    private static async Task<IResult> SetDurationAsync(
        int locationId,
        SetVisitDuration request,
        ClaimsPrincipal user,
        VisitScheduleStore store,
        CancellationToken cancellationToken)
    {
        if (request.Day is not { } day)
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                [nameof(request.Day)] = ["Give the day that the visit is on."]
            });
        return LocationProfileEndpoints.CheckVisits(everyWeeks: null, request.Minutes) ??
            Describe(await store.SetDurationAsync(
                locationId, user.FindFirstValue("sub")!, day, request.Minutes, request.OneOffId, cancellationToken));
    }

    private static IResult Describe(ScheduleVisitResult result) =>
        result.Status switch
        {
            ScheduleVisitStatus.Saved or ScheduleVisitStatus.Late =>
                Results.Ok(new ScheduledVisit(
                    result.Location!, result.DueBy, result.TownId, result.Campaigns ?? [], result.OneOff)),
            ScheduleVisitStatus.NotFound => Results.NotFound(),
            ScheduleVisitStatus.NotAllowed => Results.ValidationProblem(
                new Dictionary<string, string[]> { [nameof(SetVisitDay.Day)] = [result.Problem!] }),
            _ => Results.Conflict()
        };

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
