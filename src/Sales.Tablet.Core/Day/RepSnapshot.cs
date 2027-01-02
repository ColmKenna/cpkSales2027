using System.Text.Json;
using System.Text.Json.Serialization;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Tablet;
using Sales.Tablet.Core.Branches;
using Sales.Tablet.Core.Calls;
using Sales.Tablet.Core.Invitations;
using Sales.Tablet.Core.NotSupplied;
using Sales.Tablet.Core.Orders;
using Sales.Tablet.Core.Positions;
using Sales.Tablet.Core.Prices;
using Sales.Tablet.Core.Prospecting;
using Sales.Tablet.Core.Visits;
using Sales.Tablet.Core.Work;

namespace Sales.Tablet.Core.Day;

/// <summary>A rep's day as it was when they last synced.</summary>
/// <param name="TakenAt">In the reps' local time.</param>
/// <param name="Upcoming">Their visits that are overdue or due soon, first deadline first.</param>
/// <param name="Covering">The visits that they cover for others, first deadline first.</param>
/// <param name="Left">The visits that they have to finish at locations that went to others, first deadline first.</param>
/// <param name="Locations">Every location where they can work, by name.</param>
/// <param name="Products">Every product that they may see, by name.</param>
/// <param name="Categories">The categories that have any of those, in the order of the tree.</param>
/// <param name="LowStockLevels">The low-stock levels that locations have. See <see cref="SnapshotLocation.LowStock" />.</param>
/// <param name="Pricing">What prices and offers follow from, besides the products and locations.</param>
/// <param name="Replacements">The products that replace those that are not Active.</param>
/// <param name="Leads">The rep's Active, Stale and Scheduled Leads, newest first.</param>
/// <param name="Towns">Every active town, by name.</param>
/// <param name="Planner">That week and the next. What the rep moved here since is in <see cref="TabletDay.Planner" />.</param>
/// <param name="LateFrom">See <see cref="TabletDay.IsLate" />.</param>
public sealed record RepSnapshot(
    Guid Id,
    DateTimeOffset TakenAt,
    string RepId,
    string RepName,
    RepDayDto Today,
    UpcomingVisitDto[] Upcoming,
    CoveredVisitDto[] Covering,
    LeftVisitDto[] Left,
    SnapshotLocation[] Locations,
    SnapshotProduct[] Products,
    RepCategoryDto[] Categories,
    LowStockLevelDto[][] LowStockLevels,
    SnapshotPricing Pricing,
    SnapshotReplacement[] Replacements,
    OpenLead[] Leads,
    TownDto[] Towns,
    PlannerDto Planner,
    TimeOnly LateFrom)
{
    /// <summary>The active Ranges that have any of the products, by name. A day saved by an older app has none.</summary>
    public RepRangeDto[] Ranges { get; init; } = [];

    /// <summary>The Agreed Ranges of the branches, once for all of those. See <see cref="FindAgreedRanges" />.</summary>
    public SnapshotRange[] AgreedRanges { get; init; } = [];

    /// <summary>The brands that the rep is a Specialist for, once for all Locations. See <see cref="FindSpecialistBrands" />.</summary>
    public RepBrandDto[] SpecialistBrands { get; init; } = [];

    /// <summary>The rep's Draft Orders on the website, latest first. A day saved by an older app has none.</summary>
    public WaitingDraft[] Drafts { get; init; } = [];

    /// <summary>
    ///     The rep's latest Dead and Converted Leads. Those that they archived here since are in
    ///     <see cref="TabletDay.SettledLeads" /> too. Null in a day saved by an older app.
    /// </summary>
    public SettledLeads? SettledLeads { get; init; }

    /// <summary>The Prospects that the rep can go on with, newest first. A day saved by an older app has none.</summary>
    public OpenProspect[] Prospects { get; init; } = [];

    /// <summary>The rep's latest Prospects that they can't go on with. Null in a day saved by an older app.</summary>
    public SettledProspects? SettledProspects { get; init; }

    /// <summary>Finds a Prospect that became a customer, as it was at the last Sync.</summary>
    internal OpenProspect? FindCustomer(Guid prospectId) => Array.Find(
        SettledProspects?.Latest ?? [], settled => settled.IsCustomer && settled.Prospect.SubmissionId == prospectId)?.Prospect;

    /// <summary>The Location Types that a Prospect can have, by name.</summary>
    public TypeChoiceDto[] LocationTypes { get; init; } = [];

    /// <summary>
    ///     The Orders that lost products at their cut-off and that the rep tells the customer about, latest cut-off first. What
    ///     they said here since is in <see cref="TabletDay.NotSupplied" />. A day saved by an older app has none.
    /// </summary>
    public NotSuppliedOrderDto[] NotSupplied { get; init; } = [];

    /// <summary>
    ///     The rep's Cycle End Digest. What they decided here since is in <see cref="TabletDay.CycleEnd" />. Null in a day
    ///     saved by an older app.
    /// </summary>
    public CycleEndDigestDto? CycleEnd { get; init; }

    /// <summary>
    ///     The Ranges that a list of products can be narrowed to. In a day saved by an older app, the products don't say
    ///     which they are in, so there are none.
    /// </summary>
    internal RepRangeDto[] RangesToLookIn => Array.Exists(Products, product => product.RangeIds.Length > 0) ? Ranges : [];

    // A record copy can replace an array after the original has already built its index.
    private SnapshotIndex<int, SnapshotLocation> LocationsById =>
        field?.Source == Locations ? field : field = new(Locations, location => location.Match.Id);

    private SnapshotIndex<Guid, SnapshotProduct> ProductsById =>
        field?.Source == Products ? field : field = new(Products, product => product.Id);

    private Dictionary<LowStockLevelDto[], SnapshotIndex<(Guid, string), LowStockLevelDto>> LevelsByGroup =>
        field ??= [];

    private ILookup<Guid, Guid> ReplacementsOf =>
        field ??= Replacements.ToLookup(link => link.ProductId, link => link.ReplacementId);

    /// <summary>
    ///     Finds the locations whose name, town and customer together contain every word of the search, as the website does.
    /// </summary>
    public IEnumerable<SnapshotLocation> Search(string? search)
    {
        string[] words = [.. SearchWords.Split(search)];
        return Locations.Where(location => words.All(location.SearchText.Contains));
    }

    public SnapshotLocation? FindLocation(int id) => LocationsById.Find(id);

    /// <summary>Finds the Location that a Prospect of the rep has. See <see cref="SnapshotLocation.ProspectId" />.</summary>
    internal SnapshotLocation? FindLocationOf(Guid prospectId) =>
        Array.Find(Locations, location => location.ProspectId == prospectId);

    /// <summary>
    ///     Finds what the chain of a location agreed to stock, oldest first. The location can be a branch or the Master
    ///     Location itself. Empty for any other, and for a branch in a day saved by an older app.
    /// </summary>
    public IEnumerable<SnapshotRange> FindAgreedRanges(SnapshotLocation location) =>
        location.Chain?.AgreedRanges ?? location.AgreedRangeIds
            .Select(id => Array.Find(AgreedRanges, range => range.Id == id))
            .OfType<SnapshotRange>();

    /// <summary>Finds the brands that the rep is a Specialist for at a location, by name. Usually there are none.</summary>
    public IEnumerable<RepBrandDto> FindSpecialistBrands(SnapshotLocation location) =>
        SpecialistBrands.Where(brand => location.SpecialistBrandIds.Contains(brand.Id));

    /// <summary>Names a Location Type that a Prospect has or that the rep chose, such as "Pharmacy".</summary>
    internal string DescribeLocationType(int? id) =>
        id is null ? "None" : Array.Find(LocationTypes, type => type.Id == id)?.Label ?? "Removed by Head Office";

    /// <summary>Returns null when the rep may not see the product any more.</summary>
    public SnapshotProduct? FindProduct(Guid id) => ProductsById.Find(id);

    /// <summary>Lists what replaces a product directly, by name. Empty while it is Active.</summary>
    public IEnumerable<SnapshotProduct> FindReplacements(Guid id) => ReplacementsOf[id].Select(FindProduct)
        .OfType<SnapshotProduct>()
        .OrderBy(product => product.Name, StringComparer.OrdinalIgnoreCase)
        .ThenBy(product => product.Sku, StringComparer.Ordinal);

    /// <summary>
    ///     Finds the products whose name and code together contain every word of the search, and that are in the category or
    ///     beneath it when one is given, as the website does.
    /// </summary>
    public IEnumerable<SnapshotProduct> SearchProducts(string? search, int? categoryId)
    {
        string[] words = [.. SearchWords.Split(search)];
        IEnumerable<SnapshotProduct> found = Products.Where(product => words.All(product.SearchText.Contains));
        if (categoryId is null)
            return found;

        string[] path = Array.Find(Categories, category => category.Id == categoryId)?.Path ?? [];
        HashSet<int> beneath =
        [
            .. Categories.Where(category => path.Length > 0 && category.Path.AsSpan().StartsWith(path))
                .Select(category => category.Id)
        ];
        return found.Where(product => product.CategoryId is { } id && beneath.Contains(id));
    }

    /// <summary>Finds the towns whose name starts with what the rep typed, as the website does.</summary>
    public IEnumerable<TownDto> FindTowns(string startsWith)
    {
        string prefix = startsWith.Trim().ToUpperInvariant();
        return prefix.Length == 0
            ? []
            : Towns.Where(town => town.Name.ToUpperInvariant().StartsWith(prefix, StringComparison.Ordinal));
    }

    /// <summary>
    ///     Finds the towns, in any county, that a text ends with the name of, such as "New chemist, Main Street Arklow".
    /// </summary>
    public IEnumerable<TownDto> FindTownsEnding(string text)
    {
        string end = text.ToUpperInvariant().TrimEnd('.', ' ');
        return Towns.Where(town => end.EndsWith(" " + town.Name.ToUpperInvariant(), StringComparison.Ordinal));
    }

    /// <summary>The count at or below which a location is low on a product, or null when it has none in that unit.</summary>
    public LowStockLevelDto? FindLowStockLevel(int locationId, Guid productId, string unit)
    {
        if (FindLocation(locationId)?.LowStock is not { } index)
            return null;

        LowStockLevelDto[] group = LowStockLevels[index];
        if (!LevelsByGroup.TryGetValue(group, out var levels))
            LevelsByGroup[group] = levels = new(group, level => (level.ProductId, level.Unit));
        return levels.Find((productId, unit));
    }
}

