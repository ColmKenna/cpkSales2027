using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Logging.Abstractions;
using Sales.Web.Pages.Staff.Rep;
using Sales.Web.Services;

namespace Sales.Api.UnitTests;

public sealed class OrderEntryModelTests
{
    private const int LocationId = 10;
    private const int OrderId = 42;
    private static readonly DateTimeOffset CutOff = new(2026, 12, 30, 17, 0, 0, TimeSpan.Zero);
    private static readonly MeasureDto Each = new("Each", 1m, 1m);
    private static readonly LocationDto Shop = new(LocationId, "Murphy's", new TownDto(1, "Arklow", "Wicklow", "Leinster"));

    [Fact]
    public async Task Should_OpenQuantityReplacementPendingOverrideAndFreePopovers_When_ShowingOrderEntry()
    {
        var originalId = Guid.NewGuid();
        var replacementId = Guid.NewGuid();
        var pendingId = Guid.NewGuid();
        var freeId = Guid.NewGuid();

        var replacement = new RepProductDto(replacementId, "NEW-1", "New Cream", 8m, Each, "Active");
        var original = new RepProductDto(originalId, "OLD-1", "Old Cream", 9m, Each, "Unavailable")
        {
            Replacements = [replacement]
        };
        var pendingProduct = new RepProductDto(pendingId, "PEN-1", "Pending Balm", 5m, Each, "Active");
        var freeProduct = new RepProductDto(freeId, "FRE-1", "Free Gel", 6m, Each, "Discontinuing");

        var draftOrder = new DraftOrderDto(
            OrderId,
            "Draft",
            CanEdit: true,
            Shop,
            [
                new DraftOrderLineDto(originalId, original, 2m, "Each", 9m, null, false),
                new DraftOrderLineDto(pendingId, pendingProduct, 3m, "Each", 5m, null, false)
                {
                    ResolvedPrice = 5m,
                    FloorPrice = 4m,
                    Override = new PriceOverrideDto(4.50m, "Match quote")
                }
            ],
            Low: null,
            CutOff,
            SpecialistBrands: [])
        {
            FreePerMonth = 10,
            FreeRemaining = 5m
        };

        var matches = new RepProductMatchesDto([freeProduct], null);

        // Replacement popover opens with Replacing set.
        OrderEntryModel replaceModel = CreateModel(HttpMethods.Get, draftOrder, matches, _ =>
            new HttpResponseMessage(HttpStatusCode.OK));
        replaceModel.ProductId = replacementId;
        replaceModel.Replaces = originalId;
        Assert.IsType<PageResult>(await replaceModel.OnGetAsync(CancellationToken.None));
        Assert.NotNull(replaceModel.Popover);
        Assert.Equal(replacementId, replaceModel.Popover.Product.Id);
        Assert.Equal(originalId, replaceModel.Popover.Replaces?.Id);

        // Pending order line popover uses fixed unit price and marks IsPendingLine.
        DraftOrderDto pendingOrder = draftOrder with
        {
            State = "Pending",
            Lines =
            [
                new DraftOrderLineDto(pendingId, pendingProduct, 3m, "Each", 3.50m, null, false)
            ]
        };
        OrderEntryModel pendingModel = CreateModel(HttpMethods.Get, pendingOrder, matches, _ =>
            new HttpResponseMessage(HttpStatusCode.OK));
        pendingModel.ProductId = pendingId;
        Assert.IsType<PageResult>(await pendingModel.OnGetAsync(CancellationToken.None));
        Assert.NotNull(pendingModel.Popover);
        Assert.Equal(3.50m, pendingModel.Popover.Product.UnitPrice);
        Assert.True(pendingModel.Popover.IsFixed);

        // Price override popover on Review tab pre-populates existing override.
        OrderEntryModel overrideModel = CreateModel(HttpMethods.Get, draftOrder, matches, _ =>
            new HttpResponseMessage(HttpStatusCode.OK));
        overrideModel.Tab = OrderEntryModel.ReviewTab;
        overrideModel.PriceFor = pendingId;
        Assert.IsType<PageResult>(await overrideModel.OnGetAsync(CancellationToken.None));
        Assert.NotNull(overrideModel.PriceLine);
        Assert.Equal("4.50", overrideModel.OverridePrice);
        Assert.Equal("Match quote", overrideModel.OverrideReason);

        // Free popover opens on a discontinuing product.
        OrderEntryModel freeModel = CreateModel(HttpMethods.Get, draftOrder, matches, _ =>
            new HttpResponseMessage(HttpStatusCode.OK));
        freeModel.FreeFor = freeId;
        Assert.IsType<PageResult>(await freeModel.OnGetAsync(CancellationToken.None));
        Assert.NotNull(freeModel.Free);
        Assert.Equal(freeId, freeModel.Free.Product.Id);
        Assert.Equal(5m, freeModel.Free.Most);
        Assert.Null(freeModel.Free.Quantity);
    }

