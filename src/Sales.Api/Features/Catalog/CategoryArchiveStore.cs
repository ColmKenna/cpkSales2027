using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;

namespace Sales.Api.Features.Catalog;

/// <summary>What stands in the way of archiving a category, or that nothing does.</summary>
internal enum CategoryArchiveStatus
{
    Allowed,
    AlreadyArchived,
    NeedsDestination,
    DestinationInside,
    DestinationArchived
}

/// <summary>
///     The subcategories that are archived along with a category, and the products that leave them, at every level
///     beneath it. Subcategories that were archived before are not counted.
/// </summary>
internal sealed record CategoryArchiveImpact(int Subcategories, int Products);

/// <summary>
///     What archiving a category would do. Both paths run from the top of the tree. Path ends with the category
///     itself, and Destination with the one that its products go to. Destination is empty before one is chosen.
/// </summary>
internal sealed record CategoryArchivePreview(
    IReadOnlyList<CategoryLink> Path,
    IReadOnlyList<CategoryLink> Destination,
    CategoryArchiveStatus Status,
    CategoryArchiveImpact Impact);

internal enum ArchiveCategoryStatus
{
    Archived,
    NotFound,
    Refused
}

/// <param name="Archive">What was archived, and where its products went. Null unless it was.</param>
internal readonly record struct ArchiveCategoryResult(
    ArchiveCategoryStatus Status, CategoryArchivePreview? Archive = null);

internal enum UnarchiveCategoryStatus
{
    Active,
    NotFound,
    ParentArchived
}

internal readonly record struct UnarchiveCategoryResult(UnarchiveCategoryStatus Status, CategoryLink? Category = null);

/// <summary>
///     Archives categories and makes them active again. A category is archived together with everything beneath it,
///     and its products go to an active category, so an archived category never holds products.
/// </summary>
internal sealed class CategoryArchiveStore(OrderingDbContext db, CategoryStore categories)
{
    /// <summary>
    ///     Says what archiving a category would do. Returns null when the category, or a destination that is given,
    ///     does not exist.
    /// </summary>
    /// <param name="destinationId">Where the products go. Needed only when there are any.</param>
    public async Task<CategoryArchivePreview?> PreviewAsync(
        int categoryId, int? destinationId, CancellationToken cancellationToken = default) =>
        Preview(await categories.LoadTreeAsync(cancellationToken), categoryId, destinationId);

    /// <summary>
    ///     Moves every product beneath a category to the destination, then archives the category and everything beneath
    ///     it. Refuses when that is not allowed, or when it would no longer affect exactly what was expected.
    /// </summary>
    public Task<ArchiveCategoryResult> ArchiveAsync(
        int categoryId,
        int? destinationId,
        CategoryArchiveImpact expected,
        CancellationToken cancellationToken = default) =>
        db.InSerializableTransactionAsync(
            async cancellation =>
            {
                CategoryTree tree = await categories.LoadTreeAsync(cancellation);
                CategoryArchivePreview? preview = Preview(tree, categoryId, destinationId);
                if (preview is null)
                    return new ArchiveCategoryResult(ArchiveCategoryStatus.NotFound);
                if (preview.Status != CategoryArchiveStatus.Allowed || preview.Impact != expected)
                    return new ArchiveCategoryResult(ArchiveCategoryStatus.Refused);

                int[] ids = [.. tree.WithDescendants(tree.Find(categoryId)!).Select(node => node.Id)];
                if (preview.Impact.Products > 0)
                    await db.CatalogItems
                        .Where(item => item.CategoryId != null && ids.Contains(item.CategoryId.Value))
                        .ExecuteUpdateAsync(item => item.SetProperty(i => i.CategoryId, destinationId), cancellation);
                await db.Categories
                    .Where(c => ids.Contains(c.Id))
                    .ExecuteUpdateAsync(c => c.SetProperty(x => x.IsArchived, true), cancellation);
                return new ArchiveCategoryResult(ArchiveCategoryStatus.Archived, preview);
            },
            cancellationToken);

    /// <summary>
    ///     Makes one category active again, but not the ones beneath it. Repeating it changes nothing. Products that
    ///     went elsewhere stay there.
    /// </summary>
    public Task<UnarchiveCategoryResult> UnarchiveAsync(int categoryId, CancellationToken cancellationToken = default) =>
        db.InSerializableTransactionAsync(
            async cancellation =>
            {
                var category = await db.Categories
                    .Where(c => c.Id == categoryId)
                    .Select(c => new { c.Name, IsParentArchived = c.Parent != null && c.Parent.IsArchived })
                    .SingleOrDefaultAsync(cancellation);
                if (category is null)
                    return new UnarchiveCategoryResult(UnarchiveCategoryStatus.NotFound);
                if (category.IsParentArchived)
                    return new UnarchiveCategoryResult(UnarchiveCategoryStatus.ParentArchived);

                await db.Categories
                    .Where(c => c.Id == categoryId)
                    .ExecuteUpdateAsync(c => c.SetProperty(x => x.IsArchived, false), cancellation);
                return new UnarchiveCategoryResult(
                    UnarchiveCategoryStatus.Active, new CategoryLink(categoryId, category.Name));
            },
            cancellationToken);

    private static CategoryArchivePreview? Preview(CategoryTree tree, int categoryId, int? destinationId)
    {
        CategoryNode? destination = destinationId is { } id ? tree.Find(id) : null;
        if (tree.Find(categoryId) is not { } category || (destinationId is not null && destination is null))
            return null;

        var impact = new CategoryArchiveImpact(
            tree.WithDescendants(category).Skip(1).Count(node => !node.IsArchived), tree.CountBeneath(category));
        return new CategoryArchivePreview(
            tree.LinksTo(category),
            destination is null ? [] : tree.LinksTo(destination),
            Check(tree, category, destination, impact),
            impact);
    }

    private static CategoryArchiveStatus Check(
        CategoryTree tree, CategoryNode category, CategoryNode? destination, CategoryArchiveImpact impact)
    {
        if (category.IsArchived)
            return CategoryArchiveStatus.AlreadyArchived;
        if (impact.Products == 0)
            return CategoryArchiveStatus.Allowed;
        if (destination is null)
            return CategoryArchiveStatus.NeedsDestination;
        if (tree.IsWithin(destination, category))
            return CategoryArchiveStatus.DestinationInside;
        return destination.IsArchived ? CategoryArchiveStatus.DestinationArchived : CategoryArchiveStatus.Allowed;
    }
}
