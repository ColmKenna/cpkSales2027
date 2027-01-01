using System.Globalization;
using Microsoft.AspNetCore.WebUtilities;

namespace Sales.Web.Services;

public sealed class RepClient(HttpClient httpClient, ILogger<RepClient> logger)
{
    private const string RepHomePath = "/api/v1/staff/rep/home";
    private const string RepPerformancePath = "/api/v1/staff/rep/performance";
    private const string RepPlannerPath = "/api/v1/staff/rep/planner";
    private const string RepCycleEndPath = "/api/v1/staff/rep/cycle-end";
    private const string RepLocationsPath = "/api/v1/staff/rep/locations";
    private const string RepLeadsPath = "/api/v1/staff/rep/leads";
    private const string RepProspectsPath = "/api/v1/staff/rep/prospects";
    private const string RepTownsPath = "/api/v1/staff/rep/towns";
    private const string RepProductsPath = "/api/v1/staff/rep/products";

    private readonly SalesApiSender _sender = new(httpClient, logger);

    /// <summary>Reads what the signed-in rep has recorded today, and which orders of theirs lost products.</summary>
    internal Task<ApiCallResult<RepHomeDto>> GetRepHomeAsync(CancellationToken cancellationToken) =>
        _sender.GetAsync<RepHomeDto>(RepHomePath, cancellationToken);

    /// <summary>Reads the signed-in rep's own targets, Range targets, per-Location breakdown, and Unfulfilled Note.</summary>
    internal Task<ApiCallResult<RepPerformanceViewDto>> GetRepPerformanceAsync(
        string? period, CancellationToken cancellationToken) =>
        _sender.GetAsync<RepPerformanceViewDto>(
            QueryHelpers.AddQueryString(
                RepPerformancePath,
                new Dictionary<string, string?>
                {
                    ["period"] = string.IsNullOrWhiteSpace(period) ? null : period
                }),
            cancellationToken);

    /// <summary>
    ///     Moves one of the signed-in rep's visits in today's sequence. Sending it again is safe. The answer is 409 when
    ///     either location is not one of today's visits any more.
    /// </summary>
    /// <param name="day">The day that the rep saw.</param>
    /// <param name="before">The stop to visit right after this one, or null to visit this one last.</param>
    internal Task<ApiCallResult<SequencedVisitDto>> MoveInSequenceAsync(
        VisitStopDto stop, DateOnly day, VisitStopDto? before, CancellationToken cancellationToken) =>
        _sender.PutJsonAsync<SequencedVisitDto>(
            string.Create(CultureInfo.InvariantCulture, $"{RepHomePath}/visits/{stop.LocationId}/sequence"),
            new { day, stop.OneOffId, beforeId = before?.LocationId, beforeOneOffId = before?.OneOffId },
            cancellationToken);

