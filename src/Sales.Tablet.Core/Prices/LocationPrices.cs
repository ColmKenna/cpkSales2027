using Sales.Api.Features.Catalog;
using Sales.Api.Features.Pricing;
using Sales.Api.Features.Tablet;
using Sales.Api.Features.Visits;
using Sales.Tablet.Core.Day;

namespace Sales.Tablet.Core.Prices;

/// <summary>
///     Works out what products cost at a location on a day, from the snapshot alone. The rules are the server's own files.
///     What this adds is what the server reads from its database: which tiers, breaks and promotions there are.
/// </summary>
public sealed class LocationPrices
{
    /// <summary>How many offers within reach an Order shows at most, as on the website.</summary>
    private const int MaxWithinReach = 5;

    /// <summary>How many times a chain of replacements goes on, as on the website.</summary>
    private const int MaxReplacementSteps = 5;

    private readonly RepSnapshot _snapshot;
    private readonly SnapshotPrices _prices;
    private readonly Dictionary<int, PromotionTermsDto> _terms;

    /// <param name="day">The day that the Order is taken on, which decides the promotions.</param>
    /// <param name="givenSince">What the rep gave free in that month that the snapshot doesn't count.</param>
    /// <param name="takenSince">What the rep's own Orders took of products in run-out that the snapshot doesn't count.</param>
    public LocationPrices(
        RepSnapshot snapshot,
        SnapshotLocation location,
        DateOnly day,
        decimal givenSince = 0m,
        (Guid ProductId, decimal Quantity)[]? takenSince = null)
    {
        Dictionary<Guid, decimal> taken = (takenSince ?? []).ToDictionary(own => own.ProductId, own => own.Quantity);
        _snapshot = snapshot;
        SnapshotPricing pricing = snapshot.Pricing;
        var promotions = pricing.Promotions
            .Select(promotion => (promotion.Terms, Facts: ToFacts(promotion)))
            .Where(promotion => promotion.Facts.CountsFor(location.CustomerId, location.PriceTierIds, day))
            .ToArray();
        _terms = promotions.ToDictionary(promotion => promotion.Facts.Id, promotion => promotion.Terms);
        _prices = new SnapshotPrices(
            id => snapshot.FindProduct(id) is { } product
                ? ToFacts(product, taken.GetValueOrDefault(id))
                : null,
            [.. pricing.PriceTiers.Where(tier => location.PriceTierIds.Contains(tier.Id)).Select(ToFacts)],
            [.. promotions.Select(promotion => promotion.Facts)]);
        FreeRemaining = Math.Max(0m, SnapshotPrices.FreeOn(
            day, snapshot.TakenAt, pricing.FreeRemaining, pricing.FreePerMonth) - givenSince);
    }

    public decimal DiscountPercent => _snapshot.Pricing.DiscountPercent;

    /// <summary>How much the rep may give free of charge in the month of the day.</summary>
    public decimal FreeRemaining { get; }

    /// <summary>The promotions that count here, by name.</summary>
    public IEnumerable<PromotionTermsDto> Promotions =>
        _terms.Values.OrderBy(terms => terms.Name, StringComparer.OrdinalIgnoreCase);

    /// <summary>A product with what it costs here. Null when the rep may not see it any more.</summary>
    public RepProductDto? Find(Guid productId) => Find(productId, []);

    // Chains of replacements can meet or go round in a circle, so what is above a product is left out beneath it.
    private RepProductDto? Find(Guid productId, Guid[] above)
    {
        if (_snapshot.FindProduct(productId) is not { } named || Read(productId) is not { } product)
            return null;

        Guid[] path = [.. above, productId];
        return Describe(product, named) with
        {
            Replacements = path.Length > MaxReplacementSteps
                ? []
                :
                [
                    .. _snapshot.FindReplacements(productId).Where(replacement => !path.Contains(replacement.Id))
                        .Select(replacement => Find(replacement.Id, path))
                        .OfType<RepProductDto>()
                ]
        };
    }

    /// <summary>Works out everything that the website shows for a Draft with these lines.</summary>
    /// <param name="entered">Each product at most once to buy and once free of charge.</param>
    public PricedOrder Price(IReadOnlyCollection<EnteredLine> entered) => Price(entered, ReadOfferInput(entered));

