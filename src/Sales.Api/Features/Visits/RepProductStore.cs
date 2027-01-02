using System.Buffers.Binary;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Pricing;

namespace Sales.Api.Features.Visits;

/// <summary>
///     What a rep needs to find a product, count it and work out its price. Unit is what it is sold by. BasePrice is what one
///     costs now before any price tier, and the others are as on <see cref="RepProduct" />.
/// </summary>
internal sealed record CountableProduct(
    Guid Id,
    string Sku,
    string Name,
    UnitOfMeasure Unit,
    int? CategoryId,
    ProductAvailability Availability,
    DateOnly? ExpectedBack,
    decimal BasePrice,
    decimal Minimum,
    decimal Step,
    decimal? RunOutRemaining,
    bool IsRetired)
{
    /// <summary>Every quantity break for the unit, smallest quantity first.</summary>
    public IReadOnlyList<PriceStep> Breaks { get; init; } = [];

    public bool IsOutsideRanges { get; init; }

    /// <summary>The active ranges that it is in.</summary>
    public IReadOnlyList<int> RangeIds { get; init; } = [];

    /// <summary>Its brands that the rep is a specialist for, wherever that is.</summary>
    public IReadOnlyList<int> SpecialistBrandIds { get; init; } = [];
}

/// <summary>One page of products that match a search. Next is the opaque cursor for the following page, or null on the last page.</summary>
internal sealed record RepProductMatches(IReadOnlyList<RepProduct> Items, string? Next)
{
    /// <summary>
    ///     What matches in each range that was agreed for the chain of a branch, when that was asked for. The range agreed
    ///     first comes first. A product is only in the first of them that has it, and then it is not in Items.
    /// </summary>
    public IReadOnlyList<AgreedProducts> Agreed { get; init; } = [];
}

/// <summary>
///     One page of products that match a search in an agreed range. Items can be empty, for example when earlier ranges have
///     all of its products. Next is the opaque cursor for the following page, or null on the last page.
/// </summary>
internal sealed record AgreedProducts(int RangeId, string Name, IReadOnlyList<RepProduct> Items, string? Next);

/// <summary>An active range that a rep can look at on the order pad.</summary>
internal sealed record RepRange(int Id, string Name)
{
    /// <summary>Whether the rep has assigned ranges and this is not one of them. Only a list of the rep's ranges says so.</summary>
    public bool IsOutside { get; init; }
}

/// <summary>A brand that a rep is a specialist for.</summary>
internal sealed record RepBrand(int Id, string Name);

/// <summary>Finds products for a rep. Restricted products that the rep has no permission for are never included.</summary>
internal sealed class RepProductStore(OrderingDbContext db, TimeProvider timeProvider)
{
    public const int PageLimit = 20;

    /// <summary>How many steps of a chain of replacements are read.</summary>
    public const int MaxReplacementSteps = 5;

    private const int MinCursorPayloadLength = sizeof(ushort) + 2;

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private static readonly int MaxCursorByteLength =
        1 + sizeof(ushort) +
        StrictUtf8.GetMaxByteCount(CatalogLimits.MaxNameLength) +
        StrictUtf8.GetMaxByteCount(CatalogLimits.MaxSkuLength);

    /// <summary>The products that the rep may see now: unrestricted ones, and those they have active permission for.</summary>
    /// <param name="repId">Null for a customer's buyer, who sees unrestricted ones only.</param>
    public IQueryable<CatalogItem> VisibleTo(string? repId) => repId is null ? Unrestricted :
        db.CatalogItems.AsNoTracking().Where(item => item.RestrictionGroupId == null ||
            db.RestrictionPermissions.Any(p => p.RepId == repId && p.RestrictionGroupId == item.RestrictionGroupId &&
                p.IsActive && !p.RestrictionGroup.IsArchived));

    /// <summary>The active ranges that are assigned to the rep. Without any, the rep has every range.</summary>
    private IQueryable<int> AssignedTo(string repId) =>
        db.AssignedRanges.Where(a => a.RepId == repId && !a.Range.IsArchived).Select(a => a.RangeId);

    /// <summary>The brands that the rep is a specialist for now, wherever that is. One can come several times.</summary>
    private IQueryable<int?> SpecialistBrandsOf(string repId) =>
        db.SpecialistScopeGroups
            .Where(scope => scope.Assignment.RepId == repId && scope.Assignment.EndedAtUtc == null && scope.BrandId != null)
            .Select(scope => scope.BrandId);