/// <param name="VisitsDue">The visits that it was waiting for, first deadline first.</param>
/// <param name="Campaigns">The campaigns that a Call there can have an outcome for.</param>
/// <param name="OneOffs">The single one-off visits that a Call there can be for.</param>
/// <param name="LastCheckedAt">Null when it has never had a Stock Check.</param>
/// <param name="Suggested">What a Stock Check starts from, by name.</param>
/// <param name="LowStock">Which of the snapshot's low-stock levels it has, or null for none.</param>
/// <param name="RecentCalls">The latest Calls there, whoever recorded them, latest first.</param>
/// <param name="CustomerId">Whom it belongs to, which decides its promotions.</param>
/// <param name="PriceTierIds">The Price Tiers of that customer.</param>
/// <param name="RecentOrders">The latest submitted Orders for it, whoever took them, latest first.</param>
/// <param name="Usual">What it usually orders of products that it ordered more than once.</param>
/// <param name="Position">Where it is, or null when nobody has said.</param>
/// <param name="TownPosition">Where a device should be when it is in the town, or null while Head Office has not said.</param>
/// <param name="Chain">What a multi-branch order there needs. Null unless it is a Master Location.</param>
public sealed record SnapshotLocation(
    RepLocationMatchDto Match,
    TownDto Town,
    RepMainContactDto? MainContact,
    VisitDueDto[] VisitsDue,
    CallCampaignDto[] Campaigns,
    CallOneOffDto[] OneOffs,
    DateTimeOffset? LastCheckedAt,
    SuggestedProductDto[] Suggested,
    int? LowStock,
    SnapshotCall[] RecentCalls,
    int CustomerId,
    int[] PriceTierIds,
    SnapshotOrder[] RecentOrders,
    UsualQuantity[] Usual,
    RepPositionDto? Position,
    PositionDto? TownPosition,
    SnapshotChain? Chain)
{
    /// <summary>Null while nobody has entered it, and in a day saved by an older app.</summary>
    public string? Address { get; init; }

    /// <summary>
    ///     When it is closed for a while, as at the last Sync, or null. What the rep entered here since is in
    ///     <see cref="TabletDay.FindClosure" />.
    /// </summary>
    public ClosedDaysDto? Closure { get; init; }

    /// <summary>Those of the snapshot's Agreed Ranges that the chain of a branch has, oldest first.</summary>
    public int[] AgreedRangeIds { get; init; } = [];

    /// <summary>Those of the snapshot's brands that the rep is a Specialist for there.</summary>
    public int[] SpecialistBrandIds { get; init; } = [];

    /// <summary>
    ///     The <see cref="OpenProspect.SubmissionId" /> of the rep's Prospect that it is or was. Null for any other, and in
    ///     a day saved by an older app.
    /// </summary>
    public Guid? ProspectId { get; init; }

    /// <summary>
    ///     Its active contacts by name, and how far each was with ordering online. What changed since is in
    ///     <see cref="TabletDay.FindContacts" />. Null in a day saved by an older app.
    /// </summary>
    public ContactAccountDto[]? Contacts { get; init; }

    /// <summary>
    ///     The one before <see cref="Position" />, which the rep can go back to, or none. Null in a day saved by an older app,
    ///     which doesn't say whether there is one.
    /// </summary>
    public RepPositionDto[]? EarlierPositions { get; init; }

    /// <summary>Set when the rep is a Specialist there, also when they own it. Null in a day saved by an older app.</summary>
    public SpecialistRoleDto? Specialist { get; init; }

    /// <summary>Set when the rep covers a visit there. Null in a day saved by an older app.</summary>
    public RepCoverDto? Cover { get; init; }

    /// <summary>
    ///     Set when it went to somebody else and a visit was left with the rep, as at the last Sync. What they did here since
    ///     is in <see cref="TabletDay.FindHandover" />. Null in a day saved by an older app.
    /// </summary>
    public RepHandoverDto? Handover { get; init; }

    /// <summary>Since when it is closed for good. Null while it is open, and in a day saved by an older app.</summary>
    public DateTimeOffset? ClosedAt { get; init; }

    /// <summary>Its page in the app. One that stands in for a Prospect has that one's.</summary>
    [JsonIgnore] public string Page => Match.Id == 0 ? $"prospects/{ProspectId}" : $"locations/{Match.Id}";

    /// <summary>
    ///     Says how far a reading is from where the location should be, or returns null when it is close enough or nobody
    ///     knows where that is. The rule is the website's.
    /// </summary>
    /// <param name="saved">Where it is now, with what the rep did here since the last Sync. Null while nobody has said.</param>
    public FarReadingDto? FindFar(ReadPositionDto reading, RepPositionDto? saved)
    {
        if ((TownPosition ?? (saved is null ? null : new PositionDto(saved.Latitude, saved.Longitude))) is not { } expected)
            return null;

        double distance = new GeoPosition(reading.Latitude, reading.Longitude)
            .DistanceKmTo(new GeoPosition(expected.Latitude, expected.Longitude));
        return distance > PositionRules.MaxExpectedKm
            ? new FarReadingDto(distance, TownPosition is null ? null : Town.Name)
            : null;
    }

    private SnapshotIndex<(Guid, string), UsualQuantity> UsualByProduct =>
        field?.Source == Usual ? field : field = new(Usual, row => (row.ProductId, row.Unit));

    /// <summary>What it usually orders of a product, or null when this is not a lot more. The rule is the website's.</summary>
    public decimal? FindExceeded(Guid productId, string unit, decimal quantity) =>
        UsualByProduct.Find((productId, unit))?.Quantity is { } usual &&
        quantity > 2m * usual
            ? usual
            : null;

    /// <summary>The line break keeps a word from matching the end of one name and the start of the next.</summary>
    internal string SearchText => field ??= $"{Match.Name}\n{Match.Town}\n{Match.Customer}".ToUpperInvariant();
}

