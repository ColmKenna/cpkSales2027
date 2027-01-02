using System.Globalization;
using Microsoft.AspNetCore.WebUtilities;

namespace Sales.Web.Services;

public sealed class ManagerClient(HttpClient httpClient, ILogger<ManagerClient> logger)
{
    private const string PermissionsPath = "/api/v1/staff/manager/restriction-permissions";
    private const string AssignedRangesPath = "/api/v1/staff/manager/assigned-ranges";
    private const string AllowancesPath = "/api/v1/staff/manager/allowances";
    private const string WorkingDaysPath = "/api/v1/staff/manager/working-days";
    private const string AbsencesPath = "/api/v1/staff/manager/absences";
    private const string TeamCoversPath = "/api/v1/staff/manager/team-covers";
    private const string TeamVisitsPath = "/api/v1/staff/manager/visits";
    private const string CampaignsPath = "/api/v1/staff/manager/campaigns";
    private const string ReasonTypesPath = "/api/v1/staff/manager/due-reason-types";
    private const string RepTargetsPath = "/api/v1/staff/manager/targets/reps";
    private const string RepRangeTargetsPath = "/api/v1/staff/manager/targets/ranges";
    private const string LocationTargetsPath = "/api/v1/staff/manager/targets/locations";
    private const string TerritoriesPath = "/api/v1/staff/manager/territories";
    private const string TransfersPath = $"{TerritoriesPath}/transfers";
    private const string BatchesPath = $"{TerritoriesPath}/batches";
    private const string UnassignedPath = $"{TerritoriesPath}/unassigned";
    private const string RepsPath = $"{TerritoriesPath}/reps";
    private const string AreaPath = "/api/v1/staff/manager/area";
    private const string SpecialistsPath = $"{TerritoriesPath}/specialists";

    private readonly SalesApiSender _sender = new(httpClient, logger);

    internal Task<ApiCallResult<RepPermissionsDto[]>> GetRepPermissionsAsync(CancellationToken cancellationToken) =>
        _sender.GetAsync<RepPermissionsDto[]>(PermissionsPath, cancellationToken);

    internal Task<ApiCallResult<RepPermissionDetailsDto>> GetRepPermissionsAsync(
        string repId, CancellationToken cancellationToken) =>
        _sender.GetAsync<RepPermissionDetailsDto>(RepPermissionsPath(repId), cancellationToken);

    /// <summary>Grants a rep permission for a restriction group, or removes it.</summary>
    internal Task<ApiCallResult<PermissionChangeDto>> SetRepPermissionAsync(
        string repId, int groupId, bool isGranted, CancellationToken cancellationToken)
    {
        string path = string.Create(CultureInfo.InvariantCulture, $"{RepPermissionsPath(repId)}/{groupId}");
        return isGranted
            ? _sender.PutAsync<PermissionChangeDto>(path, cancellationToken)
            : _sender.DeleteAsync<PermissionChangeDto>(path, cancellationToken);
    }

    /// <summary>Reads every current rep with the Ranges that their Order Pad opens with.</summary>
    internal Task<ApiCallResult<RepRangesDto[]>> GetRepRangesAsync(CancellationToken cancellationToken) =>
        _sender.GetAsync<RepRangesDto[]>(AssignedRangesPath, cancellationToken);

    internal Task<ApiCallResult<RepRangeDetailsDto>> GetRepRangesAsync(string repId, CancellationToken cancellationToken) =>
        _sender.GetAsync<RepRangeDetailsDto>(AssignedRangesPathOf(repId), cancellationToken);

    /// <summary>
    ///     Replaces all of a rep's Ranges. Answers 409 when they are not the ones in <paramref name="replaces" />, or when a
    ///     Range that is new to the rep is not active.
    /// </summary>
    internal Task<ApiCallResult<RepRangeDetailsDto>> SetRepRangesAsync(
        string repId, int[] rangeIds, int[] replaces, CancellationToken cancellationToken) =>
        _sender.PutJsonAsync<RepRangeDetailsDto>(
            AssignedRangesPathOf(repId), new { rangeIds, replaces }, cancellationToken);

    /// <summary>Reads every current rep with how far they may lower prices and what they may give free of charge.</summary>
    internal Task<ApiCallResult<RepAllowanceDto[]>> GetRepAllowancesAsync(CancellationToken cancellationToken) =>
        _sender.GetAsync<RepAllowanceDto[]>(AllowancesPath, cancellationToken);

