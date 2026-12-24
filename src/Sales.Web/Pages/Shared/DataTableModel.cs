namespace Sales.Web.Pages.Shared;

/// <param name="RowLinks">Where each row's first cell links to, in the order of the rows.</param>
public sealed record DataTableModel(
    string Caption,
    IReadOnlyList<string> Headers,
    IReadOnlyList<IReadOnlyList<string>> Rows,
    string CssClass = "table",
    bool VisuallyHiddenCaption = true,
    string? AriaLabelledBy = null,
    IReadOnlySet<int>? WrapColumnIndexes = null,
    IReadOnlyList<string?>? RowLinks = null);
