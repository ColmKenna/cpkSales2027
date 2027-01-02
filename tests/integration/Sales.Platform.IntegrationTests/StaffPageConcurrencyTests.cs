using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Directory;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

/// <summary>
///     Verifies that staff and buyer pages dispatch independent Sales.Api reads concurrently via
///     Task.WhenAll (using a rendezvous barrier that times out if calls are awaited sequentially) and preserve
///     exact error precedence, redirects, and gating rules.
/// </summary>
public sealed class StaffPageConcurrencyTests(StaffSite site, ITestOutputHelper output) : IClassFixture<StaffSite>
{
    private static readonly TimeSpan BarrierTimeout = TimeSpan.FromSeconds(3);

    [Fact]
    public async Task Should_ReadEachResourceOnce_When_TheOrderingApiIsSlow()
    {
        using HttpClient buyer = site.Browser();
        var (rep, master, branch, _) = await AddChainAsync(buyer);
        using HttpClient staff = site.Browser(rep);
        string branches = $"/customer/branches?chainId={master}";
        string multi = $"/rep/locations/{master}/multi-branch-order";
        await ChooseBranchAsync(buyer, branches, branch);
        await ChooseBranchAsync(staff, multi, branch);

        await MeasureAsync(buyer, $"/customer/order?locationId={master}", 2);
        await MeasureAsync(buyer, $"/customer/orders?locationId={master}", 2);
        await MeasureAsync(buyer, $"{branches}&step=products", 2);
        await MeasureAsync(staff, $"{multi}?step=products", 4);

        async Task MeasureAsync(HttpClient browser, string page, int expected)
        {
            // Warm up the handler and the underlying queries. The barriers check concurrency independently of timing.
            await ReadAsync(browser, page);
            int calls = 0;
            using var delay = Intercept(async (_, token, next) =>
            {
                Interlocked.Increment(ref calls);
                await Task.Delay(TimeSpan.FromMilliseconds(100), token);
                return await next();
            });
            var watch = Stopwatch.StartNew();
            await ReadAsync(browser, page);
            output.WriteLine($"{page} took {watch.ElapsedMilliseconds} ms for {calls} reads with 100 ms delay per read");
            Assert.Equal(expected, calls);
        }
    }

    [Fact]
    public async Task Should_LoadBuyerAccountWithOrderOrHistory()
    {
        using HttpClient buyer = site.Browser();
        var (_, master, _, _) = await AddChainAsync(buyer);
        const string account = "/api/v1/customer/account";
        Assert.Contains("Your order is empty", await ReadTogetherAsync(buyer, $"/customer/order?locationId={master}",
            account, $"/api/v1/customer/locations/{master}/order"));
        Assert.Contains("There are no orders yet.", await ReadTogetherAsync(buyer, $"/customer/orders?locationId={master}",
            account, $"/api/v1/customer/orders?locationId={master}"));
    }

    [Fact]
    public async Task Should_LoadBuyerBranchOrderWithOnlyTheRequestedStep()
    {
        using HttpClient buyer = site.Browser();
        var (_, master, branch, product) = await AddChainAsync(buyer);
        string page = $"/customer/branches?chainId={master}";
        string chain = $"/api/v1/customer/chains/{master}";
        string order = $"{chain}/order";
        await ChooseBranchAsync(buyer, page, branch);

        string list = await ReadTogetherAsync(buyer, $"{page}&step=products&search=Chain&rangeId=0",
            order, $"{chain}/products?search=Chain&rangeId=0");
        Assert.Contains($"data-product=\"{product}\"", list);
        string detail = await ReadTogetherAsync(buyer, $"{page}&step=products&productId={product}",
            order, $"{chain}/products/{product}");
        Assert.Contains("Quantity for every branch", detail);
        await AssertStatusAsync(HttpStatusCode.OK, PostAsync(buyer, $"{page}&handler=Row", detail,
            ("ProductId", $"{product}"), ("AllQuantity", "2"), ("OrderUnit", "Each")));

        string review = await ReadTogetherAsync(buyer, $"{page}&step=review&productId={product}", order, $"{order}/review");
        var fields = Regex.Matches(review, @"name=""(orderId|seen)"" value=""([^""]+)""")
            .ToDictionary(match => match.Groups[1].Value, match => match.Groups[2].Value);
        string confirmation = await RedirectAsync(PostAsync(buyer, $"{page}&step=review&handler=Place", review,
            ("orderId", fields["orderId"]), ("seen", fields["seen"])));
        Assert.Contains("your order is placed", await ReadTogetherAsync(buyer, confirmation,
            order, $"{order}/{fields["orderId"]}/placement"));
    }

