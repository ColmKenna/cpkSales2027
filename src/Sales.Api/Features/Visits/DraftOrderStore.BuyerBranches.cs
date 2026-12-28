using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Pricing;
using Sales.Api.Features.SelfService;

namespace Sales.Api.Features.Visits;

internal sealed partial class DraftOrderStore
{
    internal sealed record OrderSite(int CustomerId, LocationSummary Location, bool IsProspect);

    internal sealed record BuyerBranch(OrderSite Site, IReadOnlyDictionary<Guid, RepProduct> Products);

    private IQueryable<OrderSite> Sites(int[] ids) => db.Locations.AsNoTracking()
        .Where(l => ids.Contains(l.Id))
        .Select(l => new OrderSite(l.CustomerId, new LocationSummary(
            l.Id,
            l.Name,
            new TownSummary(l.TownId, l.Town.Name, l.Town.County.Name, l.Town.County.Region.Name),
            l.PermanentClosures.Any(c => c.ReopenedAtUtc == null)), l.Customer.IsProspect));

    /// <summary>
    ///     Read each customer's prices once for this review or placement. The caller has checked the buyer's
    ///     locations. Promotions are still evaluated on the quantities at each branch.
    /// </summary>
    internal async Task<Dictionary<int, BuyerBranch>> ReadBranchesAsync(
        IEnumerable<LocationOrder> orders, CancellationToken cancellationToken)
    {
        var items = orders.ToDictionary(order => order.LocationId,
            order => order.Lines.Select(line => line.ProductId).Distinct().ToArray());
        var sites = await Sites([.. items.Keys]).ToListAsync(cancellationToken);
        Dictionary<int, BuyerBranch> branches = [];
        foreach (var group in sites.GroupBy(site => site.CustomerId))
        {
            Guid[] ids = [.. group.SelectMany(site => items[site.Location.Id]).Distinct()];
            var catalogue = (await products.ReadAtAsync(group.First().Location.Id, null, ids, cancellationToken))
                .ToDictionary(product => product.Id);
            foreach (OrderSite site in group)
            {
                var sold = items[site.Location.Id].Where(catalogue.ContainsKey).ToDictionary(id => id, id => catalogue[id]);
                branches.Add(site.Location.Id, new BuyerBranch(site, sold));
            }
        }

        return branches;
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