/// <summary>The branches of a Master Location, and what they agreed to stock.</summary>
/// <param name="Branches">Those that were not closed for good.</param>
/// <param name="ClosedBranches">How many are left out of Branches.</param>
/// <param name="AgreedRanges">Oldest first.</param>
/// <param name="IsOrderStarted">Whether the rep had a multi-branch order there on the website.</param>
public sealed record SnapshotChain(
    ChainBranchDto[] Branches, int ClosedBranches, SnapshotRange[] AgreedRanges, bool IsOrderStarted)
{
    public ReviewedRange[] ReviewedRanges { get; init; } = [];

    /// <summary>
    ///     AgreedRanges and the archived ones, with when each was agreed, oldest first. Null in a day saved by an older app.
    /// </summary>
    public ChainRangeDto[]? AllAgreedRanges { get; init; }

    /// <summary>The Range Proposals that waited for Head Office, oldest first.</summary>
    public OpenRangeProposalDto[] Proposals { get; init; } = [];

    /// <summary>The Orders for the branches that the rep could still change, drafts first.</summary>
    public ChainOrderDto[] Orders { get; init; } = [];
}

/// <summary>Agreed ranges can be removed, other active ranges added, unless a decision is pending.</summary>
public sealed record ReviewedRange(int Id, string Name, bool IsArchived, bool IsAgreed, bool CanAdd, bool IsWaiting)
{
    [JsonIgnore] public bool CanPropose => !IsWaiting && (IsAgreed || CanAdd);
}