    internal Task<ApiCallResult<RepAllowanceDto>> SetRepAllowanceAsync(
        string repId, decimal percent, int freePerMonth, CancellationToken cancellationToken) =>
        _sender.PutJsonAsync<RepAllowanceDto>(
            $"{AllowancesPath}/{Uri.EscapeDataString(repId)}", new { percent, freePerMonth }, cancellationToken);

    /// <summary>Reads every current rep with how much fits in their day.</summary>
    internal Task<ApiCallResult<RepWorkingDayDto[]>> GetRepWorkingDaysAsync(CancellationToken cancellationToken) =>
        _sender.GetAsync<RepWorkingDayDto[]>(WorkingDaysPath, cancellationToken);

    internal Task<ApiCallResult<RepWorkingDayDto>> SetRepWorkingDayAsync(
        string repId, int minutes, int travelMinutes, CancellationToken cancellationToken) =>
        _sender.PutJsonAsync<RepWorkingDayDto>(
            $"{WorkingDaysPath}/{Uri.EscapeDataString(repId)}", new { minutes, travelMinutes }, cancellationToken);

    internal Task<ApiCallResult<TeamPerformanceDto>> GetTeamPerformanceAsync(
        string? period, bool everywhere, bool captured, CancellationToken cancellationToken) =>
        _sender.GetAsync<TeamPerformanceDto>(
            QueryHelpers.AddQueryString("/api/v1/staff/manager/performance", new Dictionary<string, string?>
            {
                ["captured"] = captured ? "true" : null,
                ["period"] = string.IsNullOrWhiteSpace(period) ? null : period,
                ["everywhere"] = everywhere ? "true" : null
            }),
            cancellationToken);

    /// <summary>Reads rep targets for a quarter or month, with prior-period values for carry-forward.</summary>
    internal Task<ApiCallResult<RepTargetSheetDto>> GetRepTargetsAsync(
        string? period, bool everywhere, CancellationToken cancellationToken) =>
        _sender.GetAsync<RepTargetSheetDto>(
            QueryHelpers.AddQueryString(RepTargetsPath, new Dictionary<string, string?>
            {
                ["period"] = string.IsNullOrWhiteSpace(period) ? null : period,
                ["everywhere"] = everywhere ? "true" : null
            }),
            cancellationToken);

    /// <summary>Saves value and/or unit targets for the listed reps in one period. Blank clears any existing target.</summary>
    internal Task<ApiCallResult<SavedRepTargetsDto>> SaveRepTargetsAsync(
        string period, IReadOnlyList<SaveRepTargetRowDto> targets, CancellationToken cancellationToken) =>
        _sender.PutJsonAsync<SavedRepTargetsDto>(RepTargetsPath, new { period, targets }, cancellationToken);

    /// <summary>Carries forward the previous period's targets onto the requested period.</summary>
    internal Task<ApiCallResult<CarriedForwardRepTargetsDto>> CarryForwardRepTargetsAsync(
        string period, IReadOnlyList<string> repIds, bool everywhere, CancellationToken cancellationToken) =>
        _sender.PostJsonAsync<CarriedForwardRepTargetsDto>(
            $"{RepTargetsPath}/carry-forward", new { period, repIds, everywhere }, cancellationToken);

    /// <summary>Reads rep targets for a ProductRange and period, with prior-period values for carry-forward.</summary>
    internal Task<ApiCallResult<RepRangeTargetSheetDto>> GetRepRangeTargetsAsync(
        int? rangeId, string? period, bool everywhere, CancellationToken cancellationToken) =>
        _sender.GetAsync<RepRangeTargetSheetDto>(
            QueryHelpers.AddQueryString(RepRangeTargetsPath, new Dictionary<string, string?>
            {
                ["rangeId"] = rangeId?.ToString(CultureInfo.InvariantCulture),
                ["period"] = string.IsNullOrWhiteSpace(period) ? null : period,
                ["everywhere"] = everywhere ? "true" : null
            }),
            cancellationToken);

    /// <summary>Saves value and/or unit targets for a ProductRange and period. Blank clears any existing target.</summary>
    internal Task<ApiCallResult<SavedRepRangeTargetsDto>> SaveRepRangeTargetsAsync(
        int rangeId, string period, IReadOnlyList<SaveRepTargetRowDto> targets, CancellationToken cancellationToken) =>
        _sender.PutJsonAsync<SavedRepRangeTargetsDto>(
            string.Create(CultureInfo.InvariantCulture, $"{RepRangeTargetsPath}/{rangeId}"),
            new { period, targets },
            cancellationToken);