    /// <summary>
    ///     The products that are outside the rep's ranges: those that are in active ranges, but in none that is assigned
    ///     to the rep. Products in no active range are not among them, and neither are those of a brand that the rep is a
    ///     specialist for, wherever that is. There are none for a rep without assigned ranges.
    /// </summary>
    /// <param name="repId">Null for a customer's buyer, who has no ranges to be outside of.</param>
    private IQueryable<CatalogItem> OutsideRangesOf(string? repId)
    {
        if (repId is null)
            return db.CatalogItems.Where(item => false);

        IQueryable<int> assigned = AssignedTo(repId);
        IQueryable<int?> brands = SpecialistBrandsOf(repId);
        return db.CatalogItems.Where(item =>
            assigned.Any() &&
            db.ProductRanges.Any(range => !range.IsArchived && range.Products.Any(link => link.ProductId == item.Id)) &&
            !db.RangeProducts.Any(link => link.ProductId == item.Id && assigned.Contains(link.RangeId)) &&
            !brands.Any(brand => brand == item.PrimaryBrandId ||
                db.AlternativeBrands.Any(link => link.ProductId == item.Id && link.BrandId == brand)));
    }

    /// <summary>
    ///     Lists one page of products by name and code: those whose name and code together contain every word of the search, that are
    ///     in the category or beneath it when one is given, that are in the active range when one is given, and that have the brand when one is given,
    ///     of each agreed range too when separated.
    /// </summary>
    /// <param name="cursor">Opaque cursor from the previous page's <see cref="RepProductMatches.Next" />, or null for the first page.</param>
    /// <param name="excludeUnavailable">Whether to leave out unavailable products. Those that are coming back stay in.</param>
    /// <param name="locationId">The location to read prices for, or null for base prices.</param>
    /// <param name="separateAgreed">
    ///     Whether products in the ranges agreed for the location's chain are listed by range, apart from the others. It
    ///     changes nothing for a location without a chain.
    /// </param>
    /// <param name="outsideRangeId">A range whose products are left out, whether it is active or not.</param>
    /// <param name="excludeOutside">
    ///     Whether to leave out products that are outside the rep's ranges. Those in the separated agreed ranges stay in.
    /// </param>
    public async Task<RepProductMatches> SearchAsync(
        string? repId,
        string? search,
        int? categoryId = null,
        int? rangeId = null,
        int? brandId = null,
        string? cursor = null,
        bool excludeUnavailable = false,
        int? locationId = null,
        bool separateAgreed = false,
        int? outsideRangeId = null,
        bool excludeOutside = false,
        CancellationToken cancellationToken = default)
    {
        RepProductCursor? after = null;
        if (cursor is not null)
        {
            if (!TryParseCursor(cursor, out RepProductCursor parsed))
                throw new ArgumentException("Cursor is invalid.", nameof(cursor));
            after = parsed;
        }

        IQueryable<CatalogItem> products = VisibleTo(repId);
        if (categoryId is { } id)
        {
            CategoryHierarchy tree = await CategoryStore.LoadHierarchyAsync(db, cancellationToken);
            int?[] categoryIds = tree.Find(id) is { } category
                ? [.. tree.WithDescendants(category).Select(node => (int?)node.Id)]
                : [];
            products = products.Where(item => categoryIds.Contains(item.CategoryId));
        }

        if (after is { } boundary)
            products = products.Where(item =>
                string.Compare(item.Name, boundary.Name) > 0 ||
                (item.Name == boundary.Name && string.Compare(item.Sku, boundary.Sku) > 0));

        if (rangeId is { } range)
            products = products.Where(item => db.ProductRanges.Any(r =>
                r.Id == range && !r.IsArchived && r.Products.Any(link => link.ProductId == item.Id)));

        if (outsideRangeId is { } outside)
            products = products.Where(item =>
                !db.RangeProducts.Any(link => link.RangeId == outside && link.ProductId == item.Id));

        if (brandId is { } brand)
            products = products.WithAnyBrand(db, [brand]);

        if (excludeUnavailable)
        {
            IQueryable<CatalogItem> listed = db.ListedItems();
            products = products.Where(item => listed.Any(other => other.Id == item.Id));
        }

        products = products.Matching(search);

        // Read one by one, because a chain agrees a few ranges at most.
        List<AgreedProducts> agreed = [];
        foreach (RepRange own in separateAgreed && locationId is { } chainLocationId
                     ? await ReadAgreedRangesAsync(repId, chainLocationId, cancellationToken)
                     : [])
        {
            (IReadOnlyList<RepProduct> items, string? nextAgreed) = await ReadPageAsync(products.Where(item =>
                db.ProductRanges.Any(r => r.Id == own.Id && r.Products.Any(link => link.ProductId == item.Id))));
            agreed.Add(new AgreedProducts(own.Id, own.Name, items, nextAgreed));
            products = products.Where(item =>
                !db.ProductRanges.Any(r => r.Id == own.Id && r.Products.Any(link => link.ProductId == item.Id)));
        }

        // The check looks at every product before the page is cut off, so a rep who has every range goes without it.
        if (excludeOutside && repId is not null && await AssignedTo(repId).AnyAsync(cancellationToken))
        {
            IQueryable<CatalogItem> outsideRanges = OutsideRangesOf(repId);
            products = products.Where(item => !outsideRanges.Any(other => other.Id == item.Id));
        }

        (IReadOnlyList<RepProduct> others, string? next) = await ReadPageAsync(products);
        return new RepProductMatches(others, next) { Agreed = agreed };

        async Task<(IReadOnlyList<RepProduct> Items, string? Next)> ReadPageAsync(IQueryable<CatalogItem> matching)
        {
            List<RepProduct> rows = await DescribeAsync(
                repId,
                matching.OrderBy(item => item.Name).ThenBy(item => item.Sku).Take(PageLimit + 1),
                locationId,
                cancellationToken);
            bool more = CursorPagination.TrimLookahead(rows, PageLimit);
            return (rows, more ? EncodeCursor(rows[^1].Name, rows[^1].Sku) : null);
        }
    }

