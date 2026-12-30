using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.Pricing;

/// <summary>What a promotion offers, to whom and on which days.</summary>
/// <param name="EndsOn">The last day, or null when it runs until Head Office ends it.</param>
/// <param name="PriceTiers">The names of the tiers whose customers it is for.</param>
/// <param name="Customers">The names of the customers that it is for. Without tiers and customers it is for everyone.</param>
internal sealed record PromotionSummary(
    int Id,
    PromotionTerms Terms,
    DateOnly StartsOn,
    DateOnly? EndsOn,
    IReadOnlyList<string> PriceTiers,
    IReadOnlyList<string> Customers)
{
    /// <summary>
    ///     Describes a promotion that was loaded <see cref="PromotionQueries.WithNames">with names</see> and
    ///     <see cref="PromotionQueries.WithAudience">with its audience</see>.
    /// </summary>
    public static PromotionSummary Of(Promotion promotion) => new(
        promotion.Id,
        PromotionTerms.Of(promotion),
        promotion.StartsOn,
        promotion.EndsOn,
        [.. promotion.PriceTiers.Select(chosen => chosen.Tier.Name).Order(StringComparer.OrdinalIgnoreCase)],
        [.. promotion.Customers.Select(chosen => chosen.Customer.Name).Order(StringComparer.OrdinalIgnoreCase)]);
}

/// <summary>Where a promotion is in its life. Each one is in exactly one of these.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<PromotionStatus>))]
internal enum PromotionStatus
{
    /// <summary>It counts today.</summary>
    Live,

    /// <summary>Its first day is still to come.</summary>
    Scheduled,

    /// <summary>Its last day has passed, or Head Office ended it, perhaps before it started.</summary>
    Ended
}

/// <param name="ProductCount">
///     How many products can count towards it, with the reward. Null for a promotion on whole orders.
/// </param>
/// <param name="Obstacle">Why no order can earn it now, or null. It is always null for one that has ended.</param>
/// <param name="EndedEarlyOn">The day on which Head Office ended it, or null when it did not.</param>
/// <param name="IsCancelled">Whether Head Office ended it before it started.</param>
internal sealed record ListedPromotion(
    PromotionSummary Promotion,
    int? ProductCount,
    PromotionObstacle? Obstacle,
    DateOnly? EndedEarlyOn,
    bool IsCancelled);

/// <param name="Next">The id to continue after, or null on the last page.</param>
internal sealed record PromotionPage(IReadOnlyList<ListedPromotion> Items, int? Next);

/// <summary>
///     Who a new promotion is for and when it counts, already checked by <see cref="PromotionEndpoints" />. It is for every
///     customer without tiers and customers.
/// </summary>
/// <param name="StartsOn">The first day, or null to start now.</param>
/// <param name="EndsOn">The last day, or null to run until Head Office ends it.</param>
internal sealed record NewReach(
    DateOnly? StartsOn, DateOnly? EndsOn, IReadOnlyCollection<int> PriceTierIds, IReadOnlyCollection<int> CustomerIds)
{
    /// <summary>Every customer, from now on.</summary>
    public static readonly NewReach Everyone = new(null, null, [], []);
}

internal sealed record TierChoice(int Id, string Name);

/// <summary>What Head Office can choose from to set who a promotion is for.</summary>
/// <param name="Today">The day in Ireland that this was read on.</param>
/// <param name="Chosen">The customers that are chosen already.</param>
/// <param name="Found">Others whose name has the text that was searched for.</param>
/// <param name="HasMore">Whether more customers were found than Found has.</param>
internal sealed record AudienceChoices(
    DateOnly Today,
    IReadOnlyList<TierChoice> PriceTiers,
    IReadOnlyList<CustomerSummary> Chosen,
    IReadOnlyList<CustomerSummary> Found,
    bool HasMore);