    /// <summary>Carries forward the previous period's targets for a ProductRange.</summary>
    internal Task<ApiCallResult<CarriedForwardRepTargetsDto>> CarryForwardRepRangeTargetsAsync(
        int rangeId, string period, IReadOnlyList<string> repIds, bool everywhere, CancellationToken cancellationToken) =>
        _sender.PostJsonAsync<CarriedForwardRepTargetsDto>(
            string.Create(CultureInfo.InvariantCulture, $"{RepRangeTargetsPath}/{rangeId}/carry-forward"),
            new { period, repIds, everywhere },
            cancellationToken);

    /// <summary>Lists open non-prospect Locations with their own target or Chain Roll-up for a period.</summary>
    internal Task<ApiCallResult<LocationTargetPageDto>> GetLocationTargetsAsync(
        string? period, string? search, bool everywhere, bool onlyTargeted, int? after, CancellationToken cancellationToken) =>
        _sender.GetAsync<LocationTargetPageDto>(
            QueryHelpers.AddQueryString(LocationTargetsPath, new Dictionary<string, string?>
            {
                ["period"] = string.IsNullOrWhiteSpace(period) ? null : period,
                ["search"] = string.IsNullOrWhiteSpace(search) ? null : search.Trim(),
                ["everywhere"] = everywhere ? "true" : null,
                ["onlyTargeted"] = onlyTargeted ? "true" : null,
                ["after"] = after?.ToString(CultureInfo.InvariantCulture)
            }),
            cancellationToken);

    /// <summary>Reads one non-prospect Location's targets and, if it is a Master Location, its branches and Chain Roll-up.</summary>
    internal Task<ApiCallResult<LocationTargetDetailsDto>> GetLocationTargetDetailsAsync(
        int locationId, string? period, CancellationToken cancellationToken) =>
        _sender.GetAsync<LocationTargetDetailsDto>(
            QueryHelpers.AddQueryString(
                string.Create(CultureInfo.InvariantCulture, $"{LocationTargetsPath}/{locationId}"),
                new Dictionary<string, string?>
                {
                    ["period"] = string.IsNullOrWhiteSpace(period) ? null : period
                }),
            cancellationToken);

    /// <summary>Saves Location Targets for a Location and/or its open branches. Blank clears any existing target.</summary>
    internal Task<ApiCallResult<SavedLocationTargetsDto>> SaveLocationTargetsAsync(
        int locationId, string period, IReadOnlyList<SaveLocationTargetRowDto> targets, CancellationToken cancellationToken) =>
        _sender.PutJsonAsync<SavedLocationTargetsDto>(
            string.Create(CultureInfo.InvariantCulture, $"{LocationTargetsPath}/{locationId}"),
            new { period, targets },
            cancellationToken);

    /// <summary>Carries forward the previous period's targets for a Location or Master chain.</summary>
    internal Task<ApiCallResult<CarriedForwardRepTargetsDto>> CarryForwardLocationTargetsAsync(
        int locationId, string period, CancellationToken cancellationToken) =>
        _sender.PostJsonAsync<CarriedForwardRepTargetsDto>(
            string.Create(CultureInfo.InvariantCulture, $"{LocationTargetsPath}/{locationId}/carry-forward"),
            new { period },
            cancellationToken);

    /// <summary>Reads which of the manager's reps cover for another team, because another manager decided so.</summary>
    internal Task<ApiCallResult<TeamCoversDto>> GetTeamCoversAsync(CancellationToken cancellationToken) =>
        _sender.GetAsync<TeamCoversDto>(TeamCoversPath, cancellationToken);

    /// <summary>Reads what needs attention in the visits, for each rep or for each region.</summary>
    /// <param name="everywhere">Whether to count what is outside the manager's area too.</param>
    internal Task<ApiCallResult<TeamVisitOverviewDto>> GetTeamVisitsAsync(
        bool byRegion, bool everywhere, CancellationToken cancellationToken) =>
        _sender.GetAsync<TeamVisitOverviewDto>(
            QueryHelpers.AddQueryString(TeamVisitsPath, new Dictionary<string, string?>
            {
                ["byRegion"] = byRegion ? "true" : null, ["everywhere"] = everywhere ? "true" : null
            }),
            cancellationToken);

    /// <summary>Reads which moves that reps made on their tablets were overtaken by a change at the office.</summary>
    /// <param name="page">Which page of those that are settled, from 1.</param>
    internal Task<ApiCallResult<ScheduleConflictListDto>> GetScheduleConflictsAsync(
        bool everywhere, int page, CancellationToken cancellationToken) =>
        _sender.GetAsync<ScheduleConflictListDto>(
            QueryHelpers.AddQueryString($"{TeamVisitsPath}/conflicts", new Dictionary<string, string?>
            {
                ["everywhere"] = everywhere ? "true" : null, ["page"] = page.ToString(CultureInfo.InvariantCulture)
            }),
            cancellationToken);

