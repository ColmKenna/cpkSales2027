using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Net;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.HeadOffice;

public sealed partial class ProductDetailsModel
{
    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        if (ReplacesPrice is not { } replacesPrice)
            return BadRequest();
        if (!HasErrorsIn(nameof(BasePrice)))
        {
            if (BasePrice is null)
                ModelState.AddModelError(nameof(BasePrice), "Enter a base price.");
            else if (!CatalogLimits.IsPrice(BasePrice.Value))
                ModelState.AddModelError(nameof(BasePrice), new PriceAttribute().FormatErrorMessage("Base price"));
        }

        if (HasErrorsIn(nameof(BasePrice)) || HasErrorsIn(nameof(StartsOn)))
            return await ShowPageAsync(cancellationToken);
        if (StartsOn is { } startsOn)
            return await ScheduleAsync(BasePrice!.Value, startsOn, cancellationToken);

        ApiCallResult<CatalogItemDto> result = await ReadAccessAsync(
            Catalog.ChangeBasePriceAsync(ProductId, BasePrice!.Value, replacesPrice, cancellationToken));
        if (result.StatusCode == HttpStatusCode.Conflict)
        {
            ModelState.AddModelError(nameof(BasePrice),
                "Someone else changed this price while you had the page open, so yours was not saved. " +
                "The current price is now shown above. Change it again if yours is still right.");
            return await ShowPageAsync(cancellationToken);
        }

        if (result.Value is not { } changed)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = $"The base price is now {changed.PriceText}.";
        return RedirectToPage(new { ProductId });
    }

    public async Task<IActionResult> OnPostCancelScheduledAsync(
        DateOnly? scheduledFor, CancellationToken cancellationToken)
    {
        if (scheduledFor is not { } startsOn)
            return BadRequest();

        ApiCallResult<CancelledPriceDto> result = await ReadAccessAsync(
            Catalog.CancelScheduledPriceAsync(ProductId, startsOn, cancellationToken));
        if (result.Value is not null)
            StatusMessage = $"The price from {FormatDay(startsOn)} is cancelled.";
        else if (result.StatusCode == HttpStatusCode.NotFound)
            ErrorMessage = $"The price from {FormatDay(startsOn)} has already started or been cancelled.";
        else
            return StaffAccessFilter.Failure(result.StatusCode);
        return RedirectToPage(new { ProductId });
    }

    public async Task<IActionResult> OnPostAddBreakAsync(CancellationToken cancellationToken)
    {
        if (!Array.Exists(Units.All, option => option.Unit == BreakUnit))
            return BadRequest();

        bool isEach = BreakUnit == Units.Each;
        decimal? from = Units.Read(BreakFrom);
        if (from is not { } entered || !Quantities.IsBreak(entered, isWhole: isEach))
            ModelState.AddModelError(nameof(BreakFrom), isEach
                ? $"Enter a whole number from 2 to {CallLimits.MaxOrderQuantity}."
                : $"Enter a number up to {CallLimits.MaxOrderQuantity}, such as 12.5.");
        if (!HasErrorsIn(nameof(BreakPrice)) && (BreakPrice is not { } price || !CatalogLimits.IsPrice(price)))
            ModelState.AddModelError(nameof(BreakPrice), new PriceAttribute().FormatErrorMessage(nameof(BreakPrice)));
        if (HasErrorsIn(nameof(BreakFrom)) || HasErrorsIn(nameof(BreakPrice)))
            return await ShowPageAsync(cancellationToken);

        ApiCallResult<QuantityBreakDto> result = await ReadAccessAsync(
            Catalog.AddQuantityBreakAsync(ProductId, from!.Value, BreakPrice!.Value, BreakUnit!, cancellationToken));
        string? problem = result.StatusCode switch
        {
            HttpStatusCode.Conflict =>
                $"There is already a break at {Units.BreakQuantityText(from.Value, BreakUnit!)}, so yours was not saved. " +
                "Remove that one below first, or enter another quantity.",
            HttpStatusCode.PreconditionFailed =>
                "Someone else changed the unit of this product while you had the page open, so nothing was saved. " +
                "Enter the quantity and price for the unit shown now.",
            HttpStatusCode.BadRequest =>
                "Enter more than the least that can be ordered. To change the price of every quantity, change the base price.",
            _ => null
        };
        if (problem is not null)
        {
            ModelState.AddModelError(nameof(BreakFrom), problem);
            return await ShowPageAsync(cancellationToken);
        }

        if (result.Value is not { } added)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = $"Saved the quantity break {added.Text}. {added.Warning ?? "It applies from now on."}";
        return RedirectToPage(new { ProductId });
    }

    public async Task<IActionResult> OnPostRemoveBreakAsync(CancellationToken cancellationToken)
    {
        if (Units.Read(BreakFrom) is not { } from || !Array.Exists(Units.All, option => option.Unit == BreakUnit))
            return BadRequest();

        ApiCallResult<RemovedQuantityBreakDto> result = await ReadAccessAsync(
            Catalog.RemoveQuantityBreakAsync(ProductId, from, BreakUnit!, cancellationToken));

        // One that is gone already is what was asked for.
        if (result.Value is null && result.StatusCode != HttpStatusCode.NotFound)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = $"The quantity break at {Units.BreakQuantityText(from, BreakUnit!)} is removed.";
        return RedirectToPage(new { ProductId });
    }

    private async Task<IActionResult> ScheduleAsync(
        decimal price, DateOnly startsOn, CancellationToken cancellationToken)
    {
        ApiCallResult<ScheduledPriceDto> result = await ReadAccessAsync(
            Catalog.SchedulePriceAsync(ProductId, price, startsOn, cancellationToken));
        switch (result.StatusCode)
        {
            case HttpStatusCode.Conflict:
                ModelState.AddModelError(nameof(StartsOn),
                    $"Another price already starts on {FormatDay(startsOn)}, so yours was not saved. " +
                    "Cancel that one below first, or choose another day.");
                return await ShowPageAsync(cancellationToken);
            case HttpStatusCode.BadRequest:
                ModelState.AddModelError(nameof(StartsOn),
                    "Choose a day after today, or leave this empty to change the price now.");
                return await ShowPageAsync(cancellationToken);
        }

        if (result.Value is not { } scheduled)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = $"The base price changes to {scheduled.Price:C} on {FormatDay(scheduled.StartsOn)}.";
        return RedirectToPage(new { ProductId });
    }
}