public sealed record SnapshotRange(int Id, string Name, Guid[] ProductIds);

/// <param name="Unit">What it is counted and sold in.</param>
/// <param name="ExpectedBack">Around when it should be back, while it is Temporarily Unavailable and that is known.</param>
/// <param name="BasePrice">What one cost at the last Sync, before any Price Tier.</param>
/// <param name="Minimum">The least that can be ordered.</param>
/// <param name="Step">How much each step above the minimum adds.</param>
/// <param name="RunOutRemaining">How much was left of a product in run-out, in its unit. Null for any other.</param>
/// <param name="IsRetired">Whether Head Office retired it, so that it is Unavailable whatever its Ranges are.</param>
/// <param name="Breaks">Every quantity break for the unit, smallest quantity first.</param>
public sealed record SnapshotProduct(
    Guid Id,
    string Sku,
    string Name,
    string Unit,
    int? CategoryId,
    string Availability,
    DateOnly? ExpectedBack,
    decimal BasePrice,
    decimal Minimum,
    decimal Step,
    decimal? RunOutRemaining,
    bool IsRetired,
    PriceStepDto[] Breaks)
{
    /// <summary>
    ///     Whether to label it <see cref="RepRangeDto.OutsideText" />. A day saved by an older app labels nothing.
    /// </summary>
    public bool IsOutsideRanges { get; init; }

    /// <summary>The active Ranges that it is in. Empty in a day saved by an older app.</summary>
    public int[] RangeIds { get; init; } = [];

    /// <summary>Its brands that the rep is a Specialist for, wherever that is.</summary>
    public int[] SpecialistBrandIds { get; init; } = [];

    internal string SearchText => field ??= $"{Name}\n{Sku}".ToUpperInvariant();

    internal MeasureDto Measure => new(Unit, Minimum, Step);

    /// <summary>What to say about a product that is not Active, or null.</summary>
    public string? NoticeText => Availability switch
    {
        AvailabilityNames.Unavailable => $"{AvailabilityNames.Text(Availability)}. You can still count it.",
        AvailabilityNames.TemporarilyUnavailable =>
            $"{AvailabilityNames.BackInStock(ExpectedBack)}. You can still count it.",
        _ => AvailabilityNames.Notice(Availability, null, Unit, [])
    };
}