    /// <summary>
    ///     Lists the ranges agreed for the chain of a location, which can be a branch or the Master Location itself, the one
    ///     agreed first at the top. Archived ones are left out, and so are those that <see cref="RangesOf" /> hides. There
    ///     are none for a location without a chain, such as a Master Location that has lost its branches.
    /// </summary>
    /// <param name="repId">Null for a customer's buyer.</param>
    public async Task<IReadOnlyList<RepRange>> ReadAgreedRangesAsync(
        string? repId, int locationId, CancellationToken cancellationToken = default)
    {
        return await AgreedRangesFor(repId)
            .Where(agreed => db.Locations.Any(branch => branch.MasterLocationId == agreed.MasterLocationId &&
                (branch.Id == locationId || agreed.MasterLocationId == locationId)))
            .Select(agreed => new RepRange(agreed.RangeId, agreed.Range.Name))
            .ToListAsync(cancellationToken);
    }

    public async Task<ILookup<int, RepRange>> ReadAgreedRangesByMasterAsync(
        string repId, int[] masterIds, CancellationToken cancellationToken)
    {
        var rows = await AgreedRangesFor(repId)
            .Where(agreed => masterIds.Contains(agreed.MasterLocationId) &&
                db.Locations.Any(branch => branch.MasterLocationId == agreed.MasterLocationId))
            .Select(agreed => new { agreed.MasterLocationId, Range = new RepRange(agreed.RangeId, agreed.Range.Name) })
            .ToListAsync(cancellationToken);
        return rows.ToLookup(row => row.MasterLocationId, row => row.Range);
    }

    private IQueryable<AgreedRange> AgreedRangesFor(string? repId)
    {
        IQueryable<ProductRange> ranges = RangesOf(repId);
        return db.AgreedRanges.AsNoTracking()
            .Where(agreed => ranges.Any(range => range.Id == agreed.RangeId))
            .OrderBy(agreed => agreed.AgreedAtUtc)
            .ThenBy(agreed => agreed.Range.NormalizedName)
            .ThenBy(agreed => agreed.RangeId);
    }

    internal static bool TryParseCursor(string? cursor, out RepProductCursor parsed)
    {
        parsed = default;
        Span<byte> buffer = stackalloc byte[MaxCursorByteLength];
        if (!CursorPagination.TryDecodeVersionedPayload(
                cursor, buffer, minPayloadLength: MinCursorPayloadLength, out ReadOnlySpan<byte> payload))
            return false;

        int nameByteLength = BinaryPrimitives.ReadUInt16LittleEndian(payload);
        int skuByteLength = payload.Length - sizeof(ushort) - nameByteLength;
        if (nameByteLength < 1 || skuByteLength < 1)
            return false;

        string name;
        string sku;
        try
        {
            name = StrictUtf8.GetString(payload.Slice(sizeof(ushort), nameByteLength));
            sku = StrictUtf8.GetString(payload.Slice(sizeof(ushort) + nameByteLength, skuByteLength));
        }
        catch (DecoderFallbackException)
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(name) || name.Length > CatalogLimits.MaxNameLength ||
            string.IsNullOrWhiteSpace(sku) || sku.Length > CatalogLimits.MaxSkuLength)
            return false;