/// <summary>
///     A Buy X Get Y promotion to create, already checked by <see cref="PromotionEndpoints" />. The units are those that
///     the caller saw. RewardPrice is zero for a free reward.
/// </summary>
internal sealed record NewPromotion(
    string Name,
    Guid? TriggerProductId,
    int? TriggerRangeId,
    decimal TriggerQuantity,
    UnitOfMeasure TriggerUnit,
    Guid RewardProductId,
    decimal RewardQuantity,
    UnitOfMeasure RewardUnit,
    decimal RewardPrice,
    int? MaxRepeats);

/// <summary>A product for a new bundle. The unit is the one that the caller saw.</summary>
internal sealed record NewBundleItem(Guid ProductId, decimal Quantity, UnitOfMeasure Unit);

/// <summary>
///     A Mix and Match promotion to create, already checked by <see cref="PromotionEndpoints" />. It has a range, a category
///     or products to choose from.
/// </summary>
internal sealed record NewMixAndMatch(
    string Name, int Quantity, decimal Price, int? RangeId, int? CategoryId, IReadOnlyCollection<Guid> ProductIds);

internal enum AddPromotionStatus
{
    Added,

    /// <summary>
    ///     A product, tier or customer does not exist, or the range or category does not or is archived.
    /// </summary>
    NotFound,

    /// <summary>A product is sold by another unit than the caller saw, or by measure in a mix and match.</summary>
    UnitChanged,

    /// <summary>
    ///     Nobody could order the quantity of the reward or of a product in the bundle, because of its minimum or step.
    /// </summary>
    QuantityNotAllowed,

    /// <summary>The price is not below what the reward, the bundle or the dearest mix costs at base prices.</summary>
    PriceNotLower,

    /// <summary>A promotion that is live or scheduled has the name.</summary>
    DuplicateName,

    /// <summary>Another promotion beats it, which the caller has not seen yet. Nothing is saved.</summary>
    Beaten
}

/// <param name="Overlaps">The promotions that beat it, when that is why it was not added.</param>
internal readonly record struct AddPromotionResult(
    AddPromotionStatus Status, int? Id = null, IReadOnlyList<PromotionOverlap>? Overlaps = null);

internal static class PromotionQueries
{
    /// <summary>Finds the promotions that count today for the customer that a location belongs to.</summary>
    public static IQueryable<Promotion> LiveFor(this OrderingDbContext db, int locationId, DateOnly today)
    {
        IQueryable<int> customer = db.Locations.Where(l => l.Id == locationId).Select(l => l.CustomerId);
        return db.LiveOn(today)
            .Where(p => (!p.PriceTiers.Any() && !p.Customers.Any()) ||
                p.Customers.Any(chosen => customer.Contains(chosen.CustomerId)) ||
                p.PriceTiers.Any(chosen => db.CustomerPriceTiers.Any(
                    link => link.TierId == chosen.TierId && customer.Contains(link.CustomerId))));
    }

    /// <summary>Finds live promotions when the customer is already known for a group of locations.</summary>
    public static IQueryable<Promotion> LiveForCustomer(this OrderingDbContext db, int customerId, DateOnly today) =>
        db.LiveOn(today)
            .Where(p => (!p.PriceTiers.Any() && !p.Customers.Any()) ||
                p.Customers.Any(chosen => chosen.CustomerId == customerId) ||
                p.PriceTiers.Any(chosen => db.CustomerPriceTiers.Any(
                    link => link.TierId == chosen.TierId && link.CustomerId == customerId)));

    private static IQueryable<Promotion> LiveOn(this OrderingDbContext db, DateOnly today) =>
        db.Promotions.NotOver(today).Where(p => p.StartsOn <= today);

    /// <summary>Finds the promotions that are live or scheduled.</summary>
    public static IQueryable<Promotion> NotOver(this IQueryable<Promotion> promotions, DateOnly today) =>
        promotions.Where(p => p.EndedAtUtc == null && (p.EndsOn == null || p.EndsOn >= today));

