using System.Net;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace Sales.Web.Services;

/// <summary>Says what is wrong with the quantities of a <see cref="BranchQuantityForm" />, on a page or to the grid.</summary>
internal static class BranchQuantityProblems
{
    /// <summary>Adds what is wrong with the quantities. Returns false when nothing is.</summary>
    internal static bool AddProblems(
        this BranchQuantityForm form, ModelStateDictionary state, MeasureDto measure, int[] branchIds)
    {
        foreach ((int? branchId, string text) in form.FindProblems(measure, branchIds))
            state.AddModelError(
                branchId is { } id ? BranchQuantityForm.KeyFor(id) : BranchQuantityForm.AllKey, text);
        return !state.IsValid;
    }

    /// <summary>Puts what <see cref="AddProblems" /> found into one text for a row of the grid, by column.</summary>
    internal static string DescribeProblems(ModelStateDictionary state, IEnumerable<ChainBranchDto> branches) =>
        $"Not saved. {string.Join(" ", branches.Select(branch => (Key: BranchQuantityForm.KeyFor(branch.Id), branch.Name))
            .Prepend((Key: BranchQuantityForm.AllKey, Name: "All"))
            .Where(column => state[column.Key] is { Errors.Count: > 0 })
            .Select(column => $"{column.Name}: {state[column.Key]!.Errors[0].ErrorMessage}."))}";

    /// <summary>Tells the script of the grid that a row was not saved, and whether sending it again may help.</summary>
    internal static JsonResult RowProblem(HttpStatusCode? status, string problem, bool canRetry = false) =>
        new(new { problem, canRetry }) { StatusCode = (int?)status };
}

/// <summary>What the page shows to enter the quantities of one product for every branch, and for some their own.</summary>
/// <param name="SaveUrl">Where the form is sent.</param>
/// <param name="CancelUrl">Where to go without saving.</param>
public sealed record BranchQuantityView(
    BranchOrder Order, RepProductDto Product, BranchQuantityForm Form, string SaveUrl, string CancelUrl);

/// <summary>Products in the grid under one heading.</summary>
/// <param name="Note">What to add to the heading, or null.</param>
/// <param name="IdPrefix">Starts the id of each row. Its place in the list ends it.</param>
/// <param name="FirstUrl">Where "First page" goes, or null when already on the first page.</param>
/// <param name="NextUrl">Where "Next page" goes, or null when these are all.</param>
public sealed record BranchGridSection(
    string Name, string? Note, RepProductDto[] Products, string IdPrefix, string? FirstUrl, string? NextUrl);

/// <summary>The grid of products and branches. What is on the order comes first, and is left out of the sections.</summary>
/// <param name="SaveUrl">Where the script sends each row that changed.</param>
/// <param name="ChangeUrl">The page to enter the quantities of one product, for a line that needs new ones.</param>
/// <param name="EmptyText">What to say when there is nothing to show.</param>
public sealed record BranchGridView(
    BranchOrder Order,
    BranchGridSection[] Sections,
    string SaveUrl,
    Func<Guid, string> ChangeUrl,
    string EmptyText)
{
    public bool IsEmpty => Order.Lines.Length == 0 && Sections.All(section => section.Products.Length == 0);
}
