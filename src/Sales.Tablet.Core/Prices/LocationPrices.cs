using Sales.Api.Features.Catalog;
using Sales.Api.Features.Pricing;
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

    private readonly RepSnapshot _snapshot;
    private readonly SnapshotPriceTier[] _tiers;
    private readonly Dictionary<int, SnapshotPromotion> _promotions;
    private readonly Dictionary<Guid, RepProduct?> _products = [];
    private readonly decimal _freeRemaining;

    /// <param name="day">The day that the Order is taken on, which decides the promotions.</param>
    public LocationPrices(RepSnapshot snapshot, SnapshotLocation location, DateOnly day)
    {
        _snapshot = snapshot;
        _tiers = [.. snapshot.Pricing.PriceTiers.Where(tier => location.PriceTierIds.Contains(tier.Id))];
        _promotions = snapshot.Pricing.Promotions
            .Where(promotion => promotion.CountsFor(location.CustomerId, location.PriceTierIds, day))
            .ToDictionary(promotion => promotion.Id);

        // The allowance starts afresh with each month, also between two Syncs.
        _freeRemaining = (day.Year, day.Month) == (snapshot.TakenAt.Year, snapshot.TakenAt.Month)
            ? snapshot.Pricing.FreeRemaining
            : snapshot.Pricing.FreePerMonth;
    }

    public decimal DiscountPercent => _snapshot.Pricing.DiscountPercent;

    /// <summary>How much the rep may give free of charge in the month of the day.</summary>
    public decimal FreeRemaining => _freeRemaining;

    /// <summary>The promotions that count here, by name.</summary>
    public IEnumerable<PromotionTermsDto> Promotions =>
        _promotions.Values.Select(promotion => promotion.Terms).OrderBy(terms => terms.Name, StringComparer.OrdinalIgnoreCase);

    /// <summary>A product with what it costs here. Null when the rep may not see it any more.</summary>
    public RepProductDto? Find(Guid productId) => Read(productId) is { } product ? Describe(product) : null;

    /// <summary>Works out everything that the website shows for a Draft with these lines.</summary>
    /// <param name="entered">Each product at most once to buy and once free of charge.</param>
    public PricedOrder Price(IReadOnlyCollection<EnteredLine> entered)
    {
        OfferInput input = ReadOfferInput(entered);
        IReadOnlyList<OrderOffer> offers = input.FindOffers();
        ILookup<Guid, LineOfferDto> lineOffers = offers
            .SelectMany(offer => offer.Used.Select(used =>
                (used.ProductId, Offer: new LineOfferDto(offer.Promotion.Id, used.Quantity))))
            .ToLookup(used => used.ProductId, used => used.Offer);
        decimal freeRemaining = _freeRemaining - entered.Where(line => line.IsFree).Sum(line => line.Quantity);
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
            FindWithinReach(input, entered),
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

    private OfferInput ReadOfferInput(IReadOnlyCollection<EnteredLine> entered)
    {
        // A line has no price while its product is hidden or sold by another unit.
        PricedLine[] priced =
        [
            .. entered.Where(line => !line.IsFree)
                .Select(line => (Line: line, Product: Read(line.ProductId)))
                .Where(line => line.Product is { } product && $"{product.Measure.Unit}" == line.Line.Unit)
                .Select(line => new PricedLine(
                    line.Line.ProductId,
                    line.Line.Quantity,
                    line.Product!.Measure.Unit,
                    line.Product.PriceAt(line.Line.Quantity),
                    line.Line.Override?.Price))
        ];
        OfferLine[] lines = OfferInput.LinesFor(priced);
        return new OfferInput(
            priced,
            lines,
            lines.Length == 0 ? [] : [.. _promotions.Values.Select(ToCandidate).OfType<OfferCandidate>()],
            priced.Length == 0 ? [] : [.. _promotions.Values.Select(ToThreshold).OfType<SpendThresholdPromotion>()]);
    }

    private OfferWithinReachDto[] FindWithinReach(OfferInput input, IReadOnlyCollection<EnteredLine> entered)
    {
        List<OfferWithinReachDto> found =
        [
            .. OrderOffers.FindWithinReach(input.Lines, input.Candidates, Raise).Select(offer => new OfferWithinReachDto(
                offer.Candidate.Promotion.Id,
                TermsOf(offer.Candidate.Promotion),
                [
                    .. offer.Missing.Select(missing => new MissingProductDto(
                        missing.ProductId is { } id && Read(id) is { } product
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
        if (input.FindSpendWithinReach() is { } spend)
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

    private PromotionTermsDto TermsOf(Promotion promotion) => _promotions[promotion.Id].Terms;

    private OfferCandidate? ToCandidate(SnapshotPromotion promotion)
    {
        switch (promotion.Terms)
        {
            // The rep must be able to order the reward now.
            case BuyXGetYTermsDto terms:
                UnitOfMeasure rewardUnit = ReadUnit(terms.RewardUnit);
                return Read(promotion.RewardId!.Value) is { IsOrderable: true } reward && reward.Measure.Unit == rewardUnit
                    ? new BuyXGetYCandidate(
                        new BuyXGetYPromotion
                        {
                            Id = promotion.Id,
                            TriggerProductId = terms.IsRange ? null : promotion.ProductIds[0],

                            // The snapshot has the products of the range instead of its id, which only has to be there.
                            TriggerRangeId = terms.IsRange ? 0 : null,
                            TriggerQuantity = terms.TriggerQuantity,
                            TriggerUnit = ReadUnit(terms.TriggerUnit),
                            RewardProductId = reward.Id,
                            RewardQuantity = terms.RewardQuantity,
                            RewardUnit = rewardUnit,
                            RewardPrice = terms.RewardPrice,
                            MaxRepeats = terms.MaxRepeats
                        },
                        promotion.ProductIds.ToHashSet(),
                        reward,
                        CallLimits.MaxOrderQuantity)
                    : null;
            case BundleTermsDto terms:
                return new BundleCandidate(new BundlePromotion
                {
                    Id = promotion.Id,
                    BundlePrice = terms.Price,
                    Items =
                    [
                        .. promotion.BundleItems.Select(item => new BundleItem
                        {
                            ProductId = item.ProductId, Quantity = item.Quantity, Unit = ReadUnit(item.Unit)
                        })
                    ]
                });
            case MixAndMatchTermsDto terms:
                return new MixAndMatchCandidate(
                    new MixAndMatchPromotion { Id = promotion.Id, SetQuantity = terms.Quantity, SetPrice = terms.Price },
                    promotion.ProductIds.ToHashSet());
            default:
                return null;
        }
    }

    private static SpendThresholdPromotion? ToThreshold(SnapshotPromotion promotion) =>
        promotion.Terms is SpendThresholdTermsDto terms
            ? new SpendThresholdPromotion
            {
                Id = promotion.Id, MinimumSpend = terms.MinimumSpend, OrderDiscount = terms.Discount
            }
            : null;

    private RepProduct? Read(Guid productId)
    {
        if (!_products.TryGetValue(productId, out RepProduct? product))
            _products[productId] = product = _snapshot.FindProduct(productId) is { } found ? PriceOne(found) : null;
        return product;
    }

    private RepProduct PriceOne(SnapshotProduct product)
    {
        UnitOfMeasure unit = ReadUnit(product.Unit);
        CustomerPrice price = CustomerPrice.Choose(product.BasePrice, _tiers.Select(tier =>
        {
            SnapshotTierProduct? own = Array.Find(tier.Products, row => row.ProductId == product.Id);
            return new TierCandidate(tier.Name, TierPricing.Resolve(
                product.BasePrice,
                unit,
                tier.PercentOff,
                own is null ? TierTerms.None : new TierTerms(own.FixedPrice, own.PercentOff),
                own is null ? null : ReadUnit(own.Unit)));
        }));
        PriceStep[] breaks = [.. product.Breaks.Select(step => new PriceStep(step.FromQuantity, step.Price))];
        return new RepProduct(
            product.Id,
            product.Sku,
            product.Name,
            price.Price,
            new ProductMeasure(unit, product.Minimum, product.Step),
            Enum.Parse<ProductAvailability>(product.Availability),
            product.RunOutRemaining,
            product.ExpectedBack,
            product.IsRetired)
        {
            BasePrice = product.BasePrice,
            TierPrices = price.Candidates,
            AllBreaks = breaks,
            Breaks = PriceStep.Below(price.Price, breaks)
        };
    }

    private static RepProductDto Describe(RepProduct product) => new(
        product.Id,
        product.Sku,
        product.Name,
        product.UnitPrice,
        new MeasureDto($"{product.Measure.Unit}", product.Measure.Minimum, product.Measure.Step),
        $"{product.Availability}",
        product.RunOutRemaining,
        product.ExpectedBack,
        product.IsRetired)
    {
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