    /// <summary>Loads what <see cref="PromotionTerms.Of" /> needs.</summary>
    public static IQueryable<Promotion> WithNames(this IQueryable<Promotion> promotions) =>
        promotions
            .Include(p => ((BuyXGetYPromotion)p).TriggerProduct)
            .Include(p => ((BuyXGetYPromotion)p).TriggerRange)
            .Include(p => ((BuyXGetYPromotion)p).RewardProduct)
            .Include(p => ((BundlePromotion)p).Items).ThenInclude(item => item.Product)
            .Include(p => ((MixAndMatchPromotion)p).Range)
            .Include(p => ((MixAndMatchPromotion)p).Category)
            .Include(p => ((MixAndMatchPromotion)p).Products).ThenInclude(product => product.Product)
            .AsSplitQuery();

    /// <summary>Loads the tiers and customers that promotions are for.</summary>
    public static IQueryable<Promotion> WithAudience(this IQueryable<Promotion> promotions) =>
        promotions
            .Include(p => p.PriceTiers).ThenInclude(chosen => chosen.Tier)
            .Include(p => p.Customers).ThenInclude(chosen => chosen.Customer);
}

/// <summary>
///     Creates, lists and ends promotions. A promotion starts and stops counting for drafts by itself when its days begin
///     and end in Ireland, and at once when Head Office ends it. A submitted order keeps what it has.
/// </summary>
internal sealed class PromotionStore(OrderingDbContext db, TimeProvider timeProvider)
{
    /// <summary>How many of the customers that a search finds are shown.</summary>
    public const int MaxCustomersFound = 20;

    private DateOnly Today => new BusinessCalendar(timeProvider).Today;

    /// <summary>
    ///     Lists the promotions with one status: the live ones by name, the scheduled ones with the first to start first,
    ///     and the ended ones with the last to end first. Only the ended ones come in pages, because they add up.
    /// </summary>
    /// <param name="after">The ended promotion to continue after, or null for the first page.</param>
    public async Task<PromotionPage> ListAsync(
        PromotionStatus status = PromotionStatus.Live, int? after = null, CancellationToken cancellationToken = default)
    {
        DateOnly today = Today;
        IQueryable<Promotion> wanted = db.Promotions.NotOver(today);
        int? next = null;
        if (status == PromotionStatus.Ended)
        {
            (int[] pageIds, next) = await ReadEndedPageAsync(today, after, cancellationToken);
            wanted = db.Promotions.Where(p => pageIds.Contains(p.Id));
        }
        else
        {
            wanted = status == PromotionStatus.Live
                ? wanted.Where(p => p.StartsOn <= today)
                : wanted.Where(p => p.StartsOn > today);
        }

        List<Promotion> promotions =
            await wanted.AsNoTracking().WithNames().WithAudience().ToListAsync(cancellationToken);
        IReadOnlyDictionary<int, PromotionProductState> products =
            await new PromotionProducts(db).ReadAsync(promotions, cancellationToken);
        IOrderedEnumerable<Promotion> ordered = status switch
        {
            PromotionStatus.Live => promotions.OrderBy(p => p.NormalizedName, StringComparer.Ordinal),
            PromotionStatus.Scheduled => promotions.OrderBy(p => p.StartsOn)
                .ThenBy(p => p.NormalizedName, StringComparer.Ordinal),
            _ => promotions.OrderByDescending(p => EndOf(p.EndedAtUtc, p.EndsOn)).ThenByDescending(p => p.Id)
        };
        return new PromotionPage([.. ordered.Select(Describe)], next);

        ListedPromotion Describe(Promotion promotion)
        {
            // Freeing the name of one whose last day has passed sets when it ended too, to the end of that day.
            DateTimeOffset? endedEarly =
                promotion.EndsOn is { } last && promotion.EndedAtUtc >= BusinessCalendar.StartOf(last.AddDays(1))
                    ? null
                    : promotion.EndedAtUtc;
            PromotionProductState state = products[promotion.Id];
            return new ListedPromotion(
                PromotionSummary.Of(promotion),
                state.Count,
                status == PromotionStatus.Ended ? null : state.Obstacle,
                endedEarly is { } moment ? DateOnly.FromDateTime(BusinessCalendar.ToLocal(moment).DateTime) : null,
                endedEarly < BusinessCalendar.StartOf(promotion.StartsOn));
        }
    }