    /// <summary>Reads what is behind one line of that. Without a rep and a region, that is the line for no rep.</summary>
    internal Task<ApiCallResult<TeamVisitDetailsDto>> GetTeamVisitDetailsAsync(
        string? repId, int? regionId, bool everywhere, CancellationToken cancellationToken) =>
        _sender.GetAsync<TeamVisitDetailsDto>(
            QueryHelpers.AddQueryString($"{TeamVisitsPath}/details", new Dictionary<string, string?>
            {
                ["repId"] = repId,
                ["regionId"] = regionId?.ToString(CultureInfo.InvariantCulture),
                ["everywhere"] = everywhere ? "true" : null
            }),
            cancellationToken);

    /// <summary>Reads the locations that a campaign's filter lets through with who can visit each, and what else to choose.</summary>
    internal Task<ApiCallResult<CampaignFormDto>> FindCampaignLocationsAsync(
        CampaignFilterDto filter, CancellationToken cancellationToken) =>
        _sender.GetAsync<CampaignFormDto>(
            QueryHelpers.AddQueryString($"{CampaignsPath}/new", new Dictionary<string, string?>
            {
                ["search"] = filter.Search,
                ["myArea"] = filter.MyArea ? "true" : null,
                ["regionId"] = filter.RegionId?.ToString(CultureInfo.InvariantCulture),
                ["countyId"] = filter.CountyId?.ToString(CultureInfo.InvariantCulture),
                ["profileId"] = filter.ProfileId?.ToString(CultureInfo.InvariantCulture),
                ["typeId"] = filter.TypeId?.ToString(CultureInfo.InvariantCulture),
                ["brandId"] = filter.BrandId?.ToString(CultureInfo.InvariantCulture)
            }),
            cancellationToken);

    /// <summary>Creates a campaign, or nothing when its locations or their reps have changed: a conflict.</summary>
    internal Task<ApiCallResult<SavedCampaignDto>> CreateCampaignAsync(
        NewCampaignDto campaign, CancellationToken cancellationToken) =>
        _sender.PostJsonAsync<SavedCampaignDto>(CampaignsPath, campaign, cancellationToken);

    /// <summary>Reads the campaigns, latest first.</summary>
    internal Task<ApiCallResult<CampaignPageDto>> GetCampaignsAsync(int? after, CancellationToken cancellationToken) =>
        _sender.GetAfterAsync<CampaignPageDto>(
            CampaignsPath, after?.ToString(CultureInfo.InvariantCulture), cancellationToken);

    internal Task<ApiCallResult<CampaignDetailsDto>> GetCampaignAsync(int id, CancellationToken cancellationToken) =>
        _sender.GetAsync<CampaignDetailsDto>(
            string.Create(CultureInfo.InvariantCulture, $"{CampaignsPath}/{id}"), cancellationToken);

    /// <summary>Gives a campaign's open visits a later due date. A conflict when the campaign has changed.</summary>
    /// <param name="seen">The due date that the manager saw.</param>
    internal Task<ApiCallResult<ExtendedVisitsDto>> ExtendCampaignAsync(
        int id, DateOnly seen, DateOnly endsOn, CancellationToken cancellationToken) =>
        _sender.PutJsonAsync<ExtendedVisitsDto>(
            string.Create(CultureInfo.InvariantCulture, $"{CampaignsPath}/{id}/deadline"),
            new { seen, endsOn },
            cancellationToken);

    internal Task<ApiCallResult<CancelledVisitsDto>> CancelCampaignVisitsAsync(
        int id, IReadOnlyCollection<int> visitIds, CancellationToken cancellationToken) =>
        _sender.PostJsonAsync<CancelledVisitsDto>(
            string.Create(CultureInfo.InvariantCulture, $"{CampaignsPath}/{id}/cancelled-visits"),
            new { visitIds },
            cancellationToken);

    /// <summary>Reads the Due Reason Types by name, with those that are archived.</summary>
    internal Task<ApiCallResult<MaintainedReasonTypeDto[]>> GetReasonTypesAsync(CancellationToken cancellationToken) =>
        _sender.GetAsync<MaintainedReasonTypeDto[]>(ReasonTypesPath, cancellationToken);

