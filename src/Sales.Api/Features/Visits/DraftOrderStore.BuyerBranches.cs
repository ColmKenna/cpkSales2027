using Microsoft.EntityFrameworkCore;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Pricing;

namespace Sales.Api.Features.Visits;

internal sealed partial class DraftOrderStore
{
    internal sealed record OrderSite(int CustomerId, LocationSummary Location, bool IsProspect);

    internal sealed record BuyerBranch(
        OrderSite Site,
        IReadOnlyDictionary<Guid, RepProduct> Products,
        OfferInput Input,
        IReadOnlyDictionary<Guid, RepProduct> Catalogue,
        IReadOnlySet<Guid> Visible);

    private IQueryable<OrderSite> Sites(int[] ids) => db.Locations.AsNoTracking()
        .Where(l => ids.Contains(l.Id))
        .Select(l => new OrderSite(l.CustomerId, new LocationSummary(
            l.Id,
            l.Name,
            new TownSummary(l.TownId, l.Town.Name, l.Town.County.Name, l.Town.County.Region.Name),
            l.PermanentClosures.Any(c => c.ReopenedAtUtc == null)), l.Customer.IsProspect));

    /// <summary>
    ///     Read each customer's prices and live promotions once for this review or placement. Only the products
    ///     on a branch's own draft count towards offers and have to be available for placement.
    /// </summary>
    internal async Task<Dictionary<int, BuyerBranch>> ReadBranchesAsync(
        IEnumerable<LocationOrder> orders, bool forReview, CancellationToken cancellationToken)
    {
        var drafts = orders.ToDictionary(order => order.LocationId);
        var sites = await Sites([.. drafts.Keys]).ToListAsync(cancellationToken);
        Dictionary<int, BuyerBranch> branches = [];
        DateOnly today = Today;
        foreach (var group in sites.GroupBy(site => site.CustomerId))
        {
            Guid[] ids = [.. group.SelectMany(site => drafts[site.Location.Id].Lines).Select(line => line.ProductId).Distinct()];
            IQueryable<Promotion> live = db.LiveForCustomer(group.Key, today);
            List<Promotion> uses = await QueryCandidatePromotionsAsync(live, [], ids, cancellationToken);
            List<SpendThresholdPromotion> thresholds = await live.AsNoTracking().OfType<SpendThresholdPromotion>()
                .ToListAsync(cancellationToken);
            var (inRanges, inCategories) = await ReadMembershipsAsync(uses, ids, cancellationToken);

            // Price rewards with the ordered products. Review also tries adding missing products to complete a bundle.
            IEnumerable<Guid> needed = ids.Concat(uses.OfType<BuyXGetYPromotion>().Select(p => p.RewardProductId));
            if (forReview)
                needed = needed.Concat(uses.OfType<BundlePromotion>().SelectMany(bundle => bundle.NamedProductIds));
            var catalogue = (await products.ReadAtAsync(
                group.First().Location.Id, null, [.. needed.Distinct()], cancellationToken)).ToDictionary(product => product.Id);
            var promotions = new PromotionData(uses, inRanges, inCategories, catalogue, thresholds);
            OfferCandidate[] candidates = BuildCandidates(promotions, stored: [], pendingUnits: []);

            // A range or category mix can use ordered products that the promotion does not name.
            HashSet<Guid> visible = forReview && uses.Count > 0
                ? await ReadVisibleAsync(null, uses.SelectMany(p => p.NamedProductIds).Concat(ids), cancellationToken)
                : [];

            foreach (OrderSite site in group)
            {
                LocationOrder order = drafts[site.Location.Id];
                var sold = order.Lines.Select(line => line.ProductId).Distinct().Where(catalogue.ContainsKey)
                    .ToDictionary(id => id, id => catalogue[id]);
                OrderSnapshot snapshot = TakeSnapshot(order, sold);
                var input = new OfferInput(snapshot.Priced, snapshot.Lines,
                    candidates.Length == 0 || snapshot.Lines.Length == ids.Length
                        ? candidates
                        : CandidatesForBranch(candidates, snapshot.Lines),
                    thresholds);
                branches.Add(site.Location.Id, new BuyerBranch(site, sold, input, catalogue, visible));
            }
        }

        return branches;
    }

    // Trying a missing bundle item can otherwise activate an offer that only another branch's lines brought in.
    // Match the single-order query. Named mixes keep their full list, ranges and categories only the ordered members.
    private static OfferCandidate[] CandidatesForBranch(OfferCandidate[] candidates, OfferLine[] lines)
    {
        HashSet<Guid> ordered = [.. lines.Select(line => line.ProductId)];
        return [.. candidates.Select(ForBranch).OfType<OfferCandidate>()];

        OfferCandidate? ForBranch(OfferCandidate candidate) => candidate switch
        {
            BuyXGetYCandidate reward when reward.TriggerIds.Overlaps(ordered) =>
                reward.Terms.TriggerRangeId is null ? reward
                    : reward with { TriggerIds = reward.TriggerIds.Where(ordered.Contains).ToHashSet() },
            BundleCandidate bundle when bundle.Terms.NamedProductIds.Any(ordered.Contains) => bundle,
            MixAndMatchCandidate mix when mix.ProductIds.Overlaps(ordered) =>
                mix.Terms is { RangeId: null, CategoryId: null } ? mix
                    : mix with { ProductIds = mix.ProductIds.Where(ordered.Contains).ToHashSet() },
            _ => null
        };
    }

    /// <summary>
    ///     Describes a draft that a buyer would have at a location, without saving it. The caller knows that they may order
    ///     there.
    /// </summary>
    public Task<DraftOrder> PreviewAsync(
        LocationOrder order, CustomerAccess buyer, BuyerBranch branch, CancellationToken cancellationToken = default) =>
        DescribeAsync(
            order.LocationId, OrderTaker.From(buyer), order, isAssigned: false, canDraft: true, cancellationToken, branch);
}