    /// <summary>Finds the ids on a page of ended promotions, last to end first.</summary>
    private async Task<(int[] Ids, int? Next)> ReadEndedPageAsync(
        DateOnly today, int? after, CancellationToken cancellationToken)
    {
        // Read at most a page plus one from each index. Merge in Irish time so a scheduled end
        // is exactly midnight after its last day, even across a clock change.
        const int take = CursorPagination.DefaultPageLimit + 1;
        IQueryable<Promotion> stopped = db.Promotions.Where(p => p.EndedAtUtc != null);
        IQueryable<Promotion> expired = db.Promotions.Where(p => p.EndedAtUtc == null && p.EndsOn < today);
        if (after is { } id)
        {
            var cursor = await db.Promotions.Where(p => p.Id == id && (p.EndedAtUtc != null || p.EndsOn < today))
                .Select(p => new { p.EndedAtUtc, p.EndsOn })
                .SingleOrDefaultAsync(cancellationToken);
            if (cursor is not null)
            {
                DateTimeOffset moment = EndOf(cursor.EndedAtUtc, cursor.EndsOn);
                DateOnly day = BusinessCalendar.DayOf(moment);
                DateOnly last = day.AddDays(-1);
                bool afterMidnight = moment > BusinessCalendar.StartOf(day);
                stopped = stopped.Where(p => p.EndedAtUtc < moment || (p.EndedAtUtc == moment && p.Id < id));
                expired = expired.Where(p => p.EndsOn < last || (p.EndsOn == last && (afterMidnight || p.Id < id)));
            }
        }

        var early = await stopped.OrderByDescending(p => p.EndedAtUtc).ThenByDescending(p => p.Id)
            .Select(p => new { p.Id, p.EndedAtUtc, p.EndsOn }).Take(take).ToListAsync(cancellationToken);
        var scheduled = await expired.OrderByDescending(p => p.EndsOn).ThenByDescending(p => p.Id)
            .Select(p => new { p.Id, p.EndedAtUtc, p.EndsOn }).Take(take).ToListAsync(cancellationToken);
        List<int> page = [.. early.Concat(scheduled)
            .OrderByDescending(p => EndOf(p.EndedAtUtc, p.EndsOn)).ThenByDescending(p => p.Id)
            .Take(take).Select(p => p.Id)];
        return CursorPagination.TrimLookahead(page, CursorPagination.DefaultPageLimit) ? ([.. page], page[^1]) : ([.. page], null);
    }

    /// <summary>Returns the moment when a promotion that is over stopped counting.</summary>
    private static DateTimeOffset EndOf(DateTimeOffset? endedAt, DateOnly? endsOn) =>
        endedAt ?? BusinessCalendar.StartOf(endsOn!.Value.AddDays(1));

    /// <summary>Reads what the audience of a new promotion can be.</summary>
    /// <param name="find">Part of the name of customers to find, or null to find none.</param>
    /// <param name="chosenIds">The customers that are chosen already. Those that do not exist are left out.</param>
    public async Task<AudienceChoices> ReadChoicesAsync(
        string? find, IReadOnlyCollection<int> chosenIds, CancellationToken cancellationToken = default)
    {
        List<TierChoice> tiers = await db.PriceTiers.AsNoTracking()
            .OrderBy(tier => tier.NormalizedName)
            .Select(tier => new TierChoice(tier.Id, tier.Name))
            .ToListAsync(cancellationToken);
        List<CustomerSummary> chosen = chosenIds.Count == 0
            ? []
            : await ListCustomersAsync(db.Customers.Where(c => chosenIds.Contains(c.Id)));
        List<CustomerSummary> found = [];
        if (!string.IsNullOrWhiteSpace(find))
        {
            string text = NameRules.Normalize(find.Trim());
            found = await ListCustomersAsync(db.Customers
                .Where(c => !c.IsProspect && c.NormalizedName.Contains(text) && !chosenIds.Contains(c.Id))
                .OrderBy(c => c.NormalizedName)
                .Take(MaxCustomersFound + 1));
        }

        bool hasMore = CursorPagination.TrimLookahead(found, MaxCustomersFound);
        return new AudienceChoices(Today, tiers, chosen, found, hasMore);

        Task<List<CustomerSummary>> ListCustomersAsync(IQueryable<Customer> customers) =>
            customers.AsNoTracking()
                .OrderBy(c => c.NormalizedName)
                .Select(c => new CustomerSummary(c.Id, c.Name))
                .ToListAsync(cancellationToken);
    }