    /// <summary>Adds a type, or changes the one with the id. A conflict when another has the name.</summary>
    internal Task<ApiCallResult<MaintainedReasonTypeDto>> SaveReasonTypeAsync(
        int? id, string name, string icon, string colour, CancellationToken cancellationToken)
    {
        var type = new { name, icon, colour };
        return id is { } typeId
            ? _sender.PutJsonAsync<MaintainedReasonTypeDto>(ReasonTypePath(typeId), type, cancellationToken)
            : _sender.PostJsonAsync<MaintainedReasonTypeDto>(ReasonTypesPath, type, cancellationToken);
    }

    internal Task<ApiCallResult<MaintainedReasonTypeDto>> SetReasonTypeArchivedAsync(
        int id, bool isArchived, CancellationToken cancellationToken) =>
        _sender.PutJsonAsync<MaintainedReasonTypeDto>(
            $"{ReasonTypePath(id)}/archived", new { isArchived }, cancellationToken);

    /// <summary>Reads every current rep, and the absences that have not ended.</summary>
    internal Task<ApiCallResult<AbsencePageDto>> GetAbsencesAsync(CancellationToken cancellationToken) =>
        _sender.GetAsync<AbsencePageDto>(AbsencesPath, cancellationToken);

    /// <param name="extended">What to extend the absences that overlap to, as the manager saw it. Null at first.</param>
    internal Task<ApiCallResult<RecordedAbsenceDto>> RecordAbsenceAsync(
        string repId, AbsentDaysDto days, AbsentDaysDto? extended, CancellationToken cancellationToken) =>
        _sender.PostJsonAsync<RecordedAbsenceDto>(
            AbsencesPath,
            new { repId, days.StartsOn, days.EndsOn, days.MinutesOff, extended },
            cancellationToken);

    /// <param name="seen">The days that the manager saw.</param>
    internal Task<ApiCallResult<EndedAbsenceDto>> EndAbsenceAsync(
        int id, AbsentDaysDto seen, CancellationToken cancellationToken) =>
        _sender.DeleteAsync<EndedAbsenceDto>(
            QueryHelpers.AddQueryString(
                string.Create(CultureInfo.InvariantCulture, $"{AbsencesPath}/{id}"),
                new Dictionary<string, string?>
                {
                    ["startsOn"] = seen.StartsOn.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    ["endsOn"] = seen.EndsOn.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    ["minutesOff"] = seen.MinutesOff?.ToString(CultureInfo.InvariantCulture)
                }),
            cancellationToken);

    /// <summary>Reads the visits that an absence affects, and the reps who can cover them.</summary>
    internal Task<ApiCallResult<AbsenceVisitPageDto>> GetAbsenceVisitsAsync(
        int absenceId, CancellationToken cancellationToken) =>
        _sender.GetAsync<AbsenceVisitPageDto>(AbsenceVisitsPath(absenceId), cancellationToken);

    /// <param name="seen">The days off that the manager saw.</param>
    /// <param name="extendTo">Null to give each visit the due date that is suggested for it.</param>
    /// <param name="onlyUndecided">Whether to leave visits alone that have a decision.</param>
    internal Task<ApiCallResult<DecidedVisitsDto>> DecideAbsenceVisitsAsync(
        int absenceId,
        AbsentDaysDto seen,
        int[] visitIds,
        string decision,
        DateOnly? extendTo,
        string? coveringRepId,
        bool onlyUndecided,
        CancellationToken cancellationToken) =>
        _sender.PutJsonAsync<DecidedVisitsDto>(
            AbsenceVisitsPath(absenceId),
            new
            {
                seen = new { seen.StartsOn, seen.EndsOn, seen.MinutesOff },
                visitIds,
                decision,
                extendTo,
                coveringRepId,
                onlyUndecided
            },
            cancellationToken);

    private static string AbsenceVisitsPath(int absenceId) =>
        string.Create(CultureInfo.InvariantCulture, $"{AbsencesPath}/{absenceId}/visits");

    /// <summary>Reads the regions, a region's counties or a county's towns, with who owns each.</summary>
    internal Task<ApiCallResult<TerritoryPageDto>> GetTerritoriesAsync(
        int? regionId, int? countyId, string? after, CancellationToken cancellationToken) =>
        _sender.GetAsync<TerritoryPageDto>(
            QueryHelpers.AddQueryString(
                TerritoriesPath,
                new Dictionary<string, string?>
                {
                    ["regionId"] = regionId?.ToString(CultureInfo.InvariantCulture),
                    ["countyId"] = countyId?.ToString(CultureInfo.InvariantCulture),
                    ["after"] = after
                }),
            cancellationToken);