    /// <summary>Reads a week of the signed-in rep's planner.</summary>
    /// <param name="week">Any day of the week, or null for this week.</param>
    internal Task<ApiCallResult<PlannerDto>> GetPlannerAsync(DateOnly? week, CancellationToken cancellationToken) =>
        _sender.GetAsync<PlannerDto>(
            QueryHelpers.AddQueryString(
                RepPlannerPath,
                new Dictionary<string, string?> { ["week"] = week?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) }),
            cancellationToken);

    /// <summary>
    ///     Schedules a visit of the signed-in rep, moves it, or takes it off its day. Sending it again is safe. It is a
    ///     conflict when the visit is not on the day that they saw, or was made or cancelled since.
    /// </summary>
    /// <param name="from">The day that the visit is moved from, or null when it still needs a day.</param>
    /// <param name="day">The day to visit on, or null for none.</param>
    /// <param name="isLateConfirmed">Whether the rep knows that the day is after the deadline.</param>
    internal Task<ApiCallResult<ScheduledVisitDto>> ScheduleVisitAsync(
        VisitStopDto stop, DateOnly? from, DateOnly? day, bool isLateConfirmed, CancellationToken cancellationToken) =>
        _sender.PutJsonAsync<ScheduledVisitDto>(
            string.Create(CultureInfo.InvariantCulture, $"{RepPlannerPath}/locations/{stop.LocationId}/day"),
            new { from, day, isLateConfirmed, stop.OneOffId },
            cancellationToken);

    /// <summary>
    ///     Sets how long a visit on a day takes. The answer is 409 when no visit is on that day any more.
    /// </summary>
    /// <param name="minutes">Null for what the visit takes unless the rep says so.</param>
    internal Task<ApiCallResult<ScheduledVisitDto>> SetVisitDurationAsync(
        VisitStopDto stop, DateOnly day, int? minutes, CancellationToken cancellationToken) =>
        _sender.PutJsonAsync<ScheduledVisitDto>(
            string.Create(CultureInfo.InvariantCulture, $"{RepPlannerPath}/locations/{stop.LocationId}/duration"),
            new { day, minutes, stop.OneOffId },
            cancellationToken);

    /// <summary>Reads the visits that the signed-in rep did not make in time, with what they decided about each.</summary>
    internal Task<ApiCallResult<CycleEndDigestDto>> GetCycleEndDigestAsync(CancellationToken cancellationToken) =>
        _sender.GetAsync<CycleEndDigestDto>(RepCycleEndPath, cancellationToken);

    /// <summary>
    ///     Keeps visits of the signed-in rep overdue or marks them as missed. Sending it again is safe. Visits that are
    ///     not in their digest any more are skipped.
    /// </summary>
    /// <param name="onlyWaiting">Whether to skip the visits that have a decision by now.</param>
    internal Task<ApiCallResult<SettledVisitsDto>> SettleVisitsAsync(
        IReadOnlyCollection<VisitSettlementDto> visits, bool onlyWaiting, CancellationToken cancellationToken) =>
        _sender.PutJsonAsync<SettledVisitsDto>(RepCycleEndPath, new { visits, onlyWaiting }, cancellationToken);

    /// <summary>
    ///     Records that the signed-in rep told the customer what was not supplied on an order of theirs. Sending it
    ///     again is safe.
    /// </summary>
    internal Task<ApiCallResult<ChangedOrderDto>> TellNotSuppliedAsync(
        int locationId, int orderId, CancellationToken cancellationToken) =>
        _sender.PutAsync<ChangedOrderDto>($"{RepOrderPath(locationId, orderId)}/told", cancellationToken);

    /// <summary>Takes back <see cref="TellNotSuppliedAsync" />. Sending it again is safe.</summary>
    internal Task<ApiCallResult<ChangedOrderDto>> UndoToldAsync(
        int locationId, int orderId, CancellationToken cancellationToken) =>
        _sender.DeleteAsync<ChangedOrderDto>($"{RepOrderPath(locationId, orderId)}/told", cancellationToken);

    /// <summary>Searches the locations that the signed-in rep owns, or lists them all when there is no search.</summary>
    internal Task<ApiCallResult<RepLocationMatchesDto>> FindRepLocationsAsync(
        string? search, int? after, CancellationToken cancellationToken) =>
        _sender.GetAsync<RepLocationMatchesDto>(
            QueryHelpers.AddQueryString(
                RepLocationsPath,
                new Dictionary<string, string?>
                {
                    ["search"] = search,
                    ["after"] = after?.ToString(CultureInfo.InvariantCulture)
                }),
            cancellationToken);

    /// <summary>Reads a location that the signed-in rep owns or has owned.</summary>
    internal Task<ApiCallResult<RepLocationDto>> GetRepLocationAsync(
        int locationId, CancellationToken cancellationToken) =>
        _sender.GetAsync<RepLocationDto>(
            string.Create(CultureInfo.InvariantCulture, $"{RepLocationsPath}/{locationId}"), cancellationToken);

    /// <summary>
    ///     Saves what the signed-in rep's device read as the position of a location of theirs, or says why they must
    ///     confirm it first. Sending the same reading again is safe. It is a conflict when the location is closed for
    ///     good.
    /// </summary>
    internal Task<ApiCallResult<CapturedPositionDto>> CapturePositionAsync(
        int locationId, PositionReadingDto reading, CancellationToken cancellationToken) =>
        _sender.PostJsonAsync<CapturedPositionDto>(PositionsPath(locationId), reading, cancellationToken);

    /// <summary>
    ///     Goes back to the position before the one that the rep saw. Sending it again is safe. It is a conflict when
    ///     someone has taken another position since, or the location is closed for good.
    /// </summary>
    internal Task<ApiCallResult<RevertedPositionDto>> RevertPositionAsync(
        int locationId, int positionId, CancellationToken cancellationToken) =>
        _sender.DeleteAsync<RevertedPositionDto>(
            string.Create(CultureInfo.InvariantCulture, $"{PositionsPath(locationId)}/{positionId}"),
            cancellationToken);

    /// <summary>
    ///     Records a call at a location that the signed-in rep owns. Sending the same call again is safe: it is
    ///     recorded once.
    /// </summary>
    internal Task<ApiCallResult<SavedCallDto>> SaveCallAsync(
        int locationId, SaveCallDto call, CancellationToken cancellationToken) =>
        _sender.PostJsonAsync<SavedCallDto>(
            string.Create(CultureInfo.InvariantCulture, $"{RepLocationsPath}/{locationId}/calls"),
            call,
            cancellationToken);

    /// <summary>Reads a call that the signed-in rep recorded, or anyone's at a location that is theirs now.</summary>
    internal Task<ApiCallResult<SavedCallRecordDto>> GetSavedCallAsync(
        int locationId, int callId, CancellationToken cancellationToken) =>
        _sender.GetAsync<SavedCallRecordDto>(
            string.Create(CultureInfo.InvariantCulture, $"{RepLocationsPath}/{locationId}/calls/{callId}"),
            cancellationToken);

    /// <summary>
    ///     Corrects a call that the signed-in rep recorded. It can change and remove what is there, but not add to
    ///     it. Sending the same correction again is safe.
    /// </summary>
    internal Task<ApiCallResult<SavedCallDto>> CorrectCallAsync(
        int locationId, int callId, CorrectCallDto correction, CancellationToken cancellationToken) =>
        _sender.PutJsonAsync<SavedCallDto>(
            string.Create(CultureInfo.InvariantCulture, $"{RepLocationsPath}/{locationId}/calls/{callId}"),
            correction,
            cancellationToken);

    /// <summary>
    ///     Reads a submitted order that the signed-in rep took, or anyone's at a location that is theirs now. A
    ///     draft is not found.
    /// </summary>
    internal Task<ApiCallResult<SavedOrderRecordDto>> GetSavedOrderAsync(
        int locationId, int orderId, CancellationToken cancellationToken) =>
        _sender.GetAsync<SavedOrderRecordDto>($"{RepOrderPath(locationId, orderId)}/details", cancellationToken);

    /// <summary>Reads the signed-in rep's draft or pending order, or what a new order starts from when there is no order id.</summary>
    internal Task<ApiCallResult<DraftOrderDto>> GetDraftOrderAsync(
        int locationId, int? orderId, CancellationToken cancellationToken) =>
        _sender.GetAsync<DraftOrderDto>(
            orderId is { } id ? RepOrderPath(locationId, id) : RepOrdersPath(locationId), cancellationToken);

    /// <summary>Works out the offers that a draft with these lines would have. Nothing is stored.</summary>
    internal Task<ApiCallResult<UnsavedOrderOffersDto>> FindUnsavedOffersAsync(
        int locationId, IEnumerable<OrderEntryDto> lines, CancellationToken cancellationToken) =>
        _sender.PostJsonAsync<UnsavedOrderOffersDto>($"{RepOrdersPath(locationId)}/offers", new { lines }, cancellationToken);

    /// <summary>Starts an order with its first product. Sending the same submission id again starts no other.</summary>
    internal Task<ApiCallResult<ChangedOrderDto>> StartOrderAsync(
        int locationId, Guid submissionId, OrderEntryDto line, Guid? replaces, CancellationToken cancellationToken) =>
        _sender.PostJsonAsync<ChangedOrderDto>(
            RepOrdersPath(locationId),
            new { submissionId, line.ProductId, line.Quantity, line.Unit, replaces },
            cancellationToken);

    /// <summary>Starts an order as <see cref="StartOrderAsync" /> does, with a product that is free of charge.</summary>
    internal Task<ApiCallResult<ChangedOrderDto>> StartFreeOrderAsync(
        int locationId, Guid submissionId, OrderEntryDto line, CancellationToken cancellationToken) =>
        _sender.PostJsonAsync<ChangedOrderDto>(
            RepOrdersPath(locationId),
            new { submissionId, line.ProductId, line.Quantity, line.Unit, isFree = true },
            cancellationToken);

    /// <summary>Puts a product on an order, or changes how much of it is ordered.</summary>
    /// <param name="seenPrice">The price that the rep was shown for the quantity, which a product new to a pending order needs.</param>
    /// <param name="replaces">The product that the rep orders this one instead of, if any.</param>
    internal Task<ApiCallResult<ChangedOrderDto>> SetOrderLineAsync(
        SeenOrder order,
        OrderEntryDto line,
        decimal? seenPrice,
        Guid? replaces,
        CancellationToken cancellationToken) =>
        _sender.PutJsonAsync<ChangedOrderDto>(
            $"{RepOrderPath(order.LocationId, order.OrderId)}/lines/{line.ProductId}",
            new { line.Quantity, line.Unit, state = order.State, unitPrice = seenPrice, replaces },
            cancellationToken);

    internal Task<ApiCallResult<ChangedOrderDto>> RemoveOrderLineAsync(
        SeenOrder order, Guid productId, CancellationToken cancellationToken) =>
        _sender.DeleteAsync<ChangedOrderDto>(
            $"{RepOrderPath(order.LocationId, order.OrderId)}/lines/{productId}?state={order.State}",
            cancellationToken);

    /// <summary>
    ///     Gives a product on an order a lower price, for one. It is a bad request when the price is not lower, or is lower
    ///     than the rep's discount allowance reaches.
    /// </summary>
    internal Task<ApiCallResult<ChangedOrderDto>> OverridePriceAsync(
        SeenOrder order, Guid productId, decimal price, string reason, CancellationToken cancellationToken) =>
        _sender.PutJsonAsync<ChangedOrderDto>(
            $"{RepOrderPath(order.LocationId, order.OrderId)}/lines/{productId}/override",
            new { price, reason, state = order.State },
            cancellationToken);

    /// <summary>Takes back <see cref="OverridePriceAsync" />. Sending it again is safe.</summary>
    internal Task<ApiCallResult<ChangedOrderDto>> RemoveOverrideAsync(
        SeenOrder order, Guid productId, CancellationToken cancellationToken) =>
        _sender.DeleteAsync<ChangedOrderDto>(
            $"{RepOrderPath(order.LocationId, order.OrderId)}/lines/{productId}/override?state={order.State}",
            cancellationToken);

    /// <summary>
    ///     Gives a product free of charge on an order, or changes how much. It is a bad request when the product is not
    ///     being discontinued, or when it is more than the rep may still give this month.
    /// </summary>
    internal Task<ApiCallResult<ChangedOrderDto>> SetFreeLineAsync(
        SeenOrder order, OrderEntryDto line, CancellationToken cancellationToken) =>
        _sender.PutJsonAsync<ChangedOrderDto>(
            $"{RepOrderPath(order.LocationId, order.OrderId)}/lines/{line.ProductId}/free",
            new { line.Quantity, line.Unit, state = order.State },
            cancellationToken);

    /// <summary>Takes back <see cref="SetFreeLineAsync" />. Sending it again is safe.</summary>
    internal Task<ApiCallResult<ChangedOrderDto>> RemoveFreeLineAsync(
        SeenOrder order, Guid productId, CancellationToken cancellationToken) =>
        _sender.DeleteAsync<ChangedOrderDto>(
            $"{RepOrderPath(order.LocationId, order.OrderId)}/lines/{productId}/free?state={order.State}",
            cancellationToken);

    /// <summary>Flags or unflags an order for Head Office attention, with an optional note.</summary>
    internal Task<ApiCallResult<ChangedOrderDto>> SetOrderFlagAsync(
        SeenOrder order, bool isFlagged, string? note, CancellationToken cancellationToken) =>
        _sender.PutJsonAsync<ChangedOrderDto>(
            $"{RepOrderPath(order.LocationId, order.OrderId)}/flag",
            new { isFlagged, note, state = order.State },
            cancellationToken);

    /// <summary>Cancels a pending order. Cancelling it again is safe.</summary>
    internal Task<ApiCallResult<ChangedOrderDto>> CancelOrderAsync(
        int locationId, int orderId, CancellationToken cancellationToken) =>
        _sender.PostAsync<ChangedOrderDto>($"{RepOrderPath(locationId, orderId)}/cancellation", cancellationToken);

    /// <summary>Deletes a draft for good. One that is gone already is not found.</summary>
    internal Task<ApiCallResult<ChangedOrderDto>> DeleteOrderAsync(
        int locationId, int orderId, CancellationToken cancellationToken) =>
        _sender.DeleteAsync<ChangedOrderDto>(RepOrderPath(locationId, orderId), cancellationToken);

    /// <summary>Submits a draft if it is still what the rep reviewed. Submitting it again is safe.</summary>
    internal Task<ApiCallResult<ChangedOrderDto>> SubmitOrderAsync(
        int locationId,
        int orderId,
        IReadOnlyList<ReviewedLineDto> lines,
        IReadOnlyList<ReviewedOfferDto> offers,
        CancellationToken cancellationToken) =>
        _sender.PostJsonAsync<ChangedOrderDto>(
            $"{RepOrderPath(locationId, orderId)}/submission", new { lines, offers }, cancellationToken);

    /// <summary>
    ///     Reads what the signed-in rep orders for several branches of a Master Location, or what that starts from. It is a
    ///     conflict when the Master Location is closed for good.
    /// </summary>
    internal Task<ApiCallResult<MultiBranchOrderDto>> GetMultiBranchOrderAsync(
        int locationId, CancellationToken cancellationToken) =>
        _sender.GetAsync<MultiBranchOrderDto>(MultiBranchOrderPath(locationId), cancellationToken);

    /// <summary>
    ///     Starts the signed-in rep's multi-branch order, or changes which branches it is for. Sending it again is safe.
    ///     The answer is 412 when one of them has closed for good or left the chain.
    /// </summary>
    internal Task<ApiCallResult<ChangedMultiBranchOrderDto>> SetOrderBranchesAsync(
        int locationId, IReadOnlyCollection<int> branchIds, CancellationToken cancellationToken) =>
        _sender.PutJsonAsync<ChangedMultiBranchOrderDto>(
            $"{MultiBranchOrderPath(locationId)}/branches", new { branchIds }, cancellationToken);

    /// <summary>
    ///     Puts a product on the multi-branch order, or replaces all its quantities. It is a conflict when the order was
    ///     deleted, and 412 when a branch is not on it any more.
    /// </summary>
    /// <param name="line">The quantity for each branch without an adjustment.</param>
    internal Task<ApiCallResult<ChangedMultiBranchOrderDto>> SetMultiBranchLineAsync(
        int locationId,
        OrderEntryDto line,
        IReadOnlyCollection<BranchQuantityDto> adjustments,
        CancellationToken cancellationToken) =>
        _sender.PutJsonAsync<ChangedMultiBranchOrderDto>(
            $"{MultiBranchOrderPath(locationId)}/lines/{line.ProductId}",
            new { line.Quantity, line.Unit, adjustments },
            cancellationToken);

    /// <summary>Takes a product off the multi-branch order for every branch. Sending it again is safe.</summary>
    internal Task<ApiCallResult<ChangedMultiBranchOrderDto>> RemoveMultiBranchLineAsync(
        int locationId, Guid productId, CancellationToken cancellationToken) =>
        _sender.DeleteAsync<ChangedMultiBranchOrderDto>(
            $"{MultiBranchOrderPath(locationId)}/lines/{productId}", cancellationToken);

    /// <summary>
    ///     Turns the multi-branch order into a draft for each branch that gets anything. Sending it again is safe. It is a
    ///     conflict when the order was deleted, 412 when it is not what the rep reviewed, and 422 when a product on it needs
    ///     attention first.
    /// </summary>
    internal Task<ApiCallResult<SavedSplitDto>> SplitMultiBranchOrderAsync(
        int locationId, int id, int revision, IReadOnlyCollection<int> branchIds, CancellationToken cancellationToken) =>
        _sender.PostJsonAsync<SavedSplitDto>(
            $"{MultiBranchOrderPath(locationId)}/split", new { id, revision, branchIds }, cancellationToken);

    /// <summary>Deletes the signed-in rep's multi-branch order for good. Sending it again is safe.</summary>
    internal Task<ApiCallResult<ChangedMultiBranchOrderDto>> DeleteMultiBranchOrderAsync(
        int locationId, CancellationToken cancellationToken) =>
        _sender.DeleteAsync<ChangedMultiBranchOrderDto>(MultiBranchOrderPath(locationId), cancellationToken);

    /// <summary>Reads what to count at a location that the signed-in rep owns.</summary>
    internal Task<ApiCallResult<SuggestedStockDto>> GetSuggestedStockAsync(
        int locationId, CancellationToken cancellationToken) =>
        _sender.GetAsync<SuggestedStockDto>(
            string.Create(CultureInfo.InvariantCulture, $"{RepLocationsPath}/{locationId}/suggested-stock"),
            cancellationToken);

    /// <summary>
    ///     Reads the counts at or below which these products are low at a location that the signed-in rep owns or has
    ///     owned. Products without one are missing from the answer.
    /// </summary>
    internal Task<ApiCallResult<LowStockLevelDto[]>> GetLowStockLevelsAsync(
        int locationId, IEnumerable<Guid> productIds, CancellationToken cancellationToken) =>
        _sender.GetAsync<LowStockLevelDto[]>(
            QueryHelpers.AddQueryString(
                string.Create(CultureInfo.InvariantCulture, $"{RepLocationsPath}/{locationId}/low-stock-levels"),
                productIds.Select(id => KeyValuePair.Create("id", (string?)id.ToString()))),
            cancellationToken);

    /// <summary>
    ///     Reads the campaigns that a call can have an outcome for today, at a location that the signed-in rep has now.
    /// </summary>
    /// <param name="chosenIds">The outcomes that the rep chose. The answer has their campaigns even if the visit is not waiting.</param>
    internal Task<ApiCallResult<CallCampaignDto[]>> GetCallCampaignsAsync(
        int locationId, IEnumerable<int> chosenIds, CancellationToken cancellationToken) =>
        _sender.GetAsync<CallCampaignDto[]>(
            QueryHelpers.AddQueryString(
                string.Create(CultureInfo.InvariantCulture, $"{RepLocationsPath}/{locationId}/campaigns"),
                chosenIds.Select(id => KeyValuePair.Create(
                    "outcomeId", (string?)id.ToString(CultureInfo.InvariantCulture)))),
            cancellationToken);

    /// <summary>
    ///     Reads the single one-off visits that a call can be for today, at a location that the signed-in rep has now.
    /// </summary>
    /// <param name="chosenId">The one that the rep chose, or null. The answer has it even if it is not waiting.</param>
    internal Task<ApiCallResult<CallOneOffDto[]>> GetCallOneOffsAsync(
        int locationId, int? chosenId, CancellationToken cancellationToken) =>
        _sender.GetAsync<CallOneOffDto[]>(
            QueryHelpers.AddQueryString(
                string.Create(CultureInfo.InvariantCulture, $"{RepLocationsPath}/{locationId}/one-offs"),
                new Dictionary<string, string?> { ["chosenId"] = chosenId?.ToString(CultureInfo.InvariantCulture) }),
            cancellationToken);

    /// <summary>
    ///     Reads the Ranges that a call can propose to add or remove, by name, at a location that the signed-in rep has now.
    ///     There are none unless it is a Master Location.
    /// </summary>
    internal Task<ApiCallResult<ReviewedRangeDto[]>> GetReviewedRangesAsync(
        int locationId, CancellationToken cancellationToken) =>
        _sender.GetAsync<ReviewedRangeDto[]>(
            string.Create(CultureInfo.InvariantCulture, $"{RepLocationsPath}/{locationId}/reviewed-ranges"),
            cancellationToken);

    /// <summary>Reads what a follow-up to a call starts from, at a location that the signed-in rep owns.</summary>
    internal Task<ApiCallResult<FollowUpStartDto>> GetFollowUpStartAsync(
        int locationId, int callId, CancellationToken cancellationToken) =>
        _sender.GetAsync<FollowUpStartDto>(
            string.Create(CultureInfo.InvariantCulture, $"{RepLocationsPath}/{locationId}/calls/{callId}/follow-up"),
            cancellationToken);

    /// <summary>
    ///     Finds the products that the signed-in rep may see, by name or code, by category, by Range and by brand together.
    ///     Without any of them it lists them all. Returns one page of matching products, with an opaque cursor when more follow.
    /// </summary>
    /// <param name="excludeUnavailable">Whether to leave out Unavailable products. Those that are coming back stay in.</param>
    /// <param name="locationId">The location whose prices the products have, or null for base prices.</param>
    /// <param name="separateAgreed">Whether to list the products in the Agreed Ranges of the location's chain by Range, apart from the others.</param>
    /// <param name="excludeOutside">Whether to leave out what is outside the rep's Ranges, except in those Agreed Ranges.</param>
    internal Task<ApiCallResult<RepProductMatchesDto>> FindRepProductsAsync(
        int? locationId,
        string? search,
        int? categoryId,
        int? rangeId,
        string? cursor,
        CancellationToken cancellationToken,
        bool excludeUnavailable = false,
        int? brandId = null,
        bool separateAgreed = false,
        bool excludeOutside = false) =>
        _sender.GetAsync<RepProductMatchesDto>(
            QueryHelpers.AddQueryString(
                RepProductsPath,
                new Dictionary<string, string?>
                {
                    ["locationId"] = locationId?.ToString(CultureInfo.InvariantCulture),
                    ["search"] = search,
                    ["categoryId"] = categoryId?.ToString(CultureInfo.InvariantCulture),
                    ["rangeId"] = rangeId?.ToString(CultureInfo.InvariantCulture),
                    ["brandId"] = brandId?.ToString(CultureInfo.InvariantCulture),
                    ["excludeUnavailable"] = excludeUnavailable ? "true" : "false",
                    ["separateAgreed"] = separateAgreed ? "true" : "false",
                    ["excludeOutside"] = excludeOutside ? "true" : "false",
                    ["cursor"] = cursor
                }),
            cancellationToken);

    /// <summary>Reads the categories that hold products the signed-in rep may see.</summary>
    internal Task<ApiCallResult<RepCategoryDto[]>> GetRepCategoriesAsync(CancellationToken cancellationToken) =>
        _sender.GetAsync<RepCategoryDto[]>($"{RepProductsPath}/categories", cancellationToken);

    /// <summary>Reads the active Ranges that hold products the signed-in rep may see.</summary>
    internal Task<ApiCallResult<RepRangeDto[]>> GetRepRangesAsync(CancellationToken cancellationToken) =>
        _sender.GetAsync<RepRangeDto[]>($"{RepProductsPath}/ranges", cancellationToken);

    /// <summary>Reads products by id. Any that the signed-in rep may not see now are missing from the answer.</summary>
    /// <param name="locationId">The location whose prices the products have, or null for base prices.</param>
    internal Task<ApiCallResult<RepProductDto[]>> GetRepProductsAsync(
        int? locationId, IEnumerable<Guid> productIds, CancellationToken cancellationToken) =>
        _sender.GetAsync<RepProductDto[]>(
            QueryHelpers.AddQueryString(
                $"{RepProductsPath}/named",
                productIds.Select(id => KeyValuePair.Create("id", (string?)id.ToString()))
                    .Append(KeyValuePair.Create("locationId", locationId?.ToString(CultureInfo.InvariantCulture)))),
            cancellationToken);

    /// <summary>
    ///     Records, changes or ends the temporary closure of a location of the signed-in rep. Sending it again is safe.
    ///     It is a conflict when the location no longer has the closure to replace.
    /// </summary>
    /// <param name="closure">Null to end the one that there is.</param>
    /// <param name="replaces">The closure that the rep saw, or null for none.</param>
    internal Task<ApiCallResult<SavedClosureDto>> SetClosureAsync(
        int locationId, ClosedDaysDto? closure, ClosedDaysDto? replaces, CancellationToken cancellationToken) =>
        _sender.PutJsonAsync<SavedClosureDto>(
            string.Create(CultureInfo.InvariantCulture, $"{RepLocationsPath}/{locationId}/closure"),
            new { closure, replaces },
            cancellationToken);

    /// <summary>Reads the leads of the signed-in rep.</summary>
    internal Task<ApiCallResult<RepLeadsDto>> GetLeadsAsync(CancellationToken cancellationToken) =>
        _sender.GetAsync<RepLeadsDto>(RepLeadsPath, cancellationToken);

    /// <summary>
    ///     Saves a lead for the signed-in rep. Sending the same one again is safe: it is saved once. It is a conflict when
    ///     the submission id belongs to a lead that says something else.
    /// </summary>
    internal Task<ApiCallResult<LeadDto>> CaptureLeadAsync(CaptureLeadDto lead, CancellationToken cancellationToken) =>
        _sender.PostJsonAsync<LeadDto>(RepLeadsPath, lead, cancellationToken);

    /// <summary>Records that the rep followed up a lead today. It is a conflict unless the lead is active or stale.</summary>
    internal Task<ApiCallResult<LeadDto>> FollowUpLeadAsync(int id, CancellationToken cancellationToken) =>
        _sender.PostAsync<LeadDto>(
            string.Create(CultureInfo.InvariantCulture, $"{RepLeadsPath}/{id}/follow-up"), cancellationToken);

    /// <summary>Marks a lead dead. It is a conflict when it was closed before with another reason, or converted.</summary>
    internal Task<ApiCallResult<LeadDto>> CloseLeadAsync(int id, string reason, CancellationToken cancellationToken) =>
        _sender.PostJsonAsync<LeadDto>(
            string.Create(CultureInfo.InvariantCulture, $"{RepLeadsPath}/{id}/closure"), new { reason }, cancellationToken);

    /// <summary>Reads what a new prospect starts from when the rep visits a lead.</summary>
    internal Task<ApiCallResult<ProspectStartDto>> StartProspectAsync(int leadId, CancellationToken cancellationToken) =>
        _sender.GetAsync<ProspectStartDto>(
            string.Create(CultureInfo.InvariantCulture, $"{RepLeadsPath}/{leadId}/prospect"), cancellationToken);

    /// <summary>Reads the prospects of the signed-in rep, newest first.</summary>
    internal Task<ApiCallResult<RepProspectDto[]>> GetProspectsAsync(CancellationToken cancellationToken) =>
        _sender.GetAsync<RepProspectDto[]>(RepProspectsPath, cancellationToken);

    /// <summary>
    ///     Saves a prospect for the signed-in rep, which converts its lead. Sending the same one again is safe: it is
    ///     saved once. It is a conflict when the lead can't be visited, or when the submission id belongs to a prospect
    ///     that says something else.
    /// </summary>
    internal Task<ApiCallResult<ProspectDto>> CreateProspectAsync(
        CreateProspectDto prospect, CancellationToken cancellationToken) =>
        _sender.PostJsonAsync<ProspectDto>(RepProspectsPath, prospect, cancellationToken);

    /// <summary>Reads all that the signed-in rep saved about one of their prospects.</summary>
    internal Task<ApiCallResult<ProspectRecordDto>> FindProspectAsync(int prospectId, CancellationToken cancellationToken) =>
        _sender.GetAsync<ProspectRecordDto>(ProspectPath(prospectId), cancellationToken);

    /// <summary>
    ///     Replaces the details that the signed-in rep adds to a prospect after the visit. Sending it again is safe. It
    ///     is a conflict when they were changed since that revision, and refused when the location type can't be chosen.
    /// </summary>
    internal Task<ApiCallResult<ProspectProgressDto>> CompleteProspectAsync(
        int prospectId, int revision, ProspectDetailsDto details, CancellationToken cancellationToken) =>
        _sender.PutJsonAsync<ProspectProgressDto>(
            ProspectPath(prospectId) + "/details",
            new { revision, details.Address, details.MainContact, details.LocationTypeId },
            cancellationToken);

    /// <summary>
    ///     Records what the signed-in rep thinks of a prospect now, which keeps what they thought before. Sending it
    ///     again is safe.
    /// </summary>
    /// <param name="susceptibility">"High", "Medium" or "Low".</param>
    /// <param name="notes">Why, or null.</param>
    internal Task<ApiCallResult<ProspectRatingDto>> RateProspectAsync(
        int prospectId, string susceptibility, string? notes, CancellationToken cancellationToken) =>
        _sender.PutJsonAsync<ProspectRatingDto>(
            ProspectPath(prospectId) + "/susceptibility", new { susceptibility, notes }, cancellationToken);

    /// <summary>
    ///     Finds the Location of a prospect for Calls and Orders, or makes it the first time. It is a conflict when Head Office
    ///     closed the prospect or when the Location is no longer the signed-in rep's.
    /// </summary>
    internal Task<ApiCallResult<ProspectLocationDto>> OpenProspectLocationAsync(
        int prospectId, CancellationToken cancellationToken) =>
        _sender.PostJsonAsync<ProspectLocationDto>(ProspectPath(prospectId) + "/location", new { }, cancellationToken);

    /// <summary>Finds active towns in any county, whether or not the rep covers them.</summary>
    internal Task<ApiCallResult<TownMatchesDto>> FindTownsAsync(string startsWith, CancellationToken cancellationToken) =>
        _sender.GetAsync<TownMatchesDto>(
            QueryHelpers.AddQueryString(RepTownsPath, "startsWith", startsWith), cancellationToken);

    private static string ProspectPath(int prospectId) =>
        string.Create(CultureInfo.InvariantCulture, $"{RepProspectsPath}/{prospectId}");

    private static string PositionsPath(int locationId) =>
        string.Create(CultureInfo.InvariantCulture, $"{RepLocationsPath}/{locationId}/positions");

    private static string MultiBranchOrderPath(int locationId) =>
        string.Create(CultureInfo.InvariantCulture, $"{RepLocationsPath}/{locationId}/multi-branch-order");

    private static string RepOrdersPath(int locationId) =>
        string.Create(CultureInfo.InvariantCulture, $"{RepLocationsPath}/{locationId}/orders");

    private static string RepOrderPath(int locationId, int orderId) =>
        string.Create(CultureInfo.InvariantCulture, $"{RepOrdersPath(locationId)}/{orderId}");
}