    /// <param name="seen">
    ///     The promotions that the caller knows beat this one, or null to add it whatever beats it. This is the same for
    ///     every kind of promotion.
    /// </param>
    public async Task<AddPromotionResult> AddAsync(
        NewPromotion added,
        NewReach? reach = null,
        IReadOnlyCollection<int>? seen = null,
        CancellationToken cancellationToken = default)
    {
        Guid[] productIds = [added.RewardProductId, .. added.TriggerProductId is { } id ? [id] : Array.Empty<Guid>()];
        Dictionary<Guid, SoldProduct> products = await ReadProductsAsync(productIds, cancellationToken);
        if (productIds.Any(productId => !products.ContainsKey(productId)) ||
            (added.TriggerRangeId is { } rangeId &&
             !await db.ProductRanges.AnyAsync(r => r.Id == rangeId && !r.IsArchived, cancellationToken)))
            return new AddPromotionResult(AddPromotionStatus.NotFound);

        SoldProduct reward = products[added.RewardProductId];
        if (reward.Measure.Unit != added.RewardUnit ||
            (added.TriggerProductId is { } triggerId && products[triggerId].Measure.Unit != added.TriggerUnit))
            return new AddPromotionResult(AddPromotionStatus.UnitChanged);
        if (!reward.Measure.Allows(added.RewardQuantity))
            return new AddPromotionResult(AddPromotionStatus.QuantityNotAllowed);
        if (added.RewardPrice >= reward.UnitPrice)
            return new AddPromotionResult(AddPromotionStatus.PriceNotLower);

        return await InsertAsync(new BuyXGetYPromotion
        {
            Name = added.Name,
            NormalizedName = NameRules.Normalize(added.Name),
            TriggerProductId = added.TriggerProductId,
            TriggerRangeId = added.TriggerRangeId,
            TriggerQuantity = added.TriggerQuantity,
            TriggerUnit = added.TriggerUnit,
            RewardProductId = added.RewardProductId,
            RewardQuantity = added.RewardQuantity,
            RewardUnit = added.RewardUnit,
            RewardPrice = added.RewardPrice,
            MaxRepeats = added.MaxRepeats,
            CreatedAtUtc = timeProvider.GetUtcNow()
        }, reach ?? NewReach.Everyone, seen, cancellationToken);
    }

    /// <summary>Creates a bundle of different products, already checked by <see cref="PromotionEndpoints" />.</summary>
    /// <param name="price">What one set costs, without tax.</param>
    public async Task<AddPromotionResult> AddBundleAsync(
        string name,
        decimal price,
        IReadOnlyCollection<NewBundleItem> items,
        NewReach? reach = null,
        IReadOnlyCollection<int>? seen = null,
        CancellationToken cancellationToken = default)
    {
        Dictionary<Guid, SoldProduct> products =
            await ReadProductsAsync([.. items.Select(item => item.ProductId)], cancellationToken);
        if (products.Count != items.Count)
            return new AddPromotionResult(AddPromotionStatus.NotFound);
        if (items.Any(item => products[item.ProductId].Measure.Unit != item.Unit))
            return new AddPromotionResult(AddPromotionStatus.UnitChanged);
        if (items.Any(item => !products[item.ProductId].Measure.Allows(item.Quantity)))
            return new AddPromotionResult(AddPromotionStatus.QuantityNotAllowed);
        if (price >= items.Sum(item => Quantities.Cost(item.Quantity, products[item.ProductId].UnitPrice)))
            return new AddPromotionResult(AddPromotionStatus.PriceNotLower);

        return await InsertAsync(new BundlePromotion
        {
            Name = name,
            NormalizedName = NameRules.Normalize(name),
            BundlePrice = price,
            Items =
            [
                .. items.Select(item => new BundleItem
                {
                    ProductId = item.ProductId, Quantity = item.Quantity, Unit = item.Unit
                })
            ],
            CreatedAtUtc = timeProvider.GetUtcNow()
        }, reach ?? NewReach.Everyone, seen, cancellationToken);
    }