    /// <summary>Reads a town's locations, with who owns each.</summary>
    internal Task<ApiCallResult<TerritoryPageDto>> GetTownCoverageAsync(
        int townId, string? after, CancellationToken cancellationToken) =>
        _sender.GetAfterAsync<TerritoryPageDto>(
            string.Create(CultureInfo.InvariantCulture, $"{TerritoriesPath}/towns/{townId}/locations"),
            after,
            cancellationToken);

    /// <summary>Reads who owns a location, why, and every assignment that has reached it.</summary>
    internal Task<ApiCallResult<LocationCoverageDto>> GetLocationCoverageAsync(
        int locationId, CancellationToken cancellationToken) =>
        _sender.GetAsync<LocationCoverageDto>(
            string.Create(CultureInfo.InvariantCulture, $"{TerritoriesPath}/locations/{locationId}/coverage"),
            cancellationToken);

    /// <summary>Reads how often and for how long a location is visited, and what decides that.</summary>
    internal Task<ApiCallResult<VisitPlanDetailsDto>> GetVisitPlanAsync(
        int locationId, CancellationToken cancellationToken) =>
        _sender.GetAsync<VisitPlanDetailsDto>(VisitsPath(locationId), cancellationToken);

    /// <param name="replaces">What the manager was shown. It is a conflict when something else is set now.</param>
    internal Task<ApiCallResult<VisitPlanDto>> SetVisitPlanAsync(
        int locationId, VisitPlanDto plan, VisitPlanDto replaces, CancellationToken cancellationToken) =>
        _sender.PutJsonAsync<VisitPlanDto>(
            VisitsPath(locationId), new { plan.EveryWeeks, plan.Minutes, plan.CycleStart, replaces }, cancellationToken);

    /// <summary>Reads what a manager needs to ask for a one-off visit at a location, with the current reps.</summary>
    internal Task<ApiCallResult<OneOffFormDto>> GetOneOffFormAsync(int locationId, CancellationToken cancellationToken) =>
        _sender.GetAsync<OneOffFormDto>($"{OneOffsPath(locationId)}/new", cancellationToken);

    /// <summary>
    ///     Asks for a one-off visit. Sending it again creates no other. It is a conflict when the location was closed or
    ///     got another Primary Rep since the manager saw it.
    /// </summary>
    internal Task<ApiCallResult<SavedOneOffDto>> CreateOneOffAsync(
        int locationId, NewOneOffDto visit, CancellationToken cancellationToken) =>
        _sender.PostJsonAsync<SavedOneOffDto>(OneOffsPath(locationId), visit, cancellationToken);

    /// <summary>Cancels a one-off visit. Sending it again is safe. It is a conflict when the visit is not open any more.</summary>
    internal Task<ApiCallResult<SavedOneOffDto>> CancelOneOffAsync(
        int locationId, int visitId, CancellationToken cancellationToken) =>
        _sender.DeleteAsync<SavedOneOffDto>(
            string.Create(CultureInfo.InvariantCulture, $"{OneOffsPath(locationId)}/{visitId}"), cancellationToken);

    private static string OneOffsPath(int locationId) =>
        string.Create(CultureInfo.InvariantCulture, $"{TerritoriesPath}/locations/{locationId}/one-offs");

    /// <summary>Reads a place with the current reps, and the impact of assigning one of them if chosen.</summary>
    internal Task<ApiCallResult<AssignmentFormDto>> GetAssignmentAsync(
        string level, int id, string? repId, CancellationToken cancellationToken)
    {
        string path = AssignmentPath(level, id);
        if (repId is not null)
            path = QueryHelpers.AddQueryString(path, "repId", repId);
        return _sender.GetAsync<AssignmentFormDto>(path, cancellationToken);
    }

    /// <param name="moving">The moves that the manager was shown. Others are refused as a conflict.</param>
    /// <param name="visits">What happens to the open visits, or null when there were none to ask about.</param>
    internal Task<ApiCallResult<AssignedPlaceDto>> AssignTerritoryAsync(
        string level,
        int id,
        string repId,
        IReadOnlyList<ExpectedMoveDto> moving,
        VisitChoiceDto? visits,
        CancellationToken cancellationToken) =>
        _sender.PutJsonAsync<AssignedPlaceDto>(AssignmentPath(level, id), new { repId, moving, visits }, cancellationToken);

    /// <summary>Reads who areas can go between, what the first rep holds, and the impact of the chosen places.</summary>
    internal Task<ApiCallResult<TransferFormDto>> PreviewTransferAsync(
        string? fromRepId, string? toRepId, IReadOnlyList<PlaceKeyDto> places, CancellationToken cancellationToken) =>
        _sender.PostJsonAsync<TransferFormDto>(
            $"{TransfersPath}/preview", new { fromRepId, toRepId, places }, cancellationToken);