    [Fact]
    public async Task Should_KeepBuyerValidationAndSignInAheadOfSpeculativeReads()
    {
        using HttpClient buyer = site.Browser();
        using (Intercept((_, _, _) => throw new InvalidOperationException("Invalid input should stop before Sales.Api.")))
        {
            await AssertStatusAsync(HttpStatusCode.BadRequest, buyer.GetAsync("/customer/orders?after=invalid"));
            await AssertStatusAsync(HttpStatusCode.BadRequest, buyer.GetAsync($"/customer/branches?search={new string('x', 121)}"));
        }

        // The signed-out account or chain takes priority even when the unused response cannot be deserialized.
        using (Intercept((request, _, next) => request.RequestUri!.AbsolutePath is
            "/api/v1/customer/account" or "/api/v1/customer/chains/1/order" ? next() : UnreadableReply()))
        {
            Assert.Equal("/customer/sign-in", await RedirectAsync(buyer.GetAsync("/customer/order?locationId=1")));
            Assert.Equal("/customer/sign-in", await RedirectAsync(buyer.GetAsync("/customer/orders")));
            Assert.Equal("/customer/sign-in", await RedirectAsync(buyer.GetAsync("/customer/branches?chainId=1&step=review")));
        }

        var (_, master, _, _) = await AddChainAsync(buyer);
        using (Intercept((request, _, next) => request.RequestUri!.AbsolutePath.EndsWith("/account", StringComparison.Ordinal)
            ? next() : Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized))))
        {
            Assert.Equal("/customer/sign-in", await RedirectAsync(buyer.GetAsync("/customer/orders")));
            await AssertStatusAsync(HttpStatusCode.NotFound, buyer.GetAsync($"/customer/order?locationId={master}"));
        }
        await AssertStatusAsync(HttpStatusCode.NotFound, buyer.GetAsync("/customer/orders?locationId=-1"));
    }

    [Fact]
    public async Task Should_DiscardUnusedBuyerReadsAndFallBackOnlyForAMissingProduct()
    {
        using HttpClient buyer = site.Browser();
        var (_, master, branch, _) = await AddChainAsync(buyer);
        string page = $"/customer/branches?chainId={master}";
        using (Intercept((request, _, next) => request.Method == HttpMethod.Post ||
            request.RequestUri!.AbsolutePath.EndsWith("/order", StringComparison.Ordinal) ? next() : UnreadableReply()))
        {
            Assert.Contains("name=\"BranchIds\"", await ReadAsync(buyer, $"{page}&step=products"));
            await ChooseBranchAsync(buyer, page, branch);
            Assert.Contains("There are no products on this order yet.", await ReadAsync(buyer, $"{page}&step=review"));
        }

        Guid missing = Guid.NewGuid();
        string chain = $"/api/v1/customer/chains/{master}";
        ConcurrentQueue<string> paths = new();
        using BarrierScope barrier = ArmBarrier(2,
            predicate: request => request.RequestUri!.AbsolutePath != $"{chain}/products",
            onRequest: request => paths.Enqueue(request.RequestUri!.AbsolutePath));
        string html = await ReadAsync(buyer, $"{page}&productId={missing}");
        Assert.True(barrier.AllArrived, barrier.FailureMessage);
        Assert.Contains("Products for 1 branch", html);
        Assert.Equal(3, paths.Count);
        Assert.Equal($"{chain}/products", paths.Last());
    }

    private static Task<HttpResponseMessage> UnreadableReply() =>
        Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("invalid JSON") });

    private async Task<string> ReadTogetherAsync(HttpClient browser, string page, params string[] expected)
    {
        ConcurrentQueue<string> paths = new();
        using BarrierScope barrier = ArmBarrier(expected.Length, onRequest: request => paths.Enqueue(request.RequestUri!.PathAndQuery));
        string html = await ReadAsync(browser, page);
        Assert.True(barrier.AllArrived, barrier.FailureMessage);
        Assert.Equal(expected.Order(), paths.Order());
        return html;
    }

    [Fact]
    public async Task Should_LoadRepMultiBranchOrderWithCatalogueOrProductDetail()
    {
        var (rep, master, branch, product) = await AddChainAsync();
        using HttpClient browser = site.Browser(rep);
        string page = $"/rep/locations/{master}/multi-branch-order";
        string order = $"/api/v1/staff{page}";
        const string products = "/api/v1/staff/rep/products";
        await ChooseBranchAsync(browser, page, branch);

        string html = await ReadTogetherAsync(browser, $"{page}?step=products&search=Chain",
            order, $"{products}/categories", $"{products}/ranges",
            $"{products}?locationId={master}&search=Chain&excludeUnavailable=false&separateAgreed=true&excludeOutside=false");
        Assert.Contains($"data-product=\"{product}\"", html);
        string detail = await ReadTogetherAsync(browser, $"{page}?productId={product}",
            order, $"{products}/named?id={product}&locationId={master}");
        Assert.Contains("Quantity for every branch", detail);

        // Neither the branch picker nor the review needs to resolve a product left in the URL.
        await ReadTogetherAsync(browser, $"{page}?step=branches&productId={product}", order);
        await ReadTogetherAsync(browser, $"{page}?step=review&productId={product}", order);
    }

    [Fact]
    public async Task Should_LoadRepMultiBranchCatalogueTogether_When_TheProductIsMissing()
    {
        var (rep, master, branch, _) = await AddChainAsync();
        using HttpClient browser = site.Browser(rep);
        string page = $"/rep/locations/{master}/multi-branch-order";
        await ChooseBranchAsync(browser, page, branch);
        const string products = "/api/v1/staff/rep/products";
        ConcurrentQueue<string> paths = new();
        using BarrierScope barrier = ArmBarrier(3,
            predicate: request => request.RequestUri!.AbsolutePath is products or products + "/ranges" or products + "/categories",
            onRequest: request => paths.Enqueue(request.RequestUri!.AbsolutePath));
        string html = await ReadAsync(browser, $"{page}?step=products&productId={Guid.NewGuid()}");
        Assert.True(barrier.AllArrived, barrier.FailureMessage);
        Assert.Contains("Products for 1 branch", html);
        Assert.Equal(5, paths.Count);
        Assert.Contains($"{products}/named", paths.Take(2));
        Assert.Contains($"/api/v1/staff{page}", paths.Take(2));
    }

    [Theory]
    [InlineData(HttpStatusCode.Conflict)]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.OK)]
    public async Task Should_CheckRepMultiBranchOrderBeforeCatalogueFailures(HttpStatusCode status)
    {
        var (rep, master, branch, _) = await AddChainAsync();
        using HttpClient browser = site.Browser(rep);
        string page = $"/rep/locations/{master}/multi-branch-order";
        using BarrierScope barrier = ArmBarrier(4, reply: request =>
        {
            if (request.RequestUri!.AbsolutePath != $"/api/v1/staff{page}")
                return new HttpResponseMessage(HttpStatusCode.UnprocessableEntity);
            // The real order has no chosen branches. It alone confirms staff access.
            return status == HttpStatusCode.OK ? null : new HttpResponseMessage(status);
        });
        using HttpResponseMessage response = await browser.GetAsync($"{page}?step=products");
        Assert.True(barrier.AllArrived, barrier.FailureMessage);
        if (status == HttpStatusCode.Conflict)
        {
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            Assert.Equal($"/rep/locations/{master}", response.Headers.Location?.OriginalString);
        }
        else
        {
            Assert.Equal(status, response.StatusCode);
            if (status == HttpStatusCode.OK)
                Assert.Contains($"name=\"BranchIds\" value=\"{branch}\" checked", await response.Content.ReadAsStringAsync());
        }
    }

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
    public async Task Should_LoadLocationDetailsTogether_AndReportTheFirstFailure()
    {
        var (_, master, _, _) = await AddChainAsync();
        int customer = await site.WithDbAsync(db =>
            db.Locations.Where(location => location.Id == master).Select(location => location.CustomerId).SingleAsync());
        using HttpClient browser = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        string page = $"/head-office/customers/{customer}/locations/{master}";
        string api = $"/api/v1/staff/head-office/customers/{customer}/locations/{master}";

        await ReadTogetherAsync(browser, page, api, $"{api}/overview", $"{api}/closure", $"{api}/permanent-closure");

        // The location comes first, whatever else is wrong.
        using (Intercept((request, _, _) => request.RequestUri!.AbsolutePath == api
            ? Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)) : UnreadableReply()))
            await AssertStatusAsync(HttpStatusCode.NotFound, browser.GetAsync(page));
    }

    [Fact]
    public async Task Should_ReadTheProductsOfAnOfferAtOnce_InTheOrderTheyWereChosen()
    {
        Guid[] products = await site.WithDbAsync(async db =>
        {
            var catalog = new CatalogStore(db, TimeProvider.System);
            List<Guid> added = [];
            foreach (string name in new[] { "Zinc", "Aloe", "Mint" })
                added.Add((await catalog.TryAddAsync($"OFF-{Guid.NewGuid():N}"[..12], $"{name} offer", 5m)).Item!.Id);
            return added.ToArray();
        });
        StaffSite.Account office = site.CreateAccount([StaffRoles.HeadOffice]);
        using HttpClient browser = site.Browser(office);
        const string mix = "/head-office/promotions/new-mix-and-match?Products=";
        const string summaries = "/api/v1/staff/head-office/products/summaries";
        ConcurrentQueue<string> reads = new();
        using (Intercept((request, _, next) =>
        {
            reads.Enqueue(request.RequestUri!.AbsolutePath);
            return next();
        }))
        {
            string page = await ReadAsync(browser, $"{mix}{string.Join(',', products)}");
            Assert.Equal([summaries], reads.Where(path => path.Contains("/products", StringComparison.Ordinal)));
            int[] places = [.. new[] { "Zinc offer", "Aloe offer", "Mint offer" }
                .Select(name => page.IndexOf(name, StringComparison.Ordinal))];
            Assert.DoesNotContain(-1, places);
            Assert.Equal(places.Order(), places);
        }

        await AssertStatusAsync(HttpStatusCode.NotFound, browser.GetAsync($"{mix}{products[0]},{Guid.NewGuid()}"));
        using HttpClient api = site.Api(office);
        await AssertStatusAsync(HttpStatusCode.BadRequest, api.GetAsync(summaries));
        await AssertStatusAsync(HttpStatusCode.BadRequest, api.GetAsync(
            $"{summaries}?{string.Join('&', Enumerable.Range(0, 21).Select(_ => $"productId={Guid.NewGuid()}"))}"));
        using HttpClient rep = site.Api(site.CreateAccount([StaffRoles.Rep]));
        await AssertStatusAsync(HttpStatusCode.Forbidden, rep.GetAsync($"{summaries}?productId={products[0]}"));
    }

    [Fact]
    public async Task Should_ReadOnlySummaries_When_APageOnlyNamesItsProducts()
    {
        string key = $"{Guid.NewGuid():N}"[..8];
        Guid[] products = await site.AddProductsAsync($"Buy {key}", $"Get {key}");
        using HttpClient browser = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        int range = await site.WithDbAsync(async db =>
            (await new ProductRangeStore(db).CreateAsync($"Summer {key}", products.ToHashSet())).Range!.Id);
        string rangePage = $"/head-office/ranges/{range}", form = await ReadAsync(browser, rangePage);
        ConcurrentQueue<string> reads = new();
        using (Intercept((request, _, next) =>
        {
            if (request.Method == HttpMethod.Get)
                reads.Enqueue(request.RequestUri!.AbsolutePath);
            return next();
        }))
        {
            const string summaries = "/api/v1/staff/head-office/products/summaries";
            string promotion = $"/head-office/promotions/new?BuyProductId={products[0]}&GetProductId={products[1]}";
            string offer = await ReadAsync(browser, promotion);
            Assert.Contains($"Buy {key}", offer);
            Assert.Contains($"Get {key}", offer);
            Assert.Equal([summaries], reads.Where(path => path.Contains("/products", StringComparison.Ordinal)));

            reads.Clear();
            Assert.Equal(rangePage, await RedirectAsync(PostAsync(
                browser, $"{rangePage}/products/{products[0]}/remove", form, ("confirmed", "true"))));
            Assert.Equal([summaries], reads);
        }

        Assert.Contains($"Removed from Summer {key}. Buy {key} is now Unavailable.", await ReadAsync(browser, rangePage));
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

    private async Task<(StaffSite.Account Rep, int Master, int Branch, Guid Product)> AddChainAsync(HttpClient? buyer = null)
    {
        var (rep, master) = await site.AddRepAsync();
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        Location head = await db.Locations.AsNoTracking().SingleAsync(l => l.Id == master);
        Location branch = db.Locations.Add(new Location
        {
            CustomerId = head.CustomerId, TownId = head.TownId, MasterLocationId = master,
            Name = "Bray shop", NormalizedName = "BRAY SHOP"
        }).Entity;
        await db.SaveChangesAsync();
        if (buyer is not null)
            await buyer.InviteBuyerAsync(db, master);
        Guid product = Assert.Single(await site.AddProductsAsync($"Chain-{Guid.NewGuid():N}"));
        return (rep, master, branch.Id, product);
    }

    private static async Task ChooseBranchAsync(HttpClient browser, string page, int branch)
    {
        string separator = page.Contains('?') ? "&" : "?";
        string form = await ReadAsync(browser, $"{page}{separator}step=branches");
        await AssertStatusAsync(HttpStatusCode.Redirect,
            PostAsync(browser, $"{page}{separator}handler=Branches", form, ("BranchIds", $"{branch}")));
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
        Action<HttpRequestMessage>? onRequest = null,
        Func<HttpRequestMessage, HttpResponseMessage?>? reply = null) =>
        new(site, expectedCount, predicate, onRequest, reply);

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
        private volatile bool _timedOut;

        public BarrierScope(
            StaffSite site,
            int expectedCount,
            Func<HttpRequestMessage, bool>? predicate,
            Action<HttpRequestMessage>? onRequest,
            Func<HttpRequestMessage, HttpResponseMessage?>? reply)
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
                        // Release the waiters, but a later sequential call cannot make the barrier pass.
                        _timedOut = true;
                        _allArrived.TrySetResult();
                    }
                }

                return reply?.Invoke(request) ?? await next();
            };
        }

        public bool AllArrived => _allArrived.Task.IsCompletedSuccessfully && !_timedOut;

        public string FailureMessage =>
            $"Expected {_expectedCount} concurrent Sales.Api requests within {BarrierTimeout.TotalSeconds:0.#}s. " +
            $"Requests including late arrivals: [{string.Join(", ", _arrivedPaths)}]";

        public void Dispose() => _site.ApiInterceptor = null;
    }
}
