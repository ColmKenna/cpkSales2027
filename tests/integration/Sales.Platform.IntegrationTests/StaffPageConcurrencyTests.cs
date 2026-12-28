using System.Collections.Concurrent;
using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

/// <summary>
///     Verifies that multi-call staff pages dispatch independent Sales.Api reads concurrently via
///     Task.WhenAll (using a rendezvous barrier that times out if calls are awaited sequentially) and preserve
///     exact error precedence, redirects, and gating rules.
/// </summary>
public sealed class StaffPageConcurrencyTests(StaffSite site) : IClassFixture<StaffSite>
{
    private static readonly TimeSpan BarrierTimeout = TimeSpan.FromSeconds(3);

    [Fact]
    public async Task Should_LoadRepHomeAndRequestsTogether()
    {
        var (rep, _) = await site.AddRepAsync();
        using HttpClient browser = site.Browser(rep);
        using BarrierScope barrier = ArmBarrier(expectedCount: 2);
        await ReadAsync(browser, "/rep/home");
        Assert.True(barrier.AllArrived, barrier.FailureMessage);
    }

    [Fact]
    public async Task Should_LoadTeamVisitsCoversAndConflictsTogether()
    {
        using HttpClient browser = site.Browser(site.CreateAccount([StaffRoles.Manager]));
        using BarrierScope barrier = ArmBarrier(expectedCount: 3);
        await ReadAsync(browser, "/manager/visits");
        Assert.True(barrier.AllArrived, barrier.FailureMessage);
    }