    /// <param name="agreed">What the manager was shown. Anything else is refused as a conflict.</param>
    /// <param name="visits">What happens to the open visits, or null when there were none to ask about.</param>
    /// <returns>The rep who has the areas now.</returns>
    internal Task<ApiCallResult<RepDto>> TransferAsync(
        string fromRepId,
        string toRepId,
        IReadOnlyList<PlaceKeyDto> places,
        AgreedTransferDto agreed,
        VisitChoiceDto? visits,
        CancellationToken cancellationToken) =>
        _sender.PostJsonAsync<RepDto>(
            TransfersPath, new { fromRepId, toRepId, places, agreed, visits }, cancellationToken);

    /// <summary>Reads who locations can go between, and which of the first rep's the filter lets through.</summary>
    internal Task<ApiCallResult<BatchFormDto>> FindBatchLocationsAsync(
        string? fromRepId, LocationFilterDto filter, CancellationToken cancellationToken) =>
        _sender.GetAsync<BatchFormDto>(
            QueryHelpers.AddQueryString(
                $"{BatchesPath}/new",
                new Dictionary<string, string?>
                {
                    ["fromRepId"] = fromRepId,
                    ["search"] = filter.Search,
                    ["countyId"] = filter.CountyId?.ToString(CultureInfo.InvariantCulture),
                    ["townId"] = filter.TownId?.ToString(CultureInfo.InvariantCulture),
                    ["profileId"] = filter.ProfileId?.ToString(CultureInfo.InvariantCulture),
                    ["typeId"] = filter.TypeId?.ToString(CultureInfo.InvariantCulture)
                }),
            cancellationToken);

    /// <summary>Reassigns the locations, or none of them when the first rep does not own them all: a conflict.</summary>
    /// <param name="leaveVisitsAt">Those of the locations whose open visits stay with the first rep.</param>
    internal Task<ApiCallResult<SavedBatchDto>> ReassignAsBatchAsync(
        string name,
        string fromRepId,
        string toRepId,
        IReadOnlyList<int> locationIds,
        IReadOnlyList<int> leaveVisitsAt,
        CancellationToken cancellationToken) =>
        _sender.PostJsonAsync<SavedBatchDto>(
            BatchesPath, new { name, fromRepId, toRepId, locationIds, leaveVisitsAt }, cancellationToken);

    /// <summary>Reads the batches, latest first.</summary>
    internal Task<ApiCallResult<BatchPageDto>> GetBatchesAsync(int? after, CancellationToken cancellationToken) =>
        _sender.GetAfterAsync<BatchPageDto>(
            BatchesPath, after?.ToString(CultureInfo.InvariantCulture), cancellationToken);

    internal Task<ApiCallResult<BatchDetailsDto>> GetBatchAsync(int id, CancellationToken cancellationToken) =>
        _sender.GetAsync<BatchDetailsDto>(
            string.Create(CultureInfo.InvariantCulture, $"{BatchesPath}/{id}"), cancellationToken);

    /// <summary>Reads what returning each location of a batch would do.</summary>
    internal Task<ApiCallResult<BatchReturnsDto>> PreviewReversalAsync(int id, CancellationToken cancellationToken) =>
        _sender.GetAsync<BatchReturnsDto>(ReversalPath(id), cancellationToken);

    /// <summary>Returns the locations, or none of them when any has changed since it was read: a conflict.</summary>
    /// <param name="leaveVisitsAt">Those of the locations whose open visits stay with the rep who has them now.</param>
    /// <returns>How many went to whom.</returns>
    internal Task<ApiCallResult<OwnedLocationsDto[]>> ReverseBatchAsync(
        int id, IReadOnlyList<string> keys, IReadOnlyList<int> leaveVisitsAt, CancellationToken cancellationToken) =>
        _sender.PostJsonAsync<OwnedLocationsDto[]>(ReversalPath(id), new { keys, leaveVisitsAt }, cancellationToken);

    /// <summary>Reads the locations that nobody owns, by town.</summary>
    /// <param name="everywhere">Whether to include those outside the manager's own area.</param>
    internal Task<ApiCallResult<UnassignedLocationPageDto>> GetUnassignedLocationsAsync(
        bool everywhere, int? afterLocationId, CancellationToken cancellationToken) =>
        _sender.GetAfterAsync<UnassignedLocationPageDto>(
            everywhere ? $"{UnassignedPath}?everywhere=true" : UnassignedPath,
            afterLocationId?.ToString(CultureInfo.InvariantCulture),
            cancellationToken);