    [Fact]
    public async Task Should_MapBadRequestPreconditionUnprocessableAndServerErrors_When_SettingOrderLine()
    {
        var activeId = Guid.NewGuid();
        var unavailableId = Guid.NewGuid();
        var activeProduct = new RepProductDto(activeId, "ACT-1", "Active Gel", 10m, Each, "Active");
        var unavailableProduct = new RepProductDto(
            unavailableId, "UNA-1", "Old Gel", 10m, Each, "TemporarilyUnavailable");

        var draftOrder = new DraftOrderDto(
            OrderId,
            "Draft",
            CanEdit: true,
            Shop,
            [new DraftOrderLineDto(unavailableId, unavailableProduct, 2m, "Each", 10m, null, false)],
            Low: null,
            CutOff,
            SpecialistBrands: [])
        {
            FreePerMonth = 10,
            FreeRemaining = 5m
        };
        var matches = new RepProductMatchesDto([activeProduct], null);

        // 500 -> OrderQuantity error containing "Saving did not finish".
        OrderEntryModel serverErr = CreateModel(HttpMethods.Post, draftOrder, matches, _ =>
            new HttpResponseMessage(HttpStatusCode.InternalServerError));
        serverErr.ProductId = activeId;
        serverErr.OrderQuantity = "2";
        Assert.IsType<PageResult>(await serverErr.OnPostSetAsync(CancellationToken.None));
        Assert.Contains("Saving did not finish", serverErr.ModelState[nameof(OrderEntryModel.OrderQuantity)]!.Errors[0].ErrorMessage);

        // 400 on paid line -> max lines message.
        OrderEntryModel badPaid = CreateModel(HttpMethods.Post, draftOrder, matches, _ =>
            new HttpResponseMessage(HttpStatusCode.BadRequest));
        badPaid.ProductId = activeId;
        badPaid.OrderQuantity = "2";
        Assert.IsType<PageResult>(await badPaid.OnPostSetAsync(CancellationToken.None));
        Assert.Contains("An Order can have up to", badPaid.ErrorMessage);

        // 400 on free line (product not discontinuing) -> discontinuing/allowance message.
        OrderEntryModel badFree = CreateModel(HttpMethods.Post, draftOrder, matches, _ =>
            new HttpResponseMessage(HttpStatusCode.BadRequest));
        badFree.FreeFor = activeId;
        badFree.OrderQuantity = "2";
        Assert.IsType<PageResult>(await badFree.OnPostFreeAsync(CancellationToken.None));
        Assert.Contains("not being discontinued any more", badFree.ErrorMessage);

        // 412 paid vs free messages differ.
        OrderEntryModel prePaid = CreateModel(HttpMethods.Post, draftOrder, matches, _ =>
            new HttpResponseMessage(HttpStatusCode.PreconditionFailed));
        prePaid.ProductId = activeId;
        prePaid.OrderQuantity = "2";
        Assert.IsType<PageResult>(await prePaid.OnPostSetAsync(CancellationToken.None));
        Assert.Contains("the price of the product or how it is sold changed", prePaid.ErrorMessage);

        OrderEntryModel preFree = CreateModel(HttpMethods.Post, draftOrder, matches, _ =>
            new HttpResponseMessage(HttpStatusCode.PreconditionFailed));
        preFree.FreeFor = activeId;
        preFree.OrderQuantity = "2";
        Assert.IsType<PageResult>(await preFree.OnPostFreeAsync(CancellationToken.None));
        Assert.Contains("how the product is sold changed", preFree.ErrorMessage);

        // 422 on non-orderable product -> AvailabilityText / UnavailableReason message.
        OrderEntryModel unproc = CreateModel(HttpMethods.Post, draftOrder, matches, _ =>
            new HttpResponseMessage(HttpStatusCode.UnprocessableEntity));
        unproc.ProductId = unavailableId;
        unproc.OrderQuantity = "5";
        Assert.IsType<PageResult>(await unproc.OnPostSetAsync(CancellationToken.None));
        Assert.Contains(unavailableProduct.AvailabilityText, unproc.ErrorMessage);
        Assert.Contains(unavailableProduct.UnavailableReason, unproc.ErrorMessage);
    }

    private static OrderEntryModel CreateModel(
        string method,
        DraftOrderDto order,
        RepProductMatchesDto matches,
        Func<HttpRequestMessage, HttpResponseMessage> onWrite)
    {
        var handler = new StubHandler(request =>
        {
            if (request.Method != HttpMethod.Get)
                return onWrite(request);

            string path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/categories", StringComparison.Ordinal))
                return JsonResponse(Array.Empty<RepCategoryDto>());
            if (path.EndsWith("/ranges", StringComparison.Ordinal))
                return JsonResponse(Array.Empty<RepRangeDto>());
            if (path.EndsWith("/products", StringComparison.Ordinal))
                return JsonResponse(matches);
            return JsonResponse(order);
        });
        var http = new HttpClient(handler) { BaseAddress = new Uri("https://sales.test") };
        var client = new RepClient(http, NullLogger<RepClient>.Instance);
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Method = method;
        var model = new OrderEntryModel(client)
        {
            LocationId = LocationId,
            OrderId = OrderId,
            PageContext = new PageContext
            {
                HttpContext = httpContext,
                ActionDescriptor = new CompiledPageActionDescriptor
                {
                    ViewEnginePath = "/Pages/Staff/Rep/OrderEntry"
                }
            }
        };
        return model;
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
