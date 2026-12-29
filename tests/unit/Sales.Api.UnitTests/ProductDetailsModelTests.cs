using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Logging.Abstractions;
using Sales.Web.Pages.Staff.HeadOffice;
using Sales.Web.Services;

namespace Sales.Api.UnitTests;

public sealed class ProductDetailsModelTests
{
    private static readonly Guid ProductId = Guid.NewGuid();
    private static readonly MeasureDto Each = new("Each", 1m, 1m);
    private static readonly CatalogItemDto Item = new(ProductId, "SPF-30", "SPF 30 Cream", 10m, Each);
    private static readonly ProductDetailsDto Details = new(
        Item,
        Availability: "Active",
        MarkedAs: "Active",
        RunOut: null,
        ExpectedBack: null,
        CategoryPath: [],
        Prices: [],
        ScheduledPrices: [],
        QuantityBreaks: [],
        RestrictionGroupId: null,
        RestrictionGroups: [],
        Classification: new ProductClassificationDto(null, [], null, [], null),
        Choices: new ClassificationChoicesDto([], [], [], []),
        Ranges: [],
        Replacements: new ProductReplacementsDto([], []));

    [Fact]
    public async Task Should_ValidateAndMapApiResponses_When_UpdatingAvailability()
    {
        // Invalid MarkedAs or RunOutUnit returns BadRequest without hitting API.
        ProductDetailsModel invalidMark = CreateModel(_ => throw new InvalidOperationException("Unexpected call"));
        invalidMark.MarkedAs = "Unknown";
        Assert.IsType<BadRequestResult>(await invalidMark.OnPostAvailabilityAsync(CancellationToken.None));

        ProductDetailsModel invalidUnit = CreateModel(_ => throw new InvalidOperationException("Unexpected call"));
        invalidUnit.MarkedAs = "RunOut";
        invalidUnit.RunOutUnit = "Invalid";
        Assert.IsType<BadRequestResult>(await invalidUnit.OnPostAvailabilityAsync(CancellationToken.None));

        // Invalid ExpectedBack ModelState removes raw binding error and adds only friendly error, retaining MarkedAs.
        ProductDetailsModel invalidDay = CreateModel(_ => new HttpResponseMessage(HttpStatusCode.OK));
        invalidDay.MarkedAs = "TemporarilyUnavailable";
        invalidDay.ModelState.AddModelError(nameof(ProductDetailsModel.ExpectedBack), "Raw binding error");
        Assert.IsType<PageResult>(await invalidDay.OnPostAvailabilityAsync(CancellationToken.None));
        ModelError onlyError = Assert.Single(invalidDay.ModelState[nameof(ProductDetailsModel.ExpectedBack)]!.Errors);
        Assert.Equal(
            "Choose a day after today and less than a year away, or leave this empty.",
            onlyError.ErrorMessage);
        Assert.Equal("TemporarilyUnavailable", invalidDay.MarkedAs);

        // Invalid RunOutQuantity adds ModelState error.
        ProductDetailsModel invalidQty = CreateModel(_ => new HttpResponseMessage(HttpStatusCode.OK));
        invalidQty.MarkedAs = "RunOut";
        invalidQty.RunOutUnit = "Each";
        invalidQty.RunOutQuantity = "0";
        Assert.IsType<PageResult>(await invalidQty.OnPostAvailabilityAsync(CancellationToken.None));
        Assert.NotEmpty(invalidQty.ModelState[nameof(ProductDetailsModel.RunOutQuantity)]!.Errors);

        // Conflict (409) redirects with retired ErrorMessage.
        ProductDetailsModel conflict = CreateModel(_ => new HttpResponseMessage(HttpStatusCode.Conflict));
        conflict.MarkedAs = "Discontinuing";
        Assert.IsType<RedirectToPageResult>(await conflict.OnPostAvailabilityAsync(CancellationToken.None));
        Assert.Contains("retired this product", conflict.ErrorMessage);

        // BadRequest (400) for TemporarilyUnavailable adds ExpectedBack error.
        ProductDetailsModel badDay = CreateModel(_ => new HttpResponseMessage(HttpStatusCode.BadRequest));
        badDay.MarkedAs = "TemporarilyUnavailable";
        badDay.ExpectedBack = new DateOnly(2020, 1, 1);
        Assert.IsType<PageResult>(await badDay.OnPostAvailabilityAsync(CancellationToken.None));
        Assert.Single(badDay.ModelState[nameof(ProductDetailsModel.ExpectedBack)]!.Errors);

        // PreconditionFailed (412) adds RunOutQuantity unit-changed error.
        ProductDetailsModel precondition = CreateModel(_ => new HttpResponseMessage(HttpStatusCode.PreconditionFailed));
        precondition.MarkedAs = "RunOut";
        precondition.RunOutUnit = "Each";
        precondition.RunOutQuantity = "5";
        Assert.IsType<PageResult>(await precondition.OnPostAvailabilityAsync(CancellationToken.None));
        Assert.Contains(
            "changed the unit",
            Assert.Single(precondition.ModelState[nameof(ProductDetailsModel.RunOutQuantity)]!.Errors).ErrorMessage);

        // Happy paths for BringBack = false and BringBack = true.
        ProductDetailsModel marked = CreateModel(_ => JsonResponse(new MarkedProductDto("Discontinuing")));
        marked.MarkedAs = "Discontinuing";
        Assert.IsType<RedirectToPageResult>(await marked.OnPostAvailabilityAsync(CancellationToken.None));
        Assert.Equal("The product is marked as Discontinuing.", marked.StatusMessage);

        ProductDetailsModel broughtBack = CreateModel(_ => JsonResponse(new MarkedProductDto("Discontinuing")));
        broughtBack.MarkedAs = "Discontinuing";
        broughtBack.BringBack = true;
        Assert.IsType<RedirectToPageResult>(await broughtBack.OnPostAvailabilityAsync(CancellationToken.None));
        Assert.Equal(
            "The product is no longer retired, and is marked as Discontinuing.",
            broughtBack.StatusMessage);
    }

