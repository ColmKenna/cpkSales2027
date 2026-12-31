using System.Text;
using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.Catalog;

/// <summary>
///     Reads and adds the public catalog's items. Nobody needs permission to read it, so a restricted item is never
///     in it, and neither is one that is unavailable. One that is only temporarily unavailable is. Reps find those through <see cref="RepProductStore" />. Sibling features read them through <see cref="ICatalogItemLookup" />.
/// </summary>
internal sealed class CatalogStore(OrderingDbContext db, TimeProvider timeProvider) : ICatalogItemLookup
{
    public const int DefaultPageLimit = CursorPagination.DefaultPageLimit;
    public const int MaxPageLimit = CursorPagination.MaxPageLimit;

    private const int MaxCursorByteLength = 512;

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private IQueryable<CatalogItem> PublicItems =>
        db.ListedItems().AsNoTracking().Where(item => item.RestrictionGroupId == null);

    public async Task<CatalogPage> ListAsync(
        int? limit,
        string? cursor = null,
        CancellationToken cancellationToken = default)
    {
        int effectiveLimit = CursorPagination.ResolveLimit(limit);

        IQueryable<CatalogItem> query = PublicItems;
        if (cursor is not null)
        {
            if (!TryParseCursor(cursor, out CatalogCursor position))
                throw new ArgumentException("Cursor is invalid.", nameof(cursor));

            query = query.Where(item => string.Compare(item.Sku, position.Sku) > 0);
        }

        IQueryable<RunOutStock> runOut = db.RunOutStocks();
        DateOnly today = new BusinessCalendar(timeProvider).Today;

        // One extra row shows whether another page follows, without a separate count.
        List<PublicCatalogItem> items = await query
            .OrderBy(item => item.Sku)
            .Take(effectiveLimit + 1)
            .Select(item => new PublicCatalogItem(
                item.Id, item.Sku, item.Name, item.UnitPrice,
                new ProductMeasure(item.Unit, item.MinimumQuantity, item.QuantityStep), item.MarkedAs,
                item.MarkedAs == ProductAvailability.RunOut
                    ? runOut.Where(stock => stock.ProductId == item.Id).Select(stock => (decimal?)stock.Remaining).First()
                    : null,
                item.ExpectedBack >= today ? item.ExpectedBack : null))
            .ToListAsync(cancellationToken);

        bool hasMore = CursorPagination.TrimLookahead(items, effectiveLimit);
        return new CatalogPage(await NameReplacementsAsync(items, cancellationToken), hasMore ? EncodeCursor(items[^1].Sku) : null);
    }

    public async Task<PublicCatalogItem?> FindByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        IQueryable<RunOutStock> runOut = db.RunOutStocks();
        DateOnly today = new BusinessCalendar(timeProvider).Today;
        PublicCatalogItem? found = await PublicItems
            .Where(item => item.Id == id)
            .Select(item => new PublicCatalogItem(
                item.Id, item.Sku, item.Name, item.UnitPrice,
                new ProductMeasure(item.Unit, item.MinimumQuantity, item.QuantityStep), item.MarkedAs,
                item.MarkedAs == ProductAvailability.RunOut
                    ? runOut.Where(stock => stock.ProductId == item.Id).Select(stock => (decimal?)stock.Remaining).First()
                    : null,
                item.ExpectedBack >= today ? item.ExpectedBack : null))
            .FirstOrDefaultAsync(cancellationToken);
        return found is null ? null : (await NameReplacementsAsync([found], cancellationToken))[0];
    }

    private async Task<IReadOnlyList<PublicCatalogItem>> NameReplacementsAsync(
        IReadOnlyList<PublicCatalogItem> items, CancellationToken cancellationToken)
    {
        Guid[] leaving = [.. items.Where(item => item.Availability != ProductAvailability.Active).Select(item => item.Id)];
        ILookup<Guid, LinkedProduct> replacements = await db.ReadReplacementsAsync(leaving, PublicItems, cancellationToken);
        return
        [
            .. items.Select(item => replacements.Contains(item.Id)
                ? item with { ReplacedBy = [.. replacements[item.Id].Select(replacement => replacement.Name)] }
                : item)
        ];
    }

    /// <summary>Adds an item together with its place in a range, or nothing at all.</summary>
    /// <param name="rangeId">
    ///     The active range to put it in, or null for none. Give one only inside a serializable transaction, which keeps
    ///     the range from being archived until the item is saved.
    /// </param>
    public async Task<CatalogCreateResult> TryAddAsync(
        string sku,
        string name,
        decimal unitPrice,
        int? categoryId = null,
        ProductMeasure? measure = null,
        int? rangeId = null,
        CancellationToken cancellationToken = default)
    {
        string normalizedSku = sku.Trim().ToUpperInvariant();
        var item = CatalogItem.Create(
            Guid.CreateVersion7(), normalizedSku, name.Trim(), unitPrice, categoryId, timeProvider.GetUtcNow(), measure);
        if (rangeId is { } id)
        {
            if (!await db.ProductRanges.AnyAsync(range => range.Id == id && !range.IsArchived, cancellationToken))
                return CatalogCreateResult.RangeNotActive;

            db.RangeProducts.Add(new RangeProduct { RangeId = id, ProductId = item.Id });
        }

        bool added = await db.TryInsertAsync(
            item,
            () => db.CatalogItems.AnyAsync(existing => existing.Sku == normalizedSku, cancellationToken),
            cancellationToken);

        return added
            ? CatalogCreateResult.Created(CatalogProjections.MapToSummary(item))
            : CatalogCreateResult.DuplicateSku(normalizedSku);
    }

    internal static bool TryParseCursor(string? cursor, out CatalogCursor parsed)
    {
        parsed = default;
        Span<byte> buffer = stackalloc byte[MaxCursorByteLength];
        if (!CursorPagination.TryDecodeVersionedPayload(cursor, buffer, minPayloadLength: 1, out ReadOnlySpan<byte> payload))
            return false;

        string sku;
        try
        {
            sku = StrictUtf8.GetString(payload);
        }
        catch (DecoderFallbackException)
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(sku))
            return false;

        parsed = new CatalogCursor(sku);
        return true;
    }

    private static string EncodeCursor(string sku) =>
        CursorPagination.EncodeVersionedPayload(
            StrictUtf8.GetByteCount(sku),
            sku,
            static (payload, value) => StrictUtf8.GetBytes(value.AsSpan(), payload));

    internal readonly record struct CatalogCursor(string Sku);
}

internal readonly record struct CatalogCreateResult(
    CatalogItemSummary? Item,
    bool IsDuplicateSku,
    string? ConflictingSku,
    bool IsRangeNotActive = false)
{
    /// <summary>There is no range with the id, or it is archived.</summary>
    public static CatalogCreateResult RangeNotActive => new(null, false, null, IsRangeNotActive: true);

    public static CatalogCreateResult Created(CatalogItemSummary item) => new(item, false, null);

    public static CatalogCreateResult DuplicateSku(string sku) => new(null, true, sku);
}