    /// <summary>
    ///     Creates a mix and match. A range or category without products can get them later, so its price is not checked.
    /// </summary>
    public async Task<AddPromotionResult> AddMixAndMatchAsync(
        NewMixAndMatch added,
        NewReach? reach = null,
        IReadOnlyCollection<int>? seen = null,
        CancellationToken cancellationToken = default)
    {
        IQueryable<CatalogItem> members;
        if (added.RangeId is { } rangeId)
        {
            if (!await db.ProductRanges.AnyAsync(r => r.Id == rangeId && !r.IsArchived, cancellationToken))
                return new AddPromotionResult(AddPromotionStatus.NotFound);
            members = db.CatalogItems.Where(item =>
                db.RangeProducts.Any(link => link.RangeId == rangeId && link.ProductId == item.Id));
        }
        else if (added.CategoryId is { } categoryId)
        {
            CategoryTree tree = await new CategoryStore(db).LoadTreeAsync(cancellationToken);
            if (tree.Find(categoryId) is not { IsArchived: false } category)
                return new AddPromotionResult(AddPromotionStatus.NotFound);
            int?[] categoryIds = [.. tree.WithDescendants(category).Select(node => (int?)node.Id)];
            members = db.CatalogItems.Where(item => categoryIds.Contains(item.CategoryId));
        }
        else
        {
            Guid[] productIds = [.. added.ProductIds];
            members = db.CatalogItems.Where(item => productIds.Contains(item.Id));
            if (await members.CountAsync(cancellationToken) != productIds.Length)
                return new AddPromotionResult(AddPromotionStatus.NotFound);
            if (await members.AnyAsync(item => item.Unit != UnitOfMeasure.Each, cancellationToken))
                return new AddPromotionResult(AddPromotionStatus.UnitChanged);
        }

        decimal? dearest = await members.Where(item => item.Unit == UnitOfMeasure.Each)
            .MaxAsync(item => (decimal?)item.UnitPrice, cancellationToken);
        if (added.Price >= added.Quantity * dearest)
            return new AddPromotionResult(AddPromotionStatus.PriceNotLower);

        return await InsertAsync(new MixAndMatchPromotion
        {
            Name = added.Name,
            NormalizedName = NameRules.Normalize(added.Name),
            SetQuantity = added.Quantity,
            SetPrice = added.Price,
            RangeId = added.RangeId,
            CategoryId = added.CategoryId,
            Products = [.. added.ProductIds.Select(id => new MixAndMatchProduct { ProductId = id })],
            CreatedAtUtc = timeProvider.GetUtcNow()
        }, reach ?? NewReach.Everyone, seen, cancellationToken);
    }

    /// <summary>Creates a spend threshold, already checked by <see cref="PromotionEndpoints" />.</summary>
    public Task<AddPromotionResult> AddSpendThresholdAsync(
        string name,
        decimal minimumSpend,
        decimal discount,
        NewReach? reach = null,
        IReadOnlyCollection<int>? seen = null,
        CancellationToken cancellationToken = default) =>
        InsertAsync(new SpendThresholdPromotion
        {
            Name = name,
            NormalizedName = NameRules.Normalize(name),
            MinimumSpend = minimumSpend,
            OrderDiscount = discount,
            CreatedAtUtc = timeProvider.GetUtcNow()
        }, reach ?? NewReach.Everyone, seen, cancellationToken);

    private sealed record SoldProduct(Guid Id, decimal UnitPrice, ProductMeasure Measure);