    [Fact]
    public async Task Should_LoadArchiveCategoryInOneParallelWave_When_DestinationAndSearchAreGiven()
    {
        int source = await AddCategoryAsync($"ArchiveSrc-{Guid.NewGuid():N}");
        await AddProductInCategoryAsync(source, $"ARCH-{Guid.NewGuid():N}"[..12]);
        int destination = await AddCategoryAsync($"ArchiveDest-{Guid.NewGuid():N}");
        using HttpClient browser = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));

        using BarrierScope barrier = ArmBarrier(expectedCount: 3);
        string html = await ReadAsync(
            browser, $"/head-office/categories/{source}/archive?destinationId={destination}&search=ArchiveDest");

        Assert.True(barrier.AllArrived, barrier.FailureMessage);
        Assert.Contains("ArchiveSrc-", html);
        Assert.Contains("ArchiveDest-", html);
    }

    [Fact]
    public async Task Should_LoadMoveProductsInOneParallelWave_When_DestinationAndSearchAreGiven()
    {
        int source = await AddCategoryAsync($"MoveProdSrc-{Guid.NewGuid():N}");
        int destination = await AddCategoryAsync($"MoveProdDest-{Guid.NewGuid():N}");
        using HttpClient browser = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));

        using BarrierScope barrier = ArmBarrier(expectedCount: 3);
        string html = await ReadAsync(
            browser, $"/head-office/categories/{source}/products/move?destinationId={destination}&search=MoveProdDest");

        Assert.True(barrier.AllArrived, barrier.FailureMessage);
        Assert.Contains("MoveProdSrc-", html);
        Assert.Contains("MoveProdDest-", html);
    }

    [Fact]
    public async Task Should_LoadCategoriesInOneParallelWave_When_SearchIsGiven()
    {
        int category = await AddCategoryAsync($"BrowseCat-{Guid.NewGuid():N}");
        using HttpClient browser = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));

        using BarrierScope barrier = ArmBarrier(expectedCount: 2);
        string html = await ReadAsync(browser, $"/head-office/categories/{category}?search=BrowseCat");

        Assert.True(barrier.AllArrived, barrier.FailureMessage);
        Assert.Contains("BrowseCat-", html);
    }

    [Fact]
    public async Task Should_LoadMoveCategoryInOneParallelWave_When_SearchIsGiven()
    {
        int category = await AddCategoryAsync($"MoveCat-{Guid.NewGuid():N}");
        using HttpClient browser = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));

        using BarrierScope barrier = ArmBarrier(expectedCount: 2);
        string html = await ReadAsync(browser, $"/head-office/categories/{category}/move?search=MoveCat");

        Assert.True(barrier.AllArrived, barrier.FailureMessage);
        Assert.Contains("MoveCat-", html);
    }

    [Fact]
    public async Task Should_LoadCustomerDetailsInOneParallelWave_When_TownSearchIsGiven()
    {
        (int customerId, string townPrefix) = await AddCustomerAndTownAsync();
        using HttpClient browser = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));

        using BarrierScope barrier = ArmBarrier(expectedCount: 2);
        string html = await ReadAsync(browser, $"/head-office/customers/{customerId}?town={townPrefix}");

        Assert.True(barrier.AllArrived, barrier.FailureMessage);
        Assert.Contains(townPrefix, html);
    }

    [Fact]
    public async Task Should_LoadOrderEntryPadTabInOneParallelWave()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        await site.AddProductsAsync($"PadItem-{Guid.NewGuid():N}");
        using HttpClient browser = site.Browser(rep);

        // PadTab dispatches GetDraftOrderAsync, GetRepCategoriesAsync, GetRepRangesAsync, and FindRepProductsAsync together.
        using BarrierScope barrier = ArmBarrier(expectedCount: 4);
        string html = await ReadAsync(browser, $"/rep/locations/{location}/orders?search=PadItem");

        Assert.True(barrier.AllArrived, barrier.FailureMessage);
        Assert.Contains("PadItem-", html);
    }

    [Fact]
    public async Task Should_LoadRecordCallPostPickProductsInTwoWaves_WithAllSixWave1CallsConcurrent()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        string tag = Guid.NewGuid().ToString("N")[..8];
        Guid[] products = await site.AddProductsAsync($"StockProd-{tag}", $"LinkedProd-{tag}", $"NoteMatch-{tag}");
        using HttpClient browser = site.Browser(rep);
        string page = $"/rep/locations/{location}/calls/new";
        string form = await ReadAsync(browser, page);

        // Wave 1 on PickProducts POST:
        //   1. GetRepLocationAsync
        //   2. GetRepProductsAsync (Stock ProductIds)
        //   3. GetRepProductsAsync (CompetitorNote linkedIds via Except(ProductIds))
        //   4. GetRepCategoriesAsync
        //   5. FindRepProductsAsync (ProductSearch)
        //   6. FindRepProductsAsync (NoteProductSearch)
        // Wave 2 (after Hub.IsAssigned):
        //   7. GetSuggestedStockAsync
        ConcurrentQueue<string> paths = new();
        using BarrierScope barrier = ArmBarrier(
            expectedCount: 6,
            predicate: req => !req.RequestUri!.AbsolutePath.EndsWith("/suggested-stock", StringComparison.Ordinal),
            onRequest: req => paths.Enqueue(req.RequestUri!.AbsolutePath));

        string html = await PostPageAsync(
            browser,
            $"{page}?handler=PickProducts&note=0",
            form,
            ("SubmissionId", Guid.NewGuid().ToString()),
            ("Channel", "InPerson"),
            ("Stock[0].ProductId", products[0].ToString()),
            ("Stock[0].Count", "4"),
            ("CompetitorNotes[0].Link", "Products"),
            ("CompetitorNotes[0].ProductIds[0]", products[1].ToString()),
            ("ProductSearch", $"StockProd-{tag}"),
            ("NoteProductSearch", $"NoteMatch-{tag}"));

        Assert.True(barrier.AllArrived, barrier.FailureMessage);
        Assert.Contains($"StockProd-{tag}", html);
        Assert.Contains($"LinkedProd-{tag}", html);
        Assert.Contains($"NoteMatch-{tag}", html);
        Assert.Contains(paths, p => p.EndsWith("/suggested-stock", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Should_PreserveRecordCallGetSuggestedStockAndUnassignedGating()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        Guid[] products = await site.AddProductsAsync($"SuggestItem-{Guid.NewGuid():N}");
        using HttpClient browser = site.Browser(rep);
        string page = $"/rep/locations/{location}/calls/new";

        // Record an in-person call with a stock line so future GET requests receive suggested stock.
        string initial = await ReadAsync(browser, page);
        using (HttpResponseMessage saved = await PostAsync(
            browser,
            page,
            initial,
            ("SubmissionId", Guid.NewGuid().ToString()),
            ("Channel", "InPerson"),
            ("Stock[0].ProductId", products[0].ToString()),
            ("Stock[0].Count", "5"),
            ("confirmed", "true")))
        {
            Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        }

        // On GET, Wave 1 runs GetRepLocationAsync and GetRepCategoriesAsync concurrently;
        // Wave 2 runs GetSuggestedStockAsync; Wave 3 runs GetRepProductsAsync and populates Stock.
        using (BarrierScope barrier = ArmBarrier(
            expectedCount: 2,
            predicate: req => req.RequestUri!.AbsolutePath.EndsWith($"/locations/{location}", StringComparison.Ordinal) ||
                              req.RequestUri.AbsolutePath.EndsWith("/products/categories", StringComparison.Ordinal)))
        {
            string getHtml = await ReadAsync(browser, page);
            Assert.True(barrier.AllArrived, barrier.FailureMessage);
            Assert.Contains(products[0].ToString(), getHtml);
        }

        // Reassign location to another rep so Hub.IsAssigned is false for the original rep.
        StaffSite.Account otherRep = site.CreateAccount(["Field Salesperson"]);
        await site.AssignAsync(location, otherRep.Subject);

        ConcurrentQueue<string> unassignedPaths = new();
        using (Intercept(async (req, ct, next) =>
        {
            unassignedPaths.Enqueue(req.RequestUri!.AbsolutePath);
            return await next();
        }))
        {
            using HttpResponseMessage redirected = await browser.GetAsync(page);
            Assert.Equal(HttpStatusCode.Redirect, redirected.StatusCode);
            Assert.Equal($"/rep/locations/{location}", redirected.Headers.Location?.OriginalString);
        }

        Assert.DoesNotContain(unassignedPaths, p => p.EndsWith("/suggested-stock", StringComparison.Ordinal));
        Assert.DoesNotContain(unassignedPaths, p => p.EndsWith("/follow-up", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Should_PreserveErrorPrecedence_When_MultipleParallelCallsFail()
    {
        int source = await AddCategoryAsync($"ErrSrc-{Guid.NewGuid():N}");
        int destination = await AddCategoryAsync($"ErrDest-{Guid.NewGuid():N}");
        using HttpClient hoBrowser = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));

        // ArchiveCategory: PreviewCategoryArchive (404) takes precedence over GetCategory (422 -> 503).
        using (Intercept((req, _, next) =>
        {
            string path = req.RequestUri!.AbsolutePath;
            if (path.EndsWith("/archive", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            if (path.EndsWith($"/categories/{source}", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.UnprocessableEntity));
            return next();
        }))
        {
            using HttpResponseMessage response = await hoBrowser.GetAsync(
                $"/head-office/categories/{source}/archive?destinationId={destination}&search=Err");
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }

        // MoveProducts: GetCategoryProducts (404) takes precedence over destination GetCategory (422 -> 503).
        using (Intercept((req, _, next) =>
        {
            string path = req.RequestUri!.AbsolutePath;
            if (path.EndsWith("/products", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            if (path.EndsWith($"/categories/{destination}", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.UnprocessableEntity));
            return next();
        }))
        {
            using HttpResponseMessage response = await hoBrowser.GetAsync(
                $"/head-office/categories/{source}/products/move?destinationId={destination}&search=Err");
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }
    }

    [Fact]
    public async Task Should_PreserveOrderEntryConflictRedirectsAndReadOnlyMode_When_ParallelPadCallsFail()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        using HttpClient browser = site.Browser(rep);

        // 409 Conflict with OrderId -> redirects to ./SavedOrder even if categories/ranges/products fail.
        using (Intercept((req, _, next) =>
        {
            string path = req.RequestUri!.AbsolutePath;
            if (path.EndsWith("/orders/999", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Conflict));
            if (path.EndsWith("/products/categories", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.UnprocessableEntity));
            return next();
        }))
        {
            using HttpResponseMessage response = await browser.GetAsync($"/rep/locations/{location}/orders/999");
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            Assert.Equal($"/rep/locations/{location}/orders/999/details", response.Headers.Location?.OriginalString);
        }

        // 409 Conflict without OrderId -> redirects to ./LocationHub even if categories fail.
        using (Intercept((req, _, next) =>
        {
            string path = req.RequestUri!.AbsolutePath;
            if (path.EndsWith($"/locations/{location}/orders", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Conflict));
            if (path.EndsWith("/products/categories", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.UnprocessableEntity));
            return next();
        }))
        {
            using HttpResponseMessage response = await browser.GetAsync($"/rep/locations/{location}/orders");
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            Assert.Equal($"/rep/locations/{location}", response.Headers.Location?.OriginalString);
        }

        // Order.CanEdit == false (reassigned location with existing draft) -> returns 200 with Confirm = true even if pad calls fail.
        Guid[] products = await site.AddProductsAsync($"ReadOnlyItem-{Guid.NewGuid():N}");
        int draftId = await StartDraftOrderAsync(rep, location, products[0]);
        StaffSite.Account otherRep = site.CreateAccount(["Field Salesperson"]);
        await site.AssignAsync(location, otherRep.Subject);

        using (Intercept((req, _, next) =>
        {
            string path = req.RequestUri!.AbsolutePath;
            if (path.EndsWith("/products/categories", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.UnprocessableEntity));
            return next();
        }))
        {
            string html = await ReadAsync(browser, $"/rep/locations/{location}/orders/{draftId}");
            Assert.Contains($"Delete Order {draftId}?", html);
            Assert.Contains("Keep Order", html);
        }
    }

    [Fact]
    public async Task Should_PreserveRecordCallHubErrorPrecedence_AndSkipWave2()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        using HttpClient browser = site.Browser(rep);
        ConcurrentQueue<string> paths = new();

        using (Intercept((req, _, next) =>
        {
            string path = req.RequestUri!.AbsolutePath;
            paths.Enqueue(path);
            if (path.EndsWith($"/locations/{location}", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            if (path.EndsWith("/products/categories", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.UnprocessableEntity));
            return next();
        }))
        {
            using HttpResponseMessage response = await browser.GetAsync($"/rep/locations/{location}/calls/new");
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }

        Assert.DoesNotContain(paths, p => p.EndsWith("/suggested-stock", StringComparison.Ordinal));
        Assert.DoesNotContain(paths, p => p.EndsWith("/follow-up", StringComparison.Ordinal));
    }

    private async Task<int> AddCategoryAsync(string name)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        var store = new CategoryStore(scope.ServiceProvider.GetRequiredService<OrderingDbContext>());
        return (await store.AddAsync(name, parentId: null)).Category!.Id;
    }

    private async Task AddProductInCategoryAsync(int categoryId, string sku)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        CatalogStore catalog = scope.ServiceProvider.GetRequiredService<CatalogStore>();
        await catalog.TryAddAsync(sku, $"Product {sku}", 1m, categoryId: categoryId);
    }

    private async Task<int> StartDraftOrderAsync(StaffSite.Account rep, int locationId, Guid productId)
    {
        using HttpClient api = site.Api(rep);
        using HttpResponseMessage created = await api.PostAsJsonAsync(
            $"/api/v1/staff/rep/locations/{locationId}/orders",
            new { submissionId = Guid.NewGuid(), productId, quantity = 1m, unit = "Each" });
        created.EnsureSuccessStatusCode();
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        return db.LocationOrders.Single(order => order.LocationId == locationId).Id;
    }

    private async Task<(int CustomerId, string TownPrefix)> AddCustomerAndTownAsync()
    {
        string unique = Guid.NewGuid().ToString("N")[..8];
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        var geography = new GeographyStore(db);
        int region = (await geography.AddAsync($"Reg-{unique}", null, null)).Place!.Id;
        int county = (await geography.AddAsync($"Cty-{unique}", region, null)).Place!.Id;
        string townName = $"Town{unique}";
        await geography.AddAsync(townName, region, county);
        var customers = new CustomerStore(db);
        int customer = (await customers.AddAsync($"Cust-{unique}"))!.Id;
        return (customer, townName);
    }

    private IDisposable Intercept(
        Func<HttpRequestMessage, CancellationToken, Func<Task<HttpResponseMessage>>, Task<HttpResponseMessage>> interceptor)
    {
        site.ApiInterceptor = interceptor;
        return new ActionDisposable(() => site.ApiInterceptor = null);
    }

    private BarrierScope ArmBarrier(
        int expectedCount,
        Func<HttpRequestMessage, bool>? predicate = null,
        Action<HttpRequestMessage>? onRequest = null)
    {
        var scope = new BarrierScope(site, expectedCount, predicate, onRequest);
        return scope;
    }

    private sealed class ActionDisposable(Action dispose) : IDisposable
    {
        public void Dispose() => dispose();
    }

    private sealed class BarrierScope : IDisposable
    {
        private readonly StaffSite _site;
        private readonly int _expectedCount;
        private readonly TaskCompletionSource _allArrived = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly ConcurrentQueue<string> _arrivedPaths = new();
        private int _arrived;

        public BarrierScope(
            StaffSite site,
            int expectedCount,
            Func<HttpRequestMessage, bool>? predicate,
            Action<HttpRequestMessage>? onRequest)
        {
            _site = site;
            _expectedCount = expectedCount;
            _site.ApiInterceptor = async (request, cancellationToken, next) =>
            {
                onRequest?.Invoke(request);
                if (predicate is null || predicate(request))
                {
                    _arrivedPaths.Enqueue(request.RequestUri?.PathAndQuery ?? "");
                    if (Interlocked.Increment(ref _arrived) >= _expectedCount)
                        _allArrived.TrySetResult();

                    try
                    {
                        await _allArrived.Task.WaitAsync(BarrierTimeout, cancellationToken);
                    }
                    catch (TimeoutException)
                    {
                        // Let the request complete so the test can report a clear assertion failure.
                    }
                }

                return await next();
            };
        }

        public bool AllArrived => _allArrived.Task.IsCompletedSuccessfully;

        public string FailureMessage =>
            $"Expected {_expectedCount} concurrent Sales.Api requests, but only {Volatile.Read(ref _arrived)} arrived " +
            $"within {BarrierTimeout.TotalSeconds:0.#}s. Arrived: [{string.Join(", ", _arrivedPaths)}]";

        public void Dispose() => _site.ApiInterceptor = null;
    }
}