        parsed = new RepProductCursor(name, sku);
        return true;
    }

    private static string EncodeCursor(string name, string sku)
    {
        int nameByteLength = StrictUtf8.GetByteCount(name);
        int skuByteLength = StrictUtf8.GetByteCount(sku);
        return CursorPagination.EncodeVersionedPayload(
            sizeof(ushort) + nameByteLength + skuByteLength,
            (name, sku, nameByteLength),
            static (payload, value) =>
            {
                BinaryPrimitives.WriteUInt16LittleEndian(payload, (ushort)value.nameByteLength);
                StrictUtf8.GetBytes(value.name.AsSpan(), payload.Slice(sizeof(ushort), value.nameByteLength));
                StrictUtf8.GetBytes(value.sku.AsSpan(), payload.Slice(sizeof(ushort) + value.nameByteLength));
            });
    }

    internal readonly record struct RepProductCursor(string Name, string Sku);

    /// <summary>
    ///     Reads the products with these ids, at their base prices. It leaves out any that the rep may not see now.
    /// </summary>
    public Task<IReadOnlyList<RepProduct>> ReadAsync(
        string repId, IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken = default) =>
        ReadAtAsync(null, repId, productIds, cancellationToken);

    /// <summary>Reads products as <see cref="ReadAsync" /> does, at the prices for a location.</summary>
    /// <param name="locationId">The location to read prices for, or null for base prices.</param>
    /// <param name="repId">Null for a customer's buyer, as in <see cref="VisibleTo" />.</param>
    public async Task<IReadOnlyList<RepProduct>> ReadAtAsync(
        int? locationId,
        string? repId,
        IReadOnlyCollection<Guid> productIds,
        CancellationToken cancellationToken = default) =>
        await DescribeAsync(
            repId, VisibleTo(repId).Where(item => productIds.Contains(item.Id)), locationId, cancellationToken);

    /// <summary>Lists every product that the rep may see, by name.</summary>
    public async Task<IReadOnlyList<CountableProduct>> ReadCountableAsync(
        string repId, CancellationToken cancellationToken = default)
    {
        IQueryable<CatalogItem> listed = db.ListedItems();
        IQueryable<RunOutStock> runOut = db.RunOutStocks();
        IQueryable<CatalogItem> outside = OutsideRangesOf(repId);
        DateOnly today = new BusinessCalendar(timeProvider).Today;
        ILookup<(Guid, UnitOfMeasure), PriceStep> breaks = (await db.QuantityBreaks.AsNoTracking()
                .OrderBy(b => b.FromQuantity)
                .ToListAsync(cancellationToken))
            .ToLookup(b => (b.ProductId, b.Unit), b => new PriceStep(b.FromQuantity, b.Price));
        ILookup<Guid, int> ranges = (await db.ProductRanges.AsNoTracking()
                .Where(range => !range.IsArchived)
                .SelectMany(range => range.Products)
                .ToListAsync(cancellationToken))
            .ToLookup(link => link.ProductId, link => link.RangeId);
        IQueryable<int?> specialistFor = SpecialistBrandsOf(repId);
        ILookup<Guid, int> brands = (await db.CatalogItems.AsNoTracking()
                .Where(item => specialistFor.Contains(item.PrimaryBrandId))
                .Select(item => new { ProductId = item.Id, BrandId = item.PrimaryBrandId!.Value })
                .Concat(db.AlternativeBrands.AsNoTracking()
                    .Where(link => specialistFor.Contains(link.BrandId))
                    .Select(link => new { link.ProductId, link.BrandId }))
                .ToListAsync(cancellationToken))
            .ToLookup(link => link.ProductId, link => link.BrandId);
        List<CountableProduct> products = await VisibleTo(repId)
            .OrderBy(item => item.Name)
            .ThenBy(item => item.Sku)
            .Select(item => new CountableProduct(
                item.Id,
                item.Sku,
                item.Name,
                item.Unit,
                item.CategoryId,
                listed.Any(other => other.Id == item.Id) ? item.MarkedAs : ProductAvailability.Unavailable,
                item.ExpectedBack >= today ? item.ExpectedBack : null,
                item.UnitPrice,
                item.MinimumQuantity,
                item.QuantityStep,
                item.MarkedAs == ProductAvailability.RunOut
                    ? runOut.Where(stock => stock.ProductId == item.Id).Select(stock => (decimal?)stock.Remaining).First()
                    : null,
                item.MarkedAs == ProductAvailability.Unavailable)
            {
                IsOutsideRanges = outside.Any(other => other.Id == item.Id)
            })
            .ToListAsync(cancellationToken);
        return products.ConvertAll(product => product with
        {
            Breaks = [.. breaks[(product.Id, product.Unit)]],
            RangeIds = [.. ranges[product.Id]],
            SpecialistBrandIds = [.. brands[product.Id]]
        });
    }

    /// <summary>
    ///     Lists the categories with at least one product that the rep may see, in the category or beneath it. One
    ///     that holds only restricted products is left out, because its name could give them away.
    /// </summary>
    public async Task<IReadOnlyList<CategoryMatch>> ReadCategoriesAsync(
        string repId, CancellationToken cancellationToken = default)
    {
        CategoryTree tree = await LoadTreeAsync(VisibleTo(repId), cancellationToken);
        return
        [
            .. tree.InTreeOrder()
                .Where(node => tree.CountBeneath(node) > 0)
                .Select(node => new CategoryMatch(node.Id, [.. tree.PathTo(node).Select(step => step.Name)]))
        ];
    }

    /// <summary>Whether the rep may link new notes to all the categories and ranges that these have.</summary>
    public async Task<bool> CanLinkNotesAsync(
        string repId, IReadOnlyList<CompetitorNoteEntry> notes, CancellationToken cancellationToken)
    {
        int[] categoryIds = LinkedCategories(notes);
        if (categoryIds.Length > 0 &&
            categoryIds.Except((await ReadCategoriesAsync(repId, cancellationToken)).Select(c => c.Id)).Any())
            return false;

        int[] rangeIds = LinkedRanges(notes);
        return rangeIds.Length == 0 ||
            await RangesOf(repId).CountAsync(range => rangeIds.Contains(range.Id), cancellationToken) == rangeIds.Length;
    }

    /// <summary>
    ///     Whether there are such products, categories and ranges, also when the rep may not see them any more. None is
    ///     ever deleted, so what a rep saw once is still there.
    /// </summary>
    /// <param name="productIds">Each once.</param>
    public async Task<bool> ExistAsync(
        Guid[] productIds, IReadOnlyList<CompetitorNoteEntry> notes, CancellationToken cancellationToken)
    {
        int[] categoryIds = LinkedCategories(notes);
        int[] rangeIds = LinkedRanges(notes);
        return await db.CatalogItems.CountAsync(item => productIds.Contains(item.Id), cancellationToken) == productIds.Length &&
            await db.Categories.CountAsync(category => categoryIds.Contains(category.Id), cancellationToken) == categoryIds.Length &&
            (rangeIds.Length == 0 ||
                await db.ProductRanges.CountAsync(range => rangeIds.Contains(range.Id), cancellationToken) == rangeIds.Length);
    }

    private static int[] LinkedCategories(IReadOnlyList<CompetitorNoteEntry> notes) =>
        [.. notes.Select(note => note.CategoryId).OfType<int>().Distinct()];

    private static int[] LinkedRanges(IReadOnlyList<CompetitorNoteEntry> notes) =>
        [.. notes.Select(note => note.RangeId).OfType<int>().Distinct()];

    /// <summary>
    ///     Lists the active ranges with at least one product that the rep may see. One that holds only restricted
    ///     products is left out, because its name could give them away. The rep's assigned ranges are a guide, so the
    ///     others are listed too, and say that they are outside.
    /// </summary>
    public async Task<IReadOnlyList<RepRange>> ReadRangesAsync(
        string repId, CancellationToken cancellationToken = default)
    {
        IQueryable<int> assigned = AssignedTo(repId);
        return await RangesOf(repId)
            .OrderBy(range => range.NormalizedName)
            .Select(range => new RepRange(range.Id, range.Name)
            {
                IsOutside = assigned.Any() && !assigned.Contains(range.Id)
            })
            .ToListAsync(cancellationToken);
    }

    /// <summary>The ranges that <see cref="ReadRangesAsync" /> lists.</summary>
    public IQueryable<ProductRange> RangesOf(string? repId)
    {
        IQueryable<CatalogItem> visible = VisibleTo(repId);
        return db.ProductRanges.AsNoTracking().Where(range => !range.IsArchived &&
            range.Products.Any(link => visible.Any(item => item.Id == link.ProductId)));
    }

    /// <summary>
    ///     The ranges, archived ones too, whose names the rep may see: all but those that have only restricted products
    ///     that they have no permission for.
    /// </summary>
    public IQueryable<ProductRange> NameableTo(string repId)
    {
        IQueryable<CatalogItem> visible = VisibleTo(repId);
        return db.ProductRanges.AsNoTracking().Where(range =>
            !range.Products.Any() || range.Products.Any(link => visible.Any(item => item.Id == link.ProductId)));
    }

    /// <summary>
    ///     Lists the brands that the rep is a specialist for at a location now. One that has only restricted products is
    ///     left out, like a range.
    /// </summary>
    public async Task<IReadOnlyList<RepBrand>> ReadSpecialistBrandsAsync(
        string repId, int locationId, CancellationToken cancellationToken = default)
    {
        IQueryable<SpecialistMatch> matches =
            db.SpecialistMatchesNow().Where(match => match.RepId == repId && match.LocationId == locationId);
        List<RepBrand> brands = await db.Brands.AsNoTracking()
            .Where(brand => matches.Any(match => match.BrandId == brand.Id))
            .OrderBy(brand => brand.NormalizedName)
            .Select(brand => new RepBrand(brand.Id, brand.Name))
            .ToListAsync(cancellationToken);

        // A specialist is there for a few brands at most.
        List<RepBrand> visible = [];
        foreach (RepBrand brand in brands)
        {
            if (await VisibleTo(repId).WithAnyBrand(db, [brand.Id]).AnyAsync(cancellationToken))
                visible.Add(brand);
        }

        return visible;
    }

    /// <summary>
    ///     Reads the paths of categories that a record is linked to already. Unlike <see cref="ReadCategoriesAsync" />,
    ///     it includes ones that are empty or archived now. It leaves out any whose path has a category that holds
    ///     only products that the rep may not see.
    /// </summary>
    /// <param name="repId">Null for Head Office, who may see every product.</param>
    public async Task<IReadOnlyDictionary<int, IReadOnlyList<string>>> ReadCategoryPathsAsync(
        string? repId, IReadOnlyCollection<int> categoryIds, CancellationToken cancellationToken = default)
    {
        if (categoryIds.Count == 0)
            return new Dictionary<int, IReadOnlyList<string>>();

        CategoryHierarchy tree = await CategoryStore.LoadHierarchyAsync(db, cancellationToken);
        List<IReadOnlyList<CategoryHierarchyNode>> paths =
        [
            .. categoryIds.Distinct().Select(id => tree.PathTo(tree.Find(id)!))
        ];
        if (repId is null)
            return ToPathDictionary(paths);

        int?[] scopedCategoryIds =
        [
            .. paths.Select(path => path[0])
                .Distinct()
                .SelectMany(tree.WithDescendants)
                .Select(node => (int?)node.Id)
        ];

        IQueryable<CatalogItem> visible = VisibleTo(repId);
        var categoryPresence = await db.CatalogItems.AsNoTracking()
            .Where(item => scopedCategoryIds.Contains(item.CategoryId))
            .Select(item => new
            {
                CategoryId = item.CategoryId!.Value,
                IsVisible = visible.Any(v => v.Id == item.Id)
            })
            .Distinct()
            .ToListAsync(cancellationToken);

        HashSet<int> nonEmptyCategories = [.. categoryPresence.Select(row => row.CategoryId)];
        HashSet<int> visibleCategories =
        [
            .. categoryPresence.Where(row => row.IsVisible).Select(row => row.CategoryId)
        ];

        return ToPathDictionary(paths.Where(path => path.All(IsStepAllowed)));

        static Dictionary<int, IReadOnlyList<string>> ToPathDictionary(
            IEnumerable<IReadOnlyList<CategoryHierarchyNode>> allowedPaths) =>
            allowedPaths.ToDictionary(
                path => path[^1].Id, IReadOnlyList<string> (path) => [.. path.Select(step => step.Name)]);

        bool IsStepAllowed(CategoryHierarchyNode step)
        {
            bool hasAny = false;
            foreach (CategoryHierarchyNode descendant in tree.WithDescendants(step))
            {
                if (visibleCategories.Contains(descendant.Id))
                    return true;
                if (nonEmptyCategories.Contains(descendant.Id))
                    hasAny = true;
            }

            return !hasAny;
        }
    }

    /// <summary>
    ///     Names what saved notes are linked to, as far as the rep may see it now. Retired products and archived
    ///     categories and ranges keep their names.
    /// </summary>
    /// <param name="repId">Null for Head Office, who may see every product.</param>
    public async Task<IReadOnlyList<SavedCompetitorNote>> DescribeNotesAsync(
        string? repId, IReadOnlyList<LinkedNote> notes, CancellationToken cancellationToken = default)
    {
        Guid[] productIds = [.. notes.SelectMany(note => note.ProductIds).Distinct()];
        Dictionary<Guid, SavedProduct> visible = productIds.Length == 0
            ? []
            : await (repId is null ? db.CatalogItems.AsNoTracking() : VisibleTo(repId))
                .Where(item => productIds.Contains(item.Id))
                .Select(item => new { item.Id, item.Sku, item.Name })
                .ToDictionaryAsync(item => item.Id, item => new SavedProduct(item.Sku, item.Name), cancellationToken);
        IReadOnlyDictionary<int, IReadOnlyList<string>> categories = await ReadCategoryPathsAsync(
            repId, [.. notes.Select(note => note.CategoryId).OfType<int>()], cancellationToken);
        int[] rangeIds = [.. notes.Select(note => note.RangeId).OfType<int>().Distinct()];
        Dictionary<int, SavedNoteRange> ranges = rangeIds.Length == 0
            ? []
            : await (repId is null ? db.ProductRanges.AsNoTracking() : NameableTo(repId))
                .Where(range => rangeIds.Contains(range.Id))
                .Select(range => new { range.Id, range.Name, range.IsArchived })
                .ToDictionaryAsync(
                    range => range.Id, range => new SavedNoteRange(range.Name, range.IsArchived), cancellationToken);
        return
        [
            .. notes.Select(note => new SavedCompetitorNote(
                note.Number,
                note.Text,
                note.Link,
                [.. SavedProduct.InNameOrder(note.ProductIds.Select(id => visible.GetValueOrDefault(id)), product => product)],
                note.CategoryId is { } id ? categories.GetValueOrDefault(id) : null,
                note.RangeId is { } rangeId ? ranges.GetValueOrDefault(rangeId) : null))
        ];
    }

    /// <summary>Describes the notes of several calls or prospects together, by the id that each comes with.</summary>
    public async Task<ILookup<int, SavedCompetitorNote>> DescribeNotesByIdAsync(
        string? repId, IReadOnlyList<(int Id, LinkedNote Note)> notes, CancellationToken cancellationToken = default) =>
        notes.Zip(await DescribeNotesAsync(repId, [.. notes.Select(row => row.Note)], cancellationToken))
            .ToLookup(row => row.First.Id, row => row.Second);

    internal IQueryable<CatalogItem> Unrestricted => db.CatalogItems.AsNoTracking().Where(i => i.RestrictionGroupId == null);

    internal async Task<CategoryMatch[]> BuyerCategoriesAsync(CancellationToken token)
    {
        CategoryTree tree = await LoadTreeAsync(Unrestricted, token);
        return [.. tree.InTreeOrder().Where(node => tree.CountBeneath(node) > 0)
            .Select(node => new CategoryMatch(node.Id, [.. tree.PathTo(node).Select(step => step.Name)]))];
    }

    private async Task<List<RepProduct>> DescribeAsync(
        string? repId, IQueryable<CatalogItem> products, int? locationId, CancellationToken cancellationToken)
    {
        List<RepProduct> rows = await ReadRowsAsync(repId, products, locationId, cancellationToken);

        // Each step of the chains is read at once: first the links, then the products that are not known yet.
        Dictionary<Guid, RepProduct> known = rows.ToDictionary(row => row.Id);
        Dictionary<Guid, Guid[]> links = [];
        Guid[] leaving = [.. known.Keys.Where(HasLeftActive)];
        for (int step = 0; step < MaxReplacementSteps && leaving.Length > 0; step++)
        {
            ILookup<Guid, Guid> found = (await db.ProductReplacements.AsNoTracking()
                    .Where(link => leaving.Contains(link.ProductId))
                    .ToListAsync(cancellationToken))
                .ToLookup(link => link.ProductId, link => link.ReplacementId);
            foreach (Guid id in leaving)
                links[id] = [.. found[id]];

            Guid[] replacementIds = [.. found.SelectMany(ids => ids).Distinct()];
            Guid[] unread = [.. replacementIds.Except(known.Keys)];
            if (unread.Length > 0)
            {
                foreach (RepProduct row in await ReadRowsAsync(
                             repId, VisibleTo(repId).Where(item => unread.Contains(item.Id)), locationId, cancellationToken))
                    known[row.Id] = row;
            }

            leaving = [.. replacementIds.Where(id => HasLeftActive(id) && !links.ContainsKey(id))];
        }

        return links.Count == 0 ? rows : [.. rows.Select(row => AddReplacements(row, []))];

        bool HasLeftActive(Guid id) =>
            known.TryGetValue(id, out RepProduct? row) && row.Availability != ProductAvailability.Active;

        // Chains can meet or go round in a circle, so what is above a product is left out beneath it.
        RepProduct AddReplacements(RepProduct product, Guid[] above)
        {
            if (above.Length >= MaxReplacementSteps || !links.TryGetValue(product.Id, out Guid[]? replacementIds))
                return product;

            Guid[] path = [.. above, product.Id];
            return product with
            {
                Replacements =
                [
                    .. replacementIds.Except(path)
                        .Select(id => known.GetValueOrDefault(id))
                        .OfType<RepProduct>()
                        .OrderBy(replacement => replacement.Name, StringComparer.OrdinalIgnoreCase)
                        .ThenBy(replacement => replacement.Sku, StringComparer.Ordinal)
                        .Select(replacement => AddReplacements(replacement, path))
                ]
            };
        }
    }

    /// <summary>Reads products without their replacements.</summary>
    private async Task<List<RepProduct>> ReadRowsAsync(
        string? repId, IQueryable<CatalogItem> products, int? locationId, CancellationToken cancellationToken)
    {
        IQueryable<CatalogItem> listed = db.ListedItems();
        IQueryable<CatalogItem> kept = db.KeptItems();
        IQueryable<CatalogItem> outside = OutsideRangesOf(repId);
        IQueryable<RunOutStock> runOut = db.RunOutStocks();
        DateOnly today = new BusinessCalendar(timeProvider).Today;
        List<RepProduct> rows = await products.Select(item => new RepProduct(
            item.Id,
            item.Sku,
            item.Name,
            item.UnitPrice,
            new ProductMeasure(item.Unit, item.MinimumQuantity, item.QuantityStep),
            listed.Any(other => other.Id == item.Id)
                ? item.MarkedAs
                : ProductAvailability.Unavailable,
            item.MarkedAs == ProductAvailability.RunOut
                ? runOut.Where(stock => stock.ProductId == item.Id).Select(stock => (decimal?)stock.Remaining).First()
                : null,
            item.ExpectedBack >= today ? item.ExpectedBack : null,
            item.MarkedAs == ProductAvailability.Unavailable,
            !kept.Any(other => other.Id == item.Id))
        {
            IsOutsideRanges = outside.Any(other => other.Id == item.Id)
        }).ToListAsync(cancellationToken);
        if (rows.Count == 0)
            return rows;

        if (locationId is not null)
        {
            IReadOnlyDictionary<Guid, CustomerPrice> prices = await db.PriceForCustomerAsync(
                db.Locations.Where(location => location.Id == locationId).Select(location => location.CustomerId),
                [.. rows.Select(row => new PricedProduct(row.Id, row.UnitPrice, row.Measure.Unit))],
                cancellationToken);
            rows = rows.ConvertAll(row => row with
            {
                UnitPrice = prices[row.Id].Price,
                TierPrices = prices[row.Id].Candidates
            });
        }

        Guid[] ids = [.. rows.Select(row => row.Id)];
        ILookup<(Guid, UnitOfMeasure), PriceStep> breaks = (await db.QuantityBreaks.AsNoTracking()
                .Where(b => ids.Contains(b.ProductId))
                .OrderBy(b => b.FromQuantity)
                .ToListAsync(cancellationToken))
            .ToLookup(b => (b.ProductId, b.Unit), b => new PriceStep(b.FromQuantity, b.Price));

        // A product without breaks keeps its empty lists, so that it stays equal when it is read again.
        return rows.ConvertAll(row => breaks.Contains((row.Id, row.Measure.Unit))
            ? row with
            {
                AllBreaks = [.. breaks[(row.Id, row.Measure.Unit)]],
                Breaks = PriceStep.Below(row.UnitPrice, breaks[(row.Id, row.Measure.Unit)])
            }
            : row);
    }

    /// <summary>Reads every category, counting only these products.</summary>
    private async Task<CategoryTree> LoadTreeAsync(
        IQueryable<CatalogItem> products, CancellationToken cancellationToken) =>
        new(await db.Categories.AsNoTracking()
            .OrderBy(c => c.NormalizedName)
            .Select(c => new CategoryNode(
                c.Id, c.ParentId, c.Name, c.NormalizedName, c.IsArchived, products.Count(item => item.CategoryId == c.Id)))
            .ToListAsync(cancellationToken));
}