    private Task<Dictionary<Guid, SoldProduct>> ReadProductsAsync(Guid[] productIds, CancellationToken cancellationToken) =>
        db.CatalogItems.AsNoTracking()
            .Where(item => productIds.Contains(item.Id))
            .Select(item => new SoldProduct(
                item.Id, item.UnitPrice, new ProductMeasure(item.Unit, item.MinimumQuantity, item.QuantityStep)))
            .ToDictionaryAsync(item => item.Id, cancellationToken);

    /// <summary>Adds a promotion for its audience, unless one that is live or scheduled has its name.</summary>
    private async Task<AddPromotionResult> InsertAsync(
        Promotion promotion, NewReach reach, IReadOnlyCollection<int>? seen, CancellationToken cancellationToken)
    {
        if (await db.PriceTiers.CountAsync(tier => reach.PriceTierIds.Contains(tier.Id), cancellationToken) !=
            reach.PriceTierIds.Count ||
            await db.Customers.CountAsync(customer => reach.CustomerIds.Contains(customer.Id), cancellationToken) !=
            reach.CustomerIds.Count)
            return new AddPromotionResult(AddPromotionStatus.NotFound);

        DateOnly today = Today;
        promotion.StartsOn = reach.StartsOn ?? today;
        promotion.EndsOn = reach.EndsOn;
        promotion.PriceTiers = [.. reach.PriceTierIds.Select(id => new PromotionPriceTier { TierId = id })];
        promotion.Customers = [.. reach.CustomerIds.Select(id => new PromotionCustomer { CustomerId = id })];

        IQueryable<Promotion> same =
            db.Promotions.Where(p => p.NormalizedName == promotion.NormalizedName && p.EndedAtUtc == null);
        await FreeNameAsync(same, today, cancellationToken);
        if (await same.AnyAsync(cancellationToken))
            return new AddPromotionResult(AddPromotionStatus.DuplicateName);
        if (seen is not null)
        {
            IReadOnlyList<PromotionOverlap> overlaps =
                await new PromotionOverlaps(db).FindAsync(promotion, today, cancellationToken);
            if (overlaps.Any(overlap => !seen.Contains(overlap.Promotion.Id)))
                return new AddPromotionResult(AddPromotionStatus.Beaten, Overlaps: overlaps);
        }

        return await db.TryInsertAsync(promotion, () => same.AnyAsync(cancellationToken), cancellationToken)
            ? new AddPromotionResult(AddPromotionStatus.Added, promotion.Id)
            : new AddPromotionResult(AddPromotionStatus.DuplicateName);
    }

    /// <summary>
    ///     Marks a promotion as ended when its last day has passed, because the index on names only looks at that. Until
    ///     someone wants its name again, nothing depends on it.
    /// </summary>
    private async Task FreeNameAsync(IQueryable<Promotion> same, DateOnly today, CancellationToken cancellationToken)
    {
        var over = await same.Where(p => p.EndsOn < today)
            .Select(p => new { p.Id, EndsOn = p.EndsOn!.Value })
            .SingleOrDefaultAsync(cancellationToken);
        if (over is null)
            return;

        DateTimeOffset endedAt = BusinessCalendar.StartOf(over.EndsOn.AddDays(1));
        await same.Where(p => p.Id == over.Id)
            .ExecuteUpdateAsync(p => p.SetProperty(x => x.EndedAtUtc, endedAt), cancellationToken);
    }

    /// <summary>
    ///     Ends a promotion now, or stops a scheduled one from starting. Doing it again keeps the first time, and one whose
    ///     last day has passed stays as it is. Returns false when there is none.
    /// </summary>
    public async Task<bool> EndAsync(int promotionId, CancellationToken cancellationToken = default)
    {
        DateTimeOffset now = timeProvider.GetUtcNow();
        return await db.Promotions.NotOver(Today).Where(p => p.Id == promotionId)
                .ExecuteUpdateAsync(p => p.SetProperty(x => x.EndedAtUtc, now), cancellationToken) > 0 ||
            await db.Promotions.AnyAsync(p => p.Id == promotionId, cancellationToken);
    }
}