    /// <param name="input">What <see cref="ReadOfferInput" /> gathers for the same lines.</param>
    internal PricedOrder Price(IReadOnlyCollection<EnteredLine> entered, OfferInput input)
    {
        // Use the same allocation for earned offers, remaining quantities and qualifying spend.
        OrderOffers.Matches matches = OrderOffers.Share(input.Lines, input.Candidates);
        IReadOnlyList<OrderOffer> offers = input.WithThreshold(matches.Offers);
        ILookup<Guid, LineOfferDto> lineOffers = offers
            .SelectMany(offer => offer.Used.Select(used =>
                (used.ProductId, Offer: new LineOfferDto(offer.Promotion.Id, used.Quantity))))
            .ToLookup(used => used.ProductId, used => used.Offer);
        decimal freeRemaining = FreeRemaining - entered.Where(line => line.IsFree).Sum(line => line.Quantity);
        return new PricedOrder(
            [
                .. entered.Where(line => !line.IsFree).Select(DescribePaid)
                    .Concat(entered.Where(line => line.IsFree).Select(DescribeFree))
                    .Concat(FreeReward.Of(offers).Select(reward =>
                        DescribeWithoutPrice(reward.ProductId, reward.Quantity, $"{reward.Unit}") with { IsReward = true }))
                    .OrderBy(line => line.Product?.Name, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(line => line.Product?.Sku, StringComparer.Ordinal)
            ],
            [
                .. offers.Select(offer => new DraftOrderOfferDto(
                    offer.Promotion.Id, TermsOf(offer.Promotion), offer.Earned, offer.Quantity, offer.Discount)
                {
                    Saving = offer.Worth
                })
            ],
            FindWithinReach(input, matches, entered),
            freeRemaining);

        DraftOrderLineDto DescribePaid(EnteredLine line)
        {
            RepProduct? product = Read(line.ProductId);
            bool isInOffer = lineOffers.Contains(line.ProductId);
            decimal? resolved = product?.PriceAt(line.Quantity);
            decimal? floor = resolved is not { } price ? null
                : isInOffer ? price
                : DiscountAllowance.FloorFor(price, DiscountPercent);
            decimal? lower = line.Override?.Price;
            return new DraftOrderLineDto(
                line.ProductId,
                Find(line.ProductId),
                line.Quantity,
                line.Unit,
                !isInOffer && lower < resolved ? lower : resolved,
                null,
                product is not null && !IsSoldLike(line, product.Measure))
            {
                Override = line.Override,
                ResolvedPrice = resolved,
                FloorPrice = floor,
                NeedsNewPrice = !isInOffer && line.Unit == $"{product?.Measure.Unit}" && lower < floor,
                IsInOffer = isInOffer,
                Offers = [.. lineOffers[line.ProductId]]
            };
        }

        DraftOrderLineDto DescribeFree(EnteredLine line)
        {
            RepProduct? product = Read(line.ProductId);
            return DescribeWithoutPrice(line.ProductId, line.Quantity, line.Unit) with
            {
                NeedsNewQuantity = product is not null && !IsSoldLike(line, product.Measure),
                IsFree = true,
                MostFree = product?.Availability == ProductAvailability.Discontinuing
                    ? line.Quantity + Math.Max(0m, freeRemaining)
                    : line.Quantity
            };
        }
    }

    private DraftOrderLineDto DescribeWithoutPrice(Guid productId, decimal quantity, string unit) =>
        new(productId, Find(productId), quantity, unit, 0m, null, false) { ResolvedPrice = 0m };

    internal OfferInput ReadOfferInput(IReadOnlyCollection<EnteredLine> entered) =>
        _prices.ReadOfferInput(entered.Where(line => !line.IsFree).Select(line =>
            new BoughtLine(line.ProductId, line.Quantity, ReadUnit(line.Unit), line.Override?.Price)));

    private OfferWithinReachDto[] FindWithinReach(
        OfferInput input, OrderOffers.Matches matches, IReadOnlyCollection<EnteredLine> entered)
    {
        List<OfferWithinReachDto> found =
        [
            .. OrderOffers.FindWithinReach(input.Lines, input.Candidates, Raise, matches).Select(offer => new OfferWithinReachDto(
                offer.Candidate.Promotion.Id,
                TermsOf(offer.Candidate.Promotion),
                [
                    .. offer.Missing.Select(missing => new MissingProductDto(
                        missing.ProductId is { } id && _snapshot.FindProduct(id) is { } product
                            ? new NamedProductDto(id, product.Sku, product.Name)
                            : null,
                        missing.Quantity,
                        $"{missing.Unit}",
                        missing.ProductId is null || FindEntered(missing.ProductId) is not null))
                ],
                0m,
                offer.Gains,
                offer.Saving,
                0m,
                offer.IsRepeat))
        ];
        if (input.FindSpendWithinReach(matches.Offers) is { } spend)
            found.Add(new OfferWithinReachDto(
                spend.Promotion.Id,
                TermsOf(spend.Promotion),
                [],
                spend.MoreSpend,
                1m,
                spend.Promotion.OrderDiscount - spend.InsteadOf,
                spend.InsteadOf,
                false));
        return [.. found.OrderByDescending(offer => offer.Saving).Take(MaxWithinReach)];

        EnteredLine? FindEntered(Guid? productId) =>
            entered.FirstOrDefault(line => line.ProductId == productId && !line.IsFree);

        // The line that a product would have if the rep ordered at least this much of it, or null when they cannot.
        OfferLine? Raise(Guid productId, decimal atLeast)
        {
            if (Read(productId) is not { IsOrderable: true } product)
                return null;
            if (FindEntered(productId) is null
                    ? entered.Count >= CallLimits.MaxOrderLines
                    : input.Lines.All(counted => counted.ProductId != productId))
                return null;

            decimal quantity = product.Measure.AtLeast(atLeast);
            return quantity > CallLimits.MaxOrderQuantity || quantity > product.RunOutRemaining
                ? null
                : new OfferLine(productId, quantity, product.Measure.Unit, product.PriceAt(quantity));
        }
    }

    private PromotionTermsDto TermsOf(Promotion promotion) => _terms[promotion.Id];

    private RepProduct? Read(Guid productId) => _prices.Find(productId);

    private static ProductFacts ToFacts(SnapshotProduct product, decimal taken) => new(
        product.Id,
        product.BasePrice,
        ReadUnit(product.Unit),
        product.Minimum,
        product.Step,
        Enum.Parse<ProductAvailability>(product.Availability),
        product.RunOutRemaining is { } left ? Math.Max(0m, left - taken) : null,
        [.. product.Breaks.Select(step => new PriceStep(step.FromQuantity, step.Price))]);

    private static TierFacts ToFacts(SnapshotPriceTier tier) => new(tier.Id, tier.Name, tier.PercentOff,
    [
        .. tier.Products.Select(own => new TierProductFacts(own.ProductId, own.FixedPrice, own.PercentOff, ReadUnit(own.Unit)))
    ]);

    private static PromotionFacts ToFacts(SnapshotPromotion promotion)
    {
        var facts = new PromotionFacts(
            promotion.Id,
            promotion.StartsOn,
            promotion.EndsOn,
            promotion.IsForEveryone,
            promotion.PriceTierIds,
            promotion.CustomerIds,
            promotion.ProductIds);
        return promotion.Terms switch
        {
            BuyXGetYTermsDto terms => facts with
            {
                Reward = new RewardFacts(
                    terms.IsRange,
                    terms.TriggerQuantity,
                    ReadUnit(terms.TriggerUnit),
                    promotion.RewardId!.Value,
                    terms.RewardQuantity,
                    ReadUnit(terms.RewardUnit),
                    terms.RewardPrice,
                    terms.MaxRepeats)
            },
            BundleTermsDto terms => facts with
            {
                Bundle = new BundleFacts(terms.Price,
                [
                    .. promotion.BundleItems.Select(item =>
                        new BundleItemFacts(item.ProductId, item.Quantity, ReadUnit(item.Unit)))
                ])
            },
            MixAndMatchTermsDto terms => facts with { Mix = new MixFacts(terms.Quantity, terms.Price) },
            SpendThresholdTermsDto terms => facts with { Spend = new SpendFacts(terms.MinimumSpend, terms.Discount) },
            _ => facts
        };
    }

    private static RepProductDto Describe(RepProduct product, SnapshotProduct named) => new(
        product.Id,
        named.Sku,
        named.Name,
        product.UnitPrice,
        new MeasureDto($"{product.Measure.Unit}", product.Measure.Minimum, product.Measure.Step),
        $"{product.Availability}",
        product.RunOutRemaining,
        named.ExpectedBack,
        named.IsRetired)
    {
        IsOutsideRanges = named.IsOutsideRanges,
        BasePrice = product.BasePrice,
        TierPrices = [.. product.TierPrices.Select(tier => new TierCandidateDto(tier.TierName, tier.Price))],
        AllBreaks = Describe(product.AllBreaks),
        Breaks = Describe(product.Breaks)
    };

    private static PriceStepDto[] Describe(IReadOnlyList<PriceStep> steps) =>
        [.. steps.Select(step => new PriceStepDto(step.FromQuantity, step.Price))];

    private static bool IsSoldLike(EnteredLine line, ProductMeasure measure) =>
        line.Unit == $"{measure.Unit}" && measure.Allows(line.Quantity);

    private static UnitOfMeasure ReadUnit(string unit) => Enum.Parse<UnitOfMeasure>(unit);
}