    /// <summary>Reads the regions and counties, and which of them the manager looks after.</summary>
    internal Task<ApiCallResult<ManagedAreaChoicesDto>> GetManagedAreaAsync(CancellationToken cancellationToken) =>
        _sender.GetAsync<ManagedAreaChoicesDto>(AreaPath, cancellationToken);

    /// <summary>Replaces what the manager looks after. No places at all goes back to having no area.</summary>
    internal Task<ApiCallResult<ManagedAreaChoicesDto>> SetManagedAreaAsync(
        IReadOnlyList<PlaceKeyDto> places, CancellationToken cancellationToken) =>
        _sender.PutJsonAsync<ManagedAreaChoicesDto>(AreaPath, new { places }, cancellationToken);

    /// <summary>Lists the reps, and everyone else who has ever been assigned to anything.</summary>
    internal Task<ApiCallResult<RepListItemDto[]>> GetRepsAsync(CancellationToken cancellationToken) =>
        _sender.GetAsync<RepListItemDto[]>(RepsPath, cancellationToken);

    /// <summary>Reads what a rep covers, and what they gained and lost.</summary>
    /// <param name="allChanges">Whether to read every change instead of the latest.</param>
    internal Task<ApiCallResult<RepCoverageDetailsDto>> GetRepCoverageAsync(
        string repId, bool allChanges, CancellationToken cancellationToken) =>
        _sender.GetAsync<RepCoverageDetailsDto>(
            $"{RepsPath}/{Uri.EscapeDataString(repId)}{(allChanges ? "?allChanges=true" : null)}", cancellationToken);

    /// <summary>Lists the current specialist assignments.</summary>
    internal Task<ApiCallResult<SpecialistSummaryDto[]>> GetSpecialistsAsync(CancellationToken cancellationToken) =>
        _sender.GetAsync<SpecialistSummaryDto[]>(SpecialistsPath, cancellationToken);

    internal Task<ApiCallResult<SpecialistDetailsDto>> GetSpecialistAsync(int id, CancellationToken cancellationToken) =>
        _sender.GetAsync<SpecialistDetailsDto>(SpecialistPath(id), cancellationToken);

    /// <summary>Reads what there is to choose from, and what the entered scope would cover once it has no problems.</summary>
    internal Task<ApiCallResult<SpecialistFormDto>> PreviewSpecialistAsync(
        string? repId, IReadOnlyList<EnteredGroupDto> groups, CancellationToken cancellationToken) =>
        _sender.PostJsonAsync<SpecialistFormDto>($"{SpecialistsPath}/preview", new { repId, groups }, cancellationToken);

    /// <summary>Attaches a rep. It is a conflict when the preview would show a problem. Sending it again is safe.</summary>
    internal Task<ApiCallResult<SavedSpecialistDto>> AttachSpecialistAsync(
        string repId, IReadOnlyList<EnteredGroupDto> groups, CancellationToken cancellationToken) =>
        _sender.PostJsonAsync<SavedSpecialistDto>(SpecialistsPath, new { repId, groups }, cancellationToken);

    /// <summary>Ends an assignment. Sending it again is safe.</summary>
    internal Task<ApiCallResult<SpecialistSummaryDto>> EndSpecialistAsync(int id, CancellationToken cancellationToken) =>
        _sender.DeleteAsync<SpecialistSummaryDto>(SpecialistPath(id), cancellationToken);

    private static string VisitsPath(int locationId) =>
        string.Create(CultureInfo.InvariantCulture, $"{TerritoriesPath}/locations/{locationId}/visits");

    private static string ReasonTypePath(int id) =>
        string.Create(CultureInfo.InvariantCulture, $"{ReasonTypesPath}/{id}");

    private static string SpecialistPath(int id) =>
        string.Create(CultureInfo.InvariantCulture, $"{SpecialistsPath}/{id}");

    private static string ReversalPath(int batchId) =>
        string.Create(CultureInfo.InvariantCulture, $"{BatchesPath}/{batchId}/reversal");

    private static string AssignedRangesPathOf(string repId) => $"{AssignedRangesPath}/{Uri.EscapeDataString(repId)}";

    private static string RepPermissionsPath(string repId) => $"{PermissionsPath}/{Uri.EscapeDataString(repId)}";

    private static string AssignmentPath(string level, int id) =>
        string.Create(CultureInfo.InvariantCulture, $"{TerritoriesPath}/{Uri.EscapeDataString(level)}/{id}/assignment");
}