/// <summary>A Call that the server had when the rep synced.</summary>
/// <param name="Channel">InPerson or Phone.</param>
/// <param name="RepName">Who recorded it, or null when the rep did.</param>
/// <param name="CompetitorNotes">Their text.</param>
public sealed record SnapshotCall(
    int Id,
    string Channel,
    DateTimeOffset At,
    string? RepName,
    bool IsFollowUp,
    string? PitchNotes,
    StockEntryDto[] Stock,
    string[] CompetitorNotes)
{
    /// <summary>The Competitor Notes, with what each is linked to, or only the texts in a day saved by an older app.</summary>
    public SavedNote[] Notes { get => field ?? SavedNote.FromTexts(CompetitorNotes); init; }

    /// <summary>The one-off visit that the Call was for, or null.</summary>
    public OneOffDto? OneOff { get; init; }

    /// <summary>What was recorded about campaigns. A day saved by an older app has none.</summary>
    public SnapshotOutcome[] Outcomes { get; init; } = [];

    /// <summary>What became of the Range changes that it proposed, or null when there were none.</summary>
    public SavedRangeReviewDto? RangeReview { get; init; }

    /// <summary>What a follow-up to it starts from. Null in a day saved by an older app.</summary>
    public SnapshotFollowUp? FollowUp { get; init; }
}

