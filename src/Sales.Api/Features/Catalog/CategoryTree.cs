namespace Sales.Api.Features.Catalog;

/// <summary>A category in the hierarchy, without product counts.</summary>
internal record CategoryHierarchyNode(
    int Id, int? ParentId, string Name, string NormalizedName, bool IsArchived);

/// <summary>A category with the number of products directly in it.</summary>
internal sealed record CategoryNode(
    int Id, int? ParentId, string Name, string NormalizedName, bool IsArchived, int ProductsHere)
    : CategoryHierarchyNode(Id, ParentId, Name, NormalizedName, IsArchived);

/// <summary>
///     The whole category hierarchy in memory without product counts, for breadcrumbs, search, and descendant lookups
///     that do not need per-category counts.
/// </summary>
/// <param name="nodes">Every category, in the order to list the ones that share a parent.</param>
internal class CategoryHierarchy(IReadOnlyList<CategoryHierarchyNode> nodes)
{
    private readonly Dictionary<int, CategoryHierarchyNode> _byId = nodes.ToDictionary(node => node.Id);
    private readonly ILookup<int?, CategoryHierarchyNode> _byParent = nodes.ToLookup(node => node.ParentId);

    public CategoryHierarchyNode? Find(int id) => _byId.GetValueOrDefault(id);

    /// <summary>The categories directly under a category, or at the top when it is null.</summary>
    public IEnumerable<CategoryHierarchyNode> ChildrenOf(int? id) => _byParent[id];

    /// <summary>The categories from the top of the tree down to this one, which comes last.</summary>
    public IReadOnlyList<CategoryHierarchyNode> PathTo(CategoryHierarchyNode node)
    {
        List<CategoryHierarchyNode> path = [node];
        while (path[^1].ParentId is { } parentId)
            path.Add(_byId[parentId]);
        path.Reverse();
        return path;
    }

    /// <summary>The same path as <see cref="PathTo" />, with only what a link needs.</summary>
    public CategoryLink[] LinksTo(CategoryHierarchyNode node) =>
        [.. PathTo(node).Select(step => new CategoryLink(step.Id, step.Name))];

    /// <summary>
    ///     The paths to the categories whose normalised names contain the text. Each branch is walked from the
    ///     top, so the paths come out in order.
    /// </summary>
    public IEnumerable<IReadOnlyList<CategoryHierarchyNode>> Search(string normalizedText) =>
        InTreeOrder()
            .Where(node => node.NormalizedName.Contains(normalizedText, StringComparison.Ordinal))
            .Select(PathTo);

    /// <summary>Every category, each followed by the ones beneath it.</summary>
    public IEnumerable<CategoryHierarchyNode> InTreeOrder() => ChildrenOf(null).SelectMany(WithDescendants);

    /// <summary>The category, followed by every category beneath it.</summary>
    public IEnumerable<CategoryHierarchyNode> WithDescendants(CategoryHierarchyNode node) =>
        ChildrenOf(node.Id).SelectMany(WithDescendants).Prepend(node);

    /// <summary>Whether a category is the other one, or is anywhere beneath it.</summary>
    public bool IsWithin(CategoryHierarchyNode node, CategoryHierarchyNode other) => PathTo(node).Contains(other);
}

/// <summary>
///     The whole category tree in memory, because breadcrumbs and counts need every level above or below a
///     category and a database query reads one level at a time.
/// </summary>
/// <param name="nodes">Every category, in the order to list the ones that share a parent.</param>
internal sealed class CategoryTree(IReadOnlyList<CategoryNode> nodes) : CategoryHierarchy(nodes)
{
    public new CategoryNode? Find(int id) => (CategoryNode?)base.Find(id);

    /// <summary>The categories directly under a category, or at the top when it is null.</summary>
    public new IEnumerable<CategoryNode> ChildrenOf(int? id) => base.ChildrenOf(id).Cast<CategoryNode>();

    /// <summary>The categories from the top of the tree down to this one, which comes last.</summary>
    public IReadOnlyList<CategoryNode> PathTo(CategoryNode node) => [.. base.PathTo(node).Cast<CategoryNode>()];

    /// <summary>Every category, each followed by the ones beneath it.</summary>
    public new IEnumerable<CategoryNode> InTreeOrder() => base.InTreeOrder().Cast<CategoryNode>();

    /// <summary>The category, followed by every category beneath it.</summary>
    public IEnumerable<CategoryNode> WithDescendants(CategoryNode node) =>
        base.WithDescendants(node).Cast<CategoryNode>();

    /// <summary>The products in a category and in every category below it.</summary>
    public int CountBeneath(CategoryNode node) => node.ProductsHere + ChildrenOf(node.Id).Sum(CountBeneath);
}