    [Fact]
    public async Task Should_ValidateAndMapApiResponses_When_AddingQuantityBreak()
    {
        // Invalid BreakUnit returns BadRequest.
        ProductDetailsModel invalidUnit = CreateModel(_ => throw new InvalidOperationException("Unexpected call"));
        invalidUnit.BreakUnit = "Invalid";
        Assert.IsType<BadRequestResult>(await invalidUnit.OnPostAddBreakAsync(CancellationToken.None));

        // Invalid BreakFrom and BreakPrice add errors on both fields.
        ProductDetailsModel invalidFields = CreateModel(_ => new HttpResponseMessage(HttpStatusCode.OK));
        invalidFields.BreakUnit = "Each";
        invalidFields.BreakFrom = "0";
        invalidFields.BreakPrice = 0m;
        Assert.IsType<PageResult>(await invalidFields.OnPostAddBreakAsync(CancellationToken.None));
        Assert.NotEmpty(invalidFields.ModelState[nameof(ProductDetailsModel.BreakFrom)]!.Errors);
        Assert.NotEmpty(invalidFields.ModelState[nameof(ProductDetailsModel.BreakPrice)]!.Errors);

        // 409, 412, and 400 map to distinct BreakFrom messages.
        ProductDetailsModel conflict = CreateModel(_ => new HttpResponseMessage(HttpStatusCode.Conflict));
        conflict.BreakUnit = "Each";
        conflict.BreakFrom = "10";
        conflict.BreakPrice = 8m;
        Assert.IsType<PageResult>(await conflict.OnPostAddBreakAsync(CancellationToken.None));
        Assert.Contains(
            "already a break",
            Assert.Single(conflict.ModelState[nameof(ProductDetailsModel.BreakFrom)]!.Errors).ErrorMessage);

        ProductDetailsModel precondition = CreateModel(_ => new HttpResponseMessage(HttpStatusCode.PreconditionFailed));
        precondition.BreakUnit = "Each";
        precondition.BreakFrom = "10";
        precondition.BreakPrice = 8m;
        Assert.IsType<PageResult>(await precondition.OnPostAddBreakAsync(CancellationToken.None));
        Assert.Contains(
            "changed the unit",
            Assert.Single(precondition.ModelState[nameof(ProductDetailsModel.BreakFrom)]!.Errors).ErrorMessage);

        ProductDetailsModel badRequest = CreateModel(_ => new HttpResponseMessage(HttpStatusCode.BadRequest));
        badRequest.BreakUnit = "Each";
        badRequest.BreakFrom = "10";
        badRequest.BreakPrice = 8m;
        Assert.IsType<PageResult>(await badRequest.OnPostAddBreakAsync(CancellationToken.None));
        Assert.Contains(
            "more than the least",
            Assert.Single(badRequest.ModelState[nameof(ProductDetailsModel.BreakFrom)]!.Errors).ErrorMessage);

        // Happy path redirects with Saved message.
        var saved = new QuantityBreakDto(10m, 8m, "Each", IsInUse: true, NotAbove: null);
        ProductDetailsModel ok = CreateModel(_ => JsonResponse(saved));
        ok.BreakUnit = "Each";
        ok.BreakFrom = "10";
        ok.BreakPrice = 8m;
        Assert.IsType<RedirectToPageResult>(await ok.OnPostAddBreakAsync(CancellationToken.None));
        Assert.StartsWith("Saved the quantity break", ok.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Should_ValidateChangeAndScheduleBasePrice_When_PostingProductDetails()
    {
        // Null ReplacesPrice returns BadRequest.
        ProductDetailsModel noReplaces = CreateModel(_ => throw new InvalidOperationException("Unexpected call"));
        Assert.IsType<BadRequestResult>(await noReplaces.OnPostAsync(CancellationToken.None));

        // Null BasePrice adds required error.
        ProductDetailsModel nullPrice = CreateModel(_ => new HttpResponseMessage(HttpStatusCode.OK));
        nullPrice.ReplacesPrice = 10m;
        Assert.IsType<PageResult>(await nullPrice.OnPostAsync(CancellationToken.None));
        Assert.Equal(
            "Enter a base price.",
            Assert.Single(nullPrice.ModelState[nameof(ProductDetailsModel.BasePrice)]!.Errors).ErrorMessage);

        // Invalid BasePrice adds validation error.
        ProductDetailsModel negativePrice = CreateModel(_ => new HttpResponseMessage(HttpStatusCode.OK));
        negativePrice.ReplacesPrice = 10m;
        negativePrice.BasePrice = -1m;
        Assert.IsType<PageResult>(await negativePrice.OnPostAsync(CancellationToken.None));
        Assert.Single(negativePrice.ModelState[nameof(ProductDetailsModel.BasePrice)]!.Errors);

        // Invalid StartsOn ModelState stops before write call.
        ProductDetailsModel invalidStart = CreateModel(_ => throw new InvalidOperationException("Unexpected write"));
        invalidStart.ReplacesPrice = 10m;
        invalidStart.BasePrice = 12m;
        invalidStart.ModelState.AddModelError(nameof(ProductDetailsModel.StartsOn), "Invalid date");
        Assert.IsType<PageResult>(await invalidStart.OnPostAsync(CancellationToken.None));

        // Immediate base price change happy path and Conflict (409).
        ProductDetailsModel changed = CreateModel(_ => JsonResponse(Item with { UnitPrice = 12m }));
        changed.ReplacesPrice = 10m;
        changed.BasePrice = 12m;
        Assert.IsType<RedirectToPageResult>(await changed.OnPostAsync(CancellationToken.None));
        Assert.StartsWith("The base price is now", changed.StatusMessage, StringComparison.Ordinal);

        ProductDetailsModel conflict = CreateModel(_ => new HttpResponseMessage(HttpStatusCode.Conflict));
        conflict.ReplacesPrice = 10m;
        conflict.BasePrice = 12m;
        Assert.IsType<PageResult>(await conflict.OnPostAsync(CancellationToken.None));
        Assert.Contains(
            "Someone else changed this price",
            Assert.Single(conflict.ModelState[nameof(ProductDetailsModel.BasePrice)]!.Errors).ErrorMessage);

        // Scheduled price happy path, Conflict (409), and BadRequest (400).
        var startDay = new DateOnly(2027, 2, 1);
        ProductDetailsModel scheduled = CreateModel(_ => JsonResponse(new ScheduledPriceDto(12m, startDay)));
        scheduled.ReplacesPrice = 10m;
        scheduled.BasePrice = 12m;
        scheduled.StartsOn = startDay;
        Assert.IsType<RedirectToPageResult>(await scheduled.OnPostAsync(CancellationToken.None));
        Assert.StartsWith("The base price changes to", scheduled.StatusMessage, StringComparison.Ordinal);

        ProductDetailsModel schedConflict = CreateModel(_ => new HttpResponseMessage(HttpStatusCode.Conflict));
        schedConflict.ReplacesPrice = 10m;
        schedConflict.BasePrice = 12m;
        schedConflict.StartsOn = startDay;
        Assert.IsType<PageResult>(await schedConflict.OnPostAsync(CancellationToken.None));
        Assert.Contains(
            "Another price already starts on",
            Assert.Single(schedConflict.ModelState[nameof(ProductDetailsModel.StartsOn)]!.Errors).ErrorMessage);

        ProductDetailsModel schedBad = CreateModel(_ => new HttpResponseMessage(HttpStatusCode.BadRequest));
        schedBad.ReplacesPrice = 10m;
        schedBad.BasePrice = 12m;
        schedBad.StartsOn = startDay;
        Assert.IsType<PageResult>(await schedBad.OnPostAsync(CancellationToken.None));
        Assert.Contains(
            "Choose a day after today",
            Assert.Single(schedBad.ModelState[nameof(ProductDetailsModel.StartsOn)]!.Errors).ErrorMessage);
    }

    private static ProductDetailsModel CreateModel(Func<HttpRequestMessage, HttpResponseMessage> onWrite)
    {
        var handler = new StubHandler(request =>
            request.Method == HttpMethod.Get ? JsonResponse(Details) : onWrite(request));
        var http = new HttpClient(handler) { BaseAddress = new Uri("https://sales.test") };
        var catalog = new HeadOfficeCatalogClient(http, NullLogger<HeadOfficeCatalogClient>.Instance);
        var ranges = new HeadOfficeRangeClient(http, NullLogger<HeadOfficeRangeClient>.Instance);
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Method = HttpMethods.Post;
        return new ProductDetailsModel(catalog, ranges)
        {
            ProductId = ProductId,
            PageContext = new PageContext
            {
                HttpContext = httpContext,
                ActionDescriptor = new CompiledPageActionDescriptor
                {
                    ViewEnginePath = "/Pages/Staff/HeadOffice/ProductDetails"
                }
            }
        };
    }

    private static HttpResponseMessage JsonResponse<T>(T value) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json")
        };

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(send(request));
    }
}
