using System.Net;
using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.HeadOffice;

/// <summary>What the popover that chooses the other end of a link shows.</summary>
/// <param name="Linked">The ids of the products that are linked already in the chosen direction.</param>
/// <param name="Found">The products that match the search, or null before one.</param>
public sealed record ReplacementPicker(CatalogItemDto Product, HashSet<Guid> Linked, ProductMatchesDto? Found);

/// <summary>
///     A page that links products to their Replacements. It opens a popover over itself to find the other product, and
///     comes back to where the reader was once they have chosen it.
/// </summary>
public abstract class ReplacementPageModel(HeadOfficeCatalogClient catalog) : StaffDataPageModel
{
    private const int MaxFound = 20;

    protected HeadOfficeCatalogClient Catalog { get; } = catalog;

    /// <summary>The product that gets a link, or null while the popover is closed.</summary>
    [BindProperty(SupportsGet = true)] public Guid? LinkTo { get; set; }

    /// <summary>Whether that product is the new one, which replaces the product to choose, and not the old one.</summary>
    [BindProperty(SupportsGet = true)] public bool Replaces { get; set; }

    /// <summary>Words that the names and codes of the products to choose from contain.</summary>
    [BindProperty(SupportsGet = true)] public string? Find { get; set; }

    /// <summary>Why the product that was chosen could not be linked.</summary>
    public string? LinkProblem { get; private set; }

    /// <summary>Null while the popover is closed.</summary>
    public ReplacementPicker? Picker { get; private set; }

    /// <summary>The id of the part of the page that shows a product's links.</summary>
    public virtual string AnchorFor(Guid productId, bool replaces) => replaces ? "replaces" : "replaced-by";

    /// <summary>What an address or a form on this page says about the end of a link that it is for.</summary>
    /// <param name="chosen">The product at the other end, once it is known.</param>
    public static Dictionary<string, string> RouteFor(Guid linkTo, bool replaces, Guid? chosen = null)
    {
        var route = new Dictionary<string, string>
        {
            ["linkTo"] = $"{linkTo}", ["replaces"] = replaces ? "true" : "false"
        };
        if (chosen is { } id)
            route["chosen"] = $"{id}";
        return route;
    }

    public async Task<IActionResult> OnPostLinkReplacementAsync(Guid? chosen, CancellationToken cancellationToken)
    {
        if (LinkTo is not { } linkTo || chosen is not { } other)
            return BadRequest();

        ApiCallResult<ReplacementLinkDto> result = await ReadAccessAsync(Replaces
            ? Catalog.LinkReplacementAsync(other, linkTo, cancellationToken)
            : Catalog.LinkReplacementAsync(linkTo, other, cancellationToken));
        LinkProblem = result.StatusCode switch
        {
            HttpStatusCode.BadRequest => "A product can't replace itself. Choose another one.",
            HttpStatusCode.Conflict when Replaces =>
                "That product replaces this one already, and they can't replace each other. Remove that link first.",
            HttpStatusCode.Conflict =>
                "This product replaces that one already, and they can't replace each other. Remove that link first.",
            _ => null
        };
        if (LinkProblem is not null)
        {
            // This form sends nothing that the page's other forms ask for.
            ModelState.Clear();
            return await ShowPageAsync(cancellationToken);
        }

        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = "The Replacement is linked.";
        return GoBack(linkTo);
    }

    public async Task<IActionResult> OnPostUnlinkReplacementAsync(Guid? chosen, CancellationToken cancellationToken)
    {
        if (LinkTo is not { } linkTo || chosen is not { } other)
            return BadRequest();

        ApiCallResult<ReplacementLinkDto> result = await ReadAccessAsync(Replaces
            ? Catalog.UnlinkReplacementAsync(other, linkTo, cancellationToken)
            : Catalog.UnlinkReplacementAsync(linkTo, other, cancellationToken));
        if (result.Value is null && result.StatusCode != HttpStatusCode.NotFound)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = result.Value is null
            ? "The products were not linked any more, so nothing changed."
            : "The link is removed.";
        return GoBack(linkTo);
    }

    /// <summary>Reads what the page shows, and ends with <see cref="ShowWithPickerAsync" />.</summary>
    protected abstract Task<IActionResult> ShowPageAsync(CancellationToken cancellationToken);

    private protected override Task<IActionResult> LoadAsync(CancellationToken cancellationToken) =>
        ShowPageAsync(cancellationToken);

    /// <summary>Shows the page, with the popover over it when it is open.</summary>
    protected async Task<IActionResult> ShowWithPickerAsync(CancellationToken cancellationToken)
    {
        if (LinkTo is not { } linkTo)
            return Page();
        if (Find?.Length > CatalogLimits.MaxNameLength)
            return BadRequest();

        ApiCallResult<ProductDetailsDto> product = await ReadAccessAsync(Catalog.GetProductAsync(linkTo, cancellationToken));
        if (product.Value is not { } details)
            return StaffAccessFilter.Failure(product.StatusCode);

        ProductMatchesDto? found = null;
        if (!string.IsNullOrWhiteSpace(Find))
        {
            // The old product is often Unavailable already, and the new one may not be in a Range yet.
            ApiCallResult<FoundProductsDto> matches = await ReadAccessAsync(Catalog.SearchProductsAsync(
                new ProductSearchDto(Find, null, null, null, IncludeUnavailable: true), null, MaxFound, cancellationToken));
            if (matches.Value is null)
                return StaffAccessFilter.Failure(matches.StatusCode);
            found = matches.Value.Products;
        }

        LinkedProductDto[] linked = Replaces ? details.Replacements.Replaces : details.Replacements.ReplacedBy;
        Picker = new ReplacementPicker(details.Item, [.. linked.Select(other => other.Id)], found);
        return Page();
    }

    // The page's own address without the popover. Its product or Range stays in the path.
    private RedirectResult GoBack(Guid linkTo) =>
        Redirect(Url.Page(null, null, null, null, null, AnchorFor(linkTo, Replaces))!);
}