/// <param name="Original">The Call that it adds to: the one that it is recorded from, or the first when that is a follow-up.</param>
/// <param name="NotChecked">The products that nobody had checked on that Call or on its follow-ups.</param>
public sealed record SnapshotFollowUp(LinkedCallDto Original, Guid[] NotChecked);

/// <summary>What was recorded on a Call about a campaign.</summary>
/// <param name="CompletedVisit">Whether the campaign's visit was made on the Call.</param>
public sealed record SnapshotOutcome(string Campaign, string Outcome, bool CompletedVisit);

/// <summary>A Draft Order that waited on the website when the rep synced. Its Location can be somebody else's by now.</summary>
/// <param name="At">When the rep started it.</param>
/// <param name="Products">How many products are on it.</param>
/// <param name="OrderedBy">The Master Location that ordered it for this branch, or null when the Location did.</param>
/// <param name="CanContinue">Whether the rep could still submit it. Otherwise they can only delete it.</param>
public sealed record WaitingDraft(
    int Id, int LocationId, string Location, string Customer, string Town, DateTimeOffset At, int Products, string? OrderedBy,
    bool CanContinue);

/// <summary>An Order that the server had when the rep synced.</summary>
/// <param name="State">Pending, Accepted, Held, Rejected or Cancelled.</param>
/// <param name="TakenBy">Who took it, or null when the rep did.</param>
/// <param name="Total">Without tax, after its offers.</param>
public sealed record SnapshotOrder(
    int Id, string State, DateTimeOffset At, string? TakenBy, decimal Total, SnapshotOrderLine[] Lines)
{
    /// <summary>How much was sent, as in <see cref="DespatchProgressNames" />. None in a day saved by an older app.</summary>
    public string Despatched { get; init; } = "None";

    /// <summary>The Master Location that ordered it for this branch, or null when the Location did.</summary>
    public string? OrderedBy { get; init; }

    /// <summary>The Call that it was taken on, or null when there was none, and in a day saved by an older app.</summary>
    public LinkedCallDto? Call { get; init; }

    /// <summary>Null in a day saved by an older app.</summary>
    public DateTimeOffset? SubmittedAt { get; init; }

    /// <summary>When it is accepted, or null unless it was Pending.</summary>
    public DateTimeOffset? CutOffAt { get; init; }

    public DateTimeOffset? AcceptedAt { get; init; }
    public DateTimeOffset? RejectedAt { get; init; }

    /// <summary>Why Head Office rejected it, or null.</summary>
    public string? RejectionReason { get; init; }

    public bool IsFlagged { get; init; }
    public string? FlagNote { get; init; }

    /// <summary>What its offers take off together.</summary>
    public decimal OfferDiscount { get; init; }

    /// <summary>Those offers, and the ones that give something free. Null in a day saved by an older app.</summary>
    public OrderOfferDto[]? Offers { get; init; }

    /// <summary>What was taken off at the order cut-off. The snapshot has the names of the products.</summary>
    public NotSuppliedLineDto[] NotSupplied { get; init; } = [];

    /// <summary>
    ///     Whether the customer knew at the last Sync what was taken off. What the rep did here since is in
    ///     <see cref="TabletDay.DescribeTelling" />. Null when nothing was, and in a day saved by an older app.
    /// </summary>
    public SnapshotTelling? Telling { get; init; }

    [JsonIgnore] public string StateName => DespatchProgressNames.DescribeState(State, Despatched);
    [JsonIgnore] public string? StateText => SavedOrderStates.Explain(State, Despatched, NotSupplied.Length > 0);
}

/// <summary>What became of telling a customer what was taken off an Order at its cut-off.</summary>
/// <param name="RemovedAt">When it was taken off.</param>
/// <param name="ToldAt">When a rep said that they told the customer, or null while they have not.</param>
/// <param name="SettledAt">When the first Call at the Location after the cut-off was, which settles it too, or null.</param>
/// <param name="IsReadersToTell">Whether it is for the signed-in rep to tell them.</param>
/// <param name="IsOnline">Whether the customer placed the Order themselves.</param>
public sealed record SnapshotTelling(
    DateTimeOffset RemovedAt, DateTimeOffset? ToldAt, DateTimeOffset? SettledAt, bool IsReadersToTell, bool IsOnline);

/// <param name="IsFree">Whether the rep or an offer gave it free of charge.</param>
public sealed record SnapshotOrderLine(Guid ProductId, decimal Quantity, string Unit, decimal UnitPrice, bool IsFree)
{
    /// <summary>Whether it is the free reward of an offer. IsFree is then true too.</summary>
    public bool IsReward { get; init; }

    /// <summary>Null when the rep did not lower the price.</summary>
    public SavedOverrideDto? Override { get; init; }

    /// <summary>What was sent of it, earliest first.</summary>
    public LineDespatchDto[] Despatches { get; init; } = [];

    /// <summary>The same as the website has it, without the product.</summary>
    internal SavedOrderLineDto ToSaved() => new(ProductId, null, Quantity, Unit, UnitPrice, Despatches)
    {
        IsFree = IsFree, IsReward = IsReward, Override = Override
    };
}

public sealed record UsualQuantity(Guid ProductId, string Unit, decimal Quantity);

public sealed record SnapshotReplacement(Guid ProductId, Guid ReplacementId);

/// <summary>Reads and writes JSON without reflection, which the published app does not have.</summary>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, RespectRequiredConstructorParameters = true, RespectNullableAnnotations = true)]
[JsonSerializable(typeof(RepSnapshot))]
[JsonSerializable(typeof(TabletSession))]
[JsonSerializable(typeof(CapturedCall))]
[JsonSerializable(typeof(CallUpload))]
[JsonSerializable(typeof(CapturedOrder))]
[JsonSerializable(typeof(OrderUpload))]
[JsonSerializable(typeof(CapturedLead))]
[JsonSerializable(typeof(LeadUpload))]
[JsonSerializable(typeof(CapturedLeadUpdate))]
[JsonSerializable(typeof(LeadUpdateUpload))]
[JsonSerializable(typeof(CapturedProspect))]
[JsonSerializable(typeof(ProspectUpload))]
[JsonSerializable(typeof(CapturedProspectUpdate))]
[JsonSerializable(typeof(ProspectUpdateUpload))]
[JsonSerializable(typeof(CapturedPosition))]
[JsonSerializable(typeof(PositionUpload))]
[JsonSerializable(typeof(CapturedPositionCorrection))]
[JsonSerializable(typeof(PositionCorrectionUpload))]
[JsonSerializable(typeof(CapturedMove))]
[JsonSerializable(typeof(MoveUpload))]
[JsonSerializable(typeof(CapturedClosure))]
[JsonSerializable(typeof(ClosureUpload))]
[JsonSerializable(typeof(CapturedDuration))]
[JsonSerializable(typeof(DurationUpload))]
[JsonSerializable(typeof(CapturedDecision))]
[JsonSerializable(typeof(DecisionUpload))]
[JsonSerializable(typeof(CapturedSequence))]
[JsonSerializable(typeof(SequenceUpload))]
[JsonSerializable(typeof(CapturedBranchOrder))]
[JsonSerializable(typeof(BranchOrderUpload))]
[JsonSerializable(typeof(CapturedInvitation))]
[JsonSerializable(typeof(InvitationUpload))]
[JsonSerializable(typeof(CapturedAccountRequest))]
[JsonSerializable(typeof(AccountRequestUpload))]
[JsonSerializable(typeof(CapturedAnswer))]
[JsonSerializable(typeof(AnswerUpload))]
[JsonSerializable(typeof(RequestList))]
[JsonSerializable(typeof(SentWork))]
[JsonSerializable(typeof(ReminderTimes))]
internal sealed partial class TabletJson : JsonSerializerContext;
