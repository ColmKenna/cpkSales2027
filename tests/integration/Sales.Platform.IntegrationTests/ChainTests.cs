using System.Net;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed partial class ChainTests(StaffSite site) : IClassFixture<StaffSite>
{
    [GeneratedRegex("data-column-total=\"\\d+\">([^<]*)<")]
    private static partial Regex ColumnTotalPattern();

    [GeneratedRegex("<input data-branch=\"\\d+\"(?: class=\"([^\"]*)\")? value=\"([^\"]*)\"")]
    private static partial Regex BranchCellPattern();

    [GeneratedRegex("name=\"(ReviewedId|ReviewedRevision|BranchIds)\" value=\"(\\d+)\"")]
    private static partial Regex ReviewInputPattern();

    [Fact]
    public async Task Should_ShowBranchesRangesAndProposals_When_ARepOpensTheirMasterLocation()
    {
        (StaffSite.Account colm, int master) = await site.AddRepAsync();
        StaffSite.Account aoife = site.CreateAccount(["Field Salesperson"]);
        string page = $"/rep/locations/{master}";
        using HttpClient browser = site.Browser(colm);

        // Without branches it is a location like any other.
        string before = await ReadAsync(browser, page);
        Assert.DoesNotContain("Agreed Ranges", before);
        Assert.Matches(@"class=""btn btn-primary""[^>]*>Record Call<", before);

        int[] branches = await AddBranchesAsync(master, "Arklow shop", "Bray shop", "Carlow shop");
        await site.AssignAsync(branches[0], colm.Subject);
        await site.AssignAsync(branches[1], aoife.Subject);
        string empty = await ReadAsync(browser, page);
        Assert.Contains("Branches (3)", empty);
        Assert.Contains("No Ranges are agreed for this chain yet.", empty);
        Assert.DoesNotContain("Waiting for Head Office", empty);

        DateOnly lastDay = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(20);
        await AgreeAsync(master, colm.Subject, branches[1], branches[2], lastDay);
        string html = await ReadAsync(browser, page);

        Assert.Contains("Branches (2)", html);
        Assert.Contains($@"href=""/rep/locations/{branches[0]}""", html);
        Assert.Contains("Your Location", html);
        Assert.Contains("Bray shop, Rathdrum", html);
        Assert.DoesNotContain($@"href=""/rep/locations/{branches[1]}""", html);
        Assert.Contains("Rep: Rep", html);
        Assert.Contains($"Temporarily closed until {lastDay.ToString("d MMM yyyy", System.Globalization.CultureInfo.InvariantCulture)}", html);
        Assert.DoesNotContain("Carlow shop", html);
        Assert.Contains("1 branch that is closed for good is not listed.", html);
        Assert.Contains("<strong>Everyday</strong>", html);
        Assert.Contains("0 products · Agreed on 5 Jan 2026", html);
        Assert.Contains("Proposed by you on 1 Dec 2026", html);
        Assert.Contains("Add: Christmas 2026", html);
        Assert.Contains("Remove: Everyday", html);
        Assert.Matches(@"class=""btn btn-secondary""[^>]*>Record Call<", html);

        await AssertStatusAsync(HttpStatusCode.NotFound, browser.GetAsync($"/rep/locations/{branches[1]}"));
        using HttpClient other = site.Browser(aoife);
        await AssertStatusAsync(HttpStatusCode.NotFound, other.GetAsync(page));
        Assert.DoesNotContain("Agreed Ranges", await ReadAsync(other, $"/rep/locations/{branches[1]}"));
    }

    [Fact]
    public async Task Should_ListAgreedRangesAboveTheOrderPad_When_ARepOrdersForABranch()
    {
        (StaffSite.Account rep, int master) = await site.AddRepAsync();
        int branch = Assert.Single(await AddBranchesAsync(master, "Arklow shop"));
        await site.AssignAsync(branch, rep.Subject);
        string word = $"Pad{Guid.NewGuid():N}";
        Guid[] products = await site.AddProductsAsync($"{word} balm", $"{word} gift", $"{word} tape");
        await AgreeAsync(master, $"{word} Christmas", 9, products[0], products[1]);
        await AgreeAsync(master, $"{word} everyday", 1, products[0]);
        using HttpClient browser = site.Browser(rep);
        string page = $"/rep/locations/{branch}/orders";

        string pad = await ReadAsync(browser, page);
        Assert.Matches(
            $"(?s)<details class=\"agreed-products\"[^>]* open.*<h3>{word} everyday</h3>.*1 product<.*id=\"product-{products[0]}\"" +
            $".*<h3>{word} Christmas</h3>.*1 product<.*id=\"product-{products[1]}\".*<h3>Other products</h3>", pad);
        Assert.Single(pad.Split($"id=\"product-{products[0]}\"").Skip(1));
        Assert.Contains("agreed-products.js", pad);

        // A search covers the sections, leaves out those without a match, and never keeps one closed.
        string found = await ReadAsync(browser, $"{page}?search={word}+gift");
        Assert.DoesNotContain($"<h3>{word} everyday</h3>", found);
        Assert.Contains($"<h3>{word} Christmas</h3>", found);
        Assert.Contains("No other products match", found);
        Assert.DoesNotContain("agreed-products.js", found);
        Assert.Contains($"id=\"product-{products[2]}\"", await ReadAsync(browser, $"{page}?search={word}+tape"));

        // A product in a section is ordered like any other.
        string popover = await ReadAsync(browser, $"{page}?productId={products[0]}");
        using HttpResponseMessage added = await PostAsync(browser, $"{page}?handler=Set&productId={products[0]}", popover, [
            ("SubmissionId", Guid.NewGuid().ToString()), ("OrderQuantity", "6"), ("OrderUnit", "Each"),
            ("SeenPrice", "1"), ("WasPending", "false")
        ]);
        string order = added.Headers.Location!.OriginalString;
        Assert.EndsWith($"#product-{products[0]}", order);
        Assert.Contains("On order (6)", await ReadAsync(browser, order));

        // The Master Location can be a shop too, and has the sections for its own Order.
        Assert.Matches(
            $"(?s)<h3>{word} everyday</h3>.*<h3>{word} Christmas</h3>.*<h3>Other products</h3>",
            await ReadAsync(browser, $"/rep/locations/{master}/orders"));
    }

    [Fact]
    public async Task Should_KeepAgreedRangesAndLabelThem_When_TheRepHasOtherRanges()
    {
        (StaffSite.Account rep, int master) = await site.AddRepAsync();
        int branch = Assert.Single(await AddBranchesAsync(master, "Arklow shop"));
        await site.AssignAsync(branch, rep.Subject);
        string word = $"0{Guid.NewGuid():N}";
        Guid[] products = await site.AddProductsAsync($"{word} own", $"{word} agreed", $"{word} other");
        await AgreeAsync(master, $"{word} everyday", 1, products[1]);
        Assert.True(await site.RunInScopeAsync(async services =>
        {
            var ranges = services.GetRequiredService<ProductRangeStore>();
            int own = (await ranges.CreateAsync($"{word} summer", new HashSet<Guid> { products[0] })).Range!.Id;
            await ranges.CreateAsync($"{word} winter", new HashSet<Guid> { products[2] });
            return await services.GetRequiredService<AssignedRangeStore>().SetAsync(rep.Subject, [own], []);
        }));
        using HttpClient browser = site.Browser(rep);
        string multi = $"/rep/locations/{master}/multi-branch-order";
        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(
            browser, $"{multi}?handler=Branches&step=branches", await ReadAsync(browser, multi), ("BranchIds", $"{branch}")));

        foreach (string page in new[] { $"/rep/locations/{branch}/orders", $"{multi}?step=products" })
        {
            string pad = await ReadAsync(browser, page);
            Assert.Matches(
                $"(?s)<h3>{word} everyday</h3>.*id=\"product-{products[1]}\".*Outside your ranges" +
                $".*<h3>Other products</h3>.*id=\"product-{products[0]}\"", pad);
            Assert.DoesNotContain($"id=\"product-{products[2]}\"", pad);
            Assert.Contains("These are the products in your Ranges and those in no Range.", pad);

            char separator = page.Contains('?') ? '&' : '?';
            string found = await ReadAsync(browser, $"{page}{separator}search={word}+other");
            Assert.Matches($"(?s)id=\"product-{products[2]}\".*<span>Outside your ranges</span>", found);
        }
    }

    [Fact]
    public async Task Should_SaveItsOwnStockAndOrderAndGoOnToTheBranches_When_AMasterLocationIsAShopToo()
    {
        (StaffSite.Account rep, int master) = await site.AddRepAsync();
        string word = $"Flagship{Guid.NewGuid():N}";
        Guid balm = Assert.Single(await site.AddProductsAsync($"{word} balm"));
        using HttpClient browser = site.Browser(rep);
        string hub = $"/rep/locations/{master}", page = $"{hub}/calls/new", multiBranch = $"{hub}/multi-branch-order";
        Assert.DoesNotContain("thenBranches", await ReadAsync(browser, page));

        await AddBranchesAsync(master, "Arklow shop");
        await AgreeAsync(master, $"{word} range", 1, balm);
        int range;
        await using (AsyncServiceScope scope = site.ApiServices.CreateAsyncScope())
        {
            range = (await scope.ServiceProvider.GetRequiredService<OrderingDbContext>().AgreedRanges.AsNoTracking()
                .SingleAsync(agreed => agreed.MasterLocationId == master)).RangeId;
        }

        Assert.Contains(">New Order for this Location</a>", await ReadAsync(browser, hub));
        string form = await ReadAsync(browser, page);
        Assert.Contains("Only what Murphy's Pharmacy has itself, not its branches.", form);
        Assert.Matches(@"class=""btn btn-secondary phone-only""[^>]*name=""thenBranches""", form);

        // One in-person Call has its own Stock Check and Order and the chain's Range Review.
        (string, string)[] call =
        [
            ("SubmissionId", Guid.NewGuid().ToString()), ("Channel", "InPerson"), ("AsksRanges", "true"),
            ("RemovedRanges", $"{range}"), ("Stock[0].ProductId", $"{balm}"), ("Stock[0].Count", "2"),
            ("Stock[0].Unit", "Each"), ("Order[0].ProductId", $"{balm}"), ("Order[0].Quantity", "6"),
            ("Order[0].Unit", "Each"), ("thenBranches", "true")
        ];
        string summary = await PostPageAsync(browser, page, form, call);
        Assert.Contains("Save Call, then start multi-branch order", summary);
        Assert.Contains(@"name=""confirmed"" value=""true""", summary);
        using (HttpResponseMessage saved = await PostAsync(browser, page, summary, [.. call, ("confirmed", "true")]))
            Assert.Equal(multiBranch, saved.Headers.Location?.OriginalString);

        string start = await ReadAsync(browser, multiBranch);
        Assert.Contains("saved. Its Order is a Draft. Its Range changes wait for Head Office.", start);
        Assert.Contains("Which branches is it for?", start);
        Assert.Contains($@"href=""{hub}/orders"">take its own Order</a>", start);
        await using (AsyncServiceScope scope = site.ApiServices.CreateAsyncScope())
        {
            OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
            LocationOrder order = await db.LocationOrders.AsNoTracking().SingleAsync(o => o.LocationId == master);
            Assert.Equal((LocationOrderState.Draft, (int?)null), (order.State, order.OrderedById));
            Call recorded = await db.Calls.AsNoTracking().Include(c => c.StockLines).SingleAsync(c => c.LocationId == master);
            Assert.Equal(2m, Assert.Single(recorded.StockLines).Count);
            Assert.Equal(recorded.Id, order.CallId);
            Assert.True(await db.RangeProposals.AnyAsync(proposal => proposal.CallId == recorded.Id));
        }

        // The message about the Call isn't lost when the Location closes for good on the way.
        (string, string)[] phone =
        [
            ("SubmissionId", Guid.NewGuid().ToString()), ("Channel", "Phone"), ("PitchNotes", "Rang"),
            ("thenBranches", "true")
        ];
        using (HttpResponseMessage saved = await PostAsync(browser, page, form, phone))
            Assert.Equal(multiBranch, saved.Headers.Location?.OriginalString);
        await using (AsyncServiceScope scope = site.ApiServices.CreateAsyncScope())
        {
            OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
            db.PermanentClosures.Add(new PermanentClosure
            {
                LocationId = master, ClosedById = "office", ClosedAtUtc = DateTimeOffset.UtcNow
            });
            await db.SaveChangesAsync();
        }

        using (HttpResponseMessage left = await browser.GetAsync(multiBranch))
            Assert.Equal(hub, left.Headers.Location?.OriginalString);
        string closed = await ReadAsync(browser, hub);
        Assert.Contains("Phone Call saved.", closed);
        Assert.Contains("because this Location is closed for good", closed);
    }

    [Fact]
    public async Task Should_SplitOneOrderOverBranches_When_ARepOrdersForAChain()
    {
        (StaffSite.Account rep, int master) = await site.AddRepAsync();
        int[] branches = await AddBranchesAsync(master, "Arklow shop", "Bray shop", "Carlow shop", "Dalkey shop");
        string word = $"Chain{Guid.NewGuid():N}";
        Guid balm = Assert.Single(await site.AddProductsAsync($"{word} balm"));
        await AgreeAsync(master, $"{word} range", 1, balm);
        await CloseAsync(branches[3]);
        using HttpClient browser = site.Browser(rep);
        string hub = $"/rep/locations/{master}", page = $"{hub}/multi-branch-order";
        Assert.Matches(@"class=""btn btn-primary""[^>]*>Start multi-branch order<", await ReadAsync(browser, hub));

        // Every open branch is ticked, and the one that is closed for good isn't there.
        string start = await ReadAsync(browser, page);
        foreach (int branch in branches[..3])
            Assert.Matches($@"name=""BranchIds"" value=""{branch}"" checked", start);
        Assert.DoesNotContain("Dalkey shop", start);
        Assert.Contains("1 branch that is closed for good is not listed.", start);
        Assert.Contains("Choose at least one branch.", await PostPageAsync(browser, $"{page}?handler=Branches", start));

        string list = await FollowAsync(await PostAsync(browser, $"{page}?handler=Branches", start,
            [.. branches[..3].Select(id => ("BranchIds", $"{id}"))]));
        Assert.Contains("Products for 3 branches", list);
        Assert.Matches($"(?s)<h3>{word} range</h3>.*id=\"product-{balm}\".*<h3>Other products</h3>", list);

        string open = $"{page}?step=products&search={word}&productId={balm}";
        string form = await ReadAsync(browser, open);
        Assert.Contains("Quantity for every branch", form);
        Assert.Contains("multi-branch-order.js", form);
        string set = open + "&handler=Set";
        string wrong = await PostPageAsync(browser, set, form, Quantities("24", ["", "x", ""]));
        Assert.Contains("Enter a whole number, 1 or more", wrong);
        Assert.Contains("value=\"x\"", wrong);
        Assert.Contains(
            "Enter a quantity here, or for at least one branch",
            await PostPageAsync(browser, set, form, Quantities("", ["", "", ""])));

        string added = await FollowAsync(await PostAsync(browser, set, form, Quantities("24", ["", "12", ""])));
        Assert.Contains("24 × 2 branches, 1 adjusted", added);
        Assert.Contains("1 product, 60 units", added);
        string change = await ReadAsync(browser, open);
        Assert.Contains("name=\"AllQuantity\" value=\"24\"", change);
        Assert.Contains("24 × 2 branches, 1 adjusted", change);
        Assert.Contains("value=\"12\"", change);
        Assert.Contains("placeholder=\"24\"", change);

        await FollowAsync(await PostAsync(browser, set, change, Quantities("24", ["", "12", "0"])));
        string review = await ReadAsync(browser, $"{page}?step=review");
        Assert.Matches("(?s)Arklow shop, Rathdrum</h3>.*1 line, 24 units.*Bray shop.*1 line, 12 units.*Carlow shop.*No order", review);
        Assert.Contains(">Continue multi-branch order<", await ReadAsync(browser, hub));

        // A branch that closes meanwhile drops off, and what was typed for it is refused.
        await CloseAsync(branches[1]);
        Assert.Contains("1 branch that you chose was closed for good or left the chain", await ReadAsync(browser, page));
        Assert.Contains(
            "Check the branches now", await PostPageAsync(browser, set, change, Quantities("24", ["", "12", ""])));

        using HttpClient other = site.Browser(site.CreateAccount(["Field Salesperson"]));
        await AssertStatusAsync(HttpStatusCode.NotFound, other.GetAsync(page));

        string removed = await FollowAsync(await PostAsync(browser, $"{open}&handler=Remove", change));
        Assert.DoesNotContain("On this order", removed);
        Assert.Contains("Delete this multi-branch order?", await ReadAsync(browser, $"{page}?confirm=true"));
        Assert.Contains(
            "Multi-branch order deleted.",
            await FollowAsync(await PostAsync(browser, $"{page}?handler=Delete", change)));
        using HttpResponseMessage late = await PostAsync(browser, set, change, Quantities("24", ["", "", ""]));
        Assert.EndsWith(hub, late.Headers.Location!.OriginalString);

        async Task<string> FollowAsync(HttpResponseMessage response)
        {
            using (response)
            {
                Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
                return await ReadAsync(browser, response.Headers.Location!.OriginalString);
            }
        }

        (string, string)[] Quantities(string all, string[] each) =>
        [
            ("OrderUnit", "Each"), ("AllQuantity", all),
            .. each.SelectMany((text, i) => new[]
            {
                ($"Entries[{i}].BranchId", $"{branches[i]}"), ($"Entries[{i}].Quantity", text)
            })
        ];

        async Task CloseAsync(int branch)
        {
            await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
            OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
            db.PermanentClosures.Add(new PermanentClosure
            {
                LocationId = branch, ClosedById = "office", ClosedAtUtc = DateTimeOffset.UtcNow
            });
            await db.SaveChangesAsync();
        }
    }

    [Fact]
    public async Task Should_SaveEachRowOfTheGrid_When_ItsScriptSendsIt()
    {
        (StaffSite.Account rep, int master) = await site.AddRepAsync();
        int[] branches = await AddBranchesAsync(master, "Arklow shop", "Bray shop", "Carlow shop");
        string word = $"Grid{Guid.NewGuid():N}";
        Guid[] products = await site.AddProductsAsync($"{word} balm", $"{word} oil");
        Guid balm = products[0], oil = products[1];
        await AgreeAsync(master, $"{word} range", 1, balm);
        using HttpClient browser = site.Browser(rep);
        string page = $"/rep/locations/{master}/multi-branch-order", grid = $"{page}?search={word}";
        string start = await ReadAsync(browser, page);
        Assert.DoesNotContain("branch-grid", start);
        using (await PostAsync(browser, $"{page}?handler=Branches", start, [.. branches.Select(id => ("BranchIds", $"{id}"))]))
        {
        }

        string empty = await ReadAsync(browser, grid);
        Assert.Matches($"(?s){word} range · Agreed Range.*data-product=\"{balm}\".*Other products.*data-product=\"{oil}\"", empty);
        Assert.Contains("<table class=\"table\" aria-label=\"Quantities by product and branch\">", empty);
        Assert.Contains($"aria-label=\"Bray shop, Rathdrum, {word} balm\"", empty);

        Assert.Equal((200, "{\"isOnOrder\":true}"), await SaveAsync(balm, "24", (1, "12")));
        Assert.Equal((200, "{\"isOnOrder\":true}"), await SaveAsync(oil, "", (2, "5")));

        // Only the quantity for all changed, so the adjusted branch keeps its own.
        Assert.Equal(200, (await SaveAsync(balm, "36", (1, "12"))).Status);
        string saved = await ReadAsync(browser, grid);
        Assert.Equal(1, Regex.Count(saved, $"data-product=\"{balm}\""));
        Assert.Matches($"(?s)On this order</span>.*data-product=\"{balm}\".*{word} range · Agreed Range. Its products are listed above", saved);
        Assert.Equal(["", "adjusted", ""], ReadRow(balm).Select(box => box.Class));
        Assert.Equal(["36", "12", "36"], ReadRow(balm).Select(box => box.Value));
        Assert.Equal(["", "", "5"], ReadRow(oil).Select(box => box.Value));
        Assert.Equal(
            ["36 units", "12 units", "41 units"],
            ColumnTotalPattern().Matches(saved).Select(match => match.Groups[1].Value));
        Assert.Contains("id=\"grid-total\">89 units<", saved);

        // Nothing is saved when one quantity is wrong, and the answer says which.
        (int status, string refused) = await SaveAsync(balm, "1.5", (2, "x"));
        Assert.Equal(400, status);
        Assert.Contains(
            "Not saved. All: Enter a whole number, 1 or more. Carlow shop: Enter a whole number, 1 or more.", refused);
        (status, refused) = await SaveAsync(balm, "24", (0, "0"), (1, "0"), (2, "0"));
        Assert.Equal(400, status);
        Assert.Contains("for at least one branch", refused);
        Assert.Contains("36 × 2 branches, 1 adjusted", await ReadAsync(browser, grid));

        // A row without quantities leaves the order.
        Assert.Equal((200, "{\"isOnOrder\":false}"), await SaveAsync(balm, "", (1, "0")));
        Assert.Contains("Products (1)", await ReadAsync(browser, grid));

        // An order for fewer branches refuses what an older page sends for the others.
        using (await PostAsync(browser, $"{page}?handler=Branches", start, ("BranchIds", $"{branches[0]}")))
        {
        }

        (status, refused) = await SaveAsync(balm, "24", (1, "12"));
        Assert.Equal(412, status);
        Assert.Contains("Reload this page", refused);
        using (await PostAsync(browser, $"{page}?handler=Delete", start))
        {
        }

        Assert.Equal(409, (await SaveAsync(balm, "24")).Status);

        (string Class, string Value)[] ReadRow(Guid product)
        {
            string row = Regex.Match(saved, $"(?s)<tr[^>]*data-product=\"{product}\".*?data-row-total").Value;
            return
            [
                .. BranchCellPattern().Matches(row)
                    .Select(match => (match.Groups[1].Value, match.Groups[2].Value))
            ];
        }

        async Task<(int Status, string Answer)> SaveAsync(Guid product, string all, params (int Branch, string Quantity)[] own)
        {
            using HttpResponseMessage response = await PostAsync(browser, $"{page}?handler=Row", empty,
            [
                ("ProductId", $"{product}"), ("OrderUnit", "Each"), ("AllQuantity", all),
                .. own.SelectMany((entry, i) => new[]
                {
                    ($"Entries[{i}].BranchId", $"{branches[entry.Branch]}"), ($"Entries[{i}].Quantity", entry.Quantity)
                })
            ]);
            Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
            return ((int)response.StatusCode, await response.Content.ReadAsStringAsync());
        }
    }

    [Fact]
    public async Task Should_MakeDraftOrdersThatTheRepCanSubmit_When_TheSplitIsSaved()
    {
        (StaffSite.Account rep, int master) = await site.AddRepAsync();
        int[] branches = await AddBranchesAsync(master, "Arklow shop", "Bray shop", "Carlow shop");
        StaffSite.Account owner = site.CreateAccount(["Field Salesperson"]);
        await site.AssignAsync(branches[1], owner.Subject);
        Guid balm = Assert.Single(await site.AddProductsAsync($"Split{Guid.NewGuid():N} balm"));
        using HttpClient browser = site.Browser(rep);
        string hub = $"/rep/locations/{master}", page = $"{hub}/multi-branch-order", review = $"{page}?step=review";
        string start = await ReadAsync(browser, page);
        await RedirectAsync(PostAsync(
            browser, $"{page}?handler=Branches", start, [.. branches.Select(id => ("BranchIds", $"{id}"))]));
        await SetAsync("24");
        string old = await ReadAsync(browser, review);
        Assert.Contains("Save 3 Draft Orders", old);
        Assert.Contains($"action=\"{page}?step=review&handler=Split\"", old);

        // A split that changed after the page opened is shown again.
        await SetAsync("24", "12", "0");
        string changed = await PostPageAsync(browser, $"{review}&handler=Split", old, ReadSplit(old));
        Assert.Contains("the multi-branch order changed after this page opened", changed);
        Assert.Contains("Save 2 Draft Orders", changed);
        for (int i = 0; i < 2; i++)
            Assert.Equal(hub, await RedirectAsync(PostAsync(browser, $"{review}&handler=Split", changed, ReadSplit(changed))));

        string saved = await ReadAsync(browser, hub);
        Assert.Contains("2 Draft Orders created, one for each branch that gets something.", saved);
        Assert.Contains(">Start multi-branch order<", saved);
        Assert.Contains("Your Orders for branches (2)", saved);

        // The rep's tablet lists them too.
        Assert.Equal(
            [(branches[0], "Arklow shop", "Rathdrum", "Draft", true), (branches[1], "Bray shop", "Rathdrum", "Draft", true)],
            (await site.DownloadAsync(rep)).FindLocation(master)!.Chain!.Orders.Select(row =>
                (row.BranchId, row.Branch, row.Town, row.Order.State, row.Order.CanDraftForChain)));
        int bray = (await FindOrderAsync(branches[1])).Id;
        string path = $"/rep/locations/{branches[1]}", order = $"{path}/orders/{bray}";
        Assert.Matches($@"(?s)Bray shop, Rathdrum</h3>.*href=""{order}\?tab=review""[^>]*>Continue<", saved);

        // The branch is someone else's, but the rep finishes its draft like any other.
        string branchHub = await ReadAsync(browser, path);
        Assert.Contains("Not assigned to you", branchHub);
        Assert.Contains("ordered by Murphy's Pharmacy", branchHub);
        Assert.Matches($@"href=""{order}\?tab=review""[^>]*>Continue<", branchHub);
        string draft = await ReadAsync(browser, $"{order}?tab=review");
        Assert.Matches(@"(?s)Ordered by\s*<a href=""" + hub + @""">Murphy's Pharmacy, Rathdrum</a>\s*for this branch", draft);
        Assert.Contains($"name=\"MasterId\" value=\"{master}\"", draft);
        Assert.Contains("Order Pad", await ReadAsync(browser, order));
        Assert.Equal(hub, await RedirectAsync(PostAsync(browser, $"{order}?handler=Submit&tab=review", draft,
            ("MasterId", $"{master}"), ("Reviewed[0].ProductId", $"{balm}"), ("Reviewed[0].Quantity", "12"),
            ("Reviewed[0].UnitPrice", "1.00"))));
        LocationOrder submitted = await FindOrderAsync(branches[1]);
        Assert.Equal((LocationOrderState.Pending, master, rep.Subject), (submitted.State, submitted.OrderedById, submitted.RepId));

        // The branch's own rep sees it once it is submitted, and so does Head Office.
        using HttpClient ownerBrowser = site.Browser(owner);
        Assert.Contains("ordered by Murphy's Pharmacy", await ReadAsync(ownerBrowser, path));
        Assert.Contains("<dd>Murphy's Pharmacy, Rathdrum, for this branch</dd>", await ReadAsync(ownerBrowser, $"{order}/details"));
        using HttpClient office = site.Browser(site.CreateAccount(["Head Office User"]));
        Assert.Contains(
            "<dd>Murphy's Pharmacy, Rathdrum, for this branch</dd>", await ReadAsync(office, $"/head-office/orders/{bray}"));

        // Deleting a draft twice brings the rep back to the Master Location, also at a branch that they can't open then.
        int arklow = (await FindOrderAsync(branches[0])).Id;
        string delete = $"/rep/locations/{branches[0]}/orders/{arklow}?handler=Delete&tab=review";
        for (int i = 0; i < 2; i++)
            Assert.Equal(hub, await RedirectAsync(PostAsync(browser, delete, draft, ("MasterId", $"{master}"))));
        Assert.Contains("Your Orders for branches (1)", await ReadAsync(browser, hub));

        Task<string> SetAsync(string all, params string[] own) => RedirectAsync(PostAsync(
            browser, $"{page}?step=products&productId={balm}&handler=Set", start,
            [
                ("OrderUnit", "Each"), ("AllQuantity", all),
                .. own.SelectMany((text, i) => new[]
                {
                    ($"Entries[{i}].BranchId", $"{branches[i + 1]}"), ($"Entries[{i}].Quantity", text)
                })
            ]));

        static (string, string)[] ReadSplit(string html) =>
        [
            .. ReviewInputPattern().Matches(html)
                .Select(match => (match.Groups[1].Value, match.Groups[2].Value))
        ];

        static async Task<string> RedirectAsync(Task<HttpResponseMessage> request)
        {
            using HttpResponseMessage response = await request;
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            return response.Headers.Location!.OriginalString;
        }

        async Task<LocationOrder> FindOrderAsync(int branch)
        {
            await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<OrderingDbContext>().LocationOrders.AsNoTracking()
                .SingleAsync(o => o.LocationId == branch);
        }
    }

    private async Task AgreeAsync(int master, string name, int month, params Guid[] items)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        db.AgreedRanges.Add(new AgreedRange
        {
            MasterLocationId = master,
            RangeId = 0,
            Range = new ProductRange
            {
                Name = name,
                NormalizedName = name.ToUpperInvariant(),
                Products = [.. items.Select(item => new RangeProduct { ProductId = item })]
            },
            AgreedAtUtc = new DateTimeOffset(2026, month, 5, 9, 0, 0, TimeSpan.Zero)
        });
        await db.SaveChangesAsync();
    }

    private async Task<int[]> AddBranchesAsync(int master, params string[] names)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        Location location = await db.Locations.AsNoTracking().SingleAsync(l => l.Id == master);
        List<int> branches = [];
        foreach (string name in names)
        {
            int branch = (await new CustomerStore(db).AddLocationAsync(location.CustomerId, name, location.TownId))
                .Location!.Id;
            Assert.Equal(SetLocationSetupStatus.Saved, await new LocationSetupStore(db).SetAsync(
                location.CustomerId, branch, new LocationSetup(null, [], master), new LocationSetup(null, [], null)));
            branches.Add(branch);
        }

        return [.. branches];
    }

    // Saved directly, because deciding a proposal has its own tests.
    private async Task AgreeAsync(int master, string repId, int closedForAWhile, int closedForGood, DateOnly lastDay)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        var everyday = new ProductRange { Name = "Everyday", NormalizedName = "EVERYDAY" };
        var christmas = new ProductRange { Name = "Christmas 2026", NormalizedName = "CHRISTMAS 2026" };
        db.AddRange(everyday, christmas);
        await db.SaveChangesAsync();
        db.AgreedRanges.Add(new AgreedRange
        {
            MasterLocationId = master,
            RangeId = everyday.Id,
            AgreedAtUtc = new DateTimeOffset(2026, 1, 5, 9, 0, 0, TimeSpan.Zero)
        });
        db.RangeProposals.Add(new RangeProposal
        {
            CallId = 0,
            Call = new Call
            {
                SubmissionId = Guid.NewGuid(),
                LocationId = master,
                RepId = repId,
                Channel = CallChannel.InPerson,
                CapturedAtUtc = new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero)
            },
            Changes =
            [
                new ProposedRangeChange { RangeId = christmas.Id, Kind = RangeChangeKind.Assign },
                new ProposedRangeChange { RangeId = everyday.Id, Kind = RangeChangeKind.Remove }
            ]
        });
        db.TemporaryClosures.Add(new TemporaryClosure
        {
            LocationId = closedForAWhile,
            StartsOn = lastDay.AddDays(-25),
            EndsOn = lastDay,
            ChangedById = "office",
            ChangedAtUtc = DateTimeOffset.UtcNow
        });
        db.PermanentClosures.Add(new PermanentClosure
        {
            LocationId = closedForGood, ClosedById = "office", ClosedAtUtc = DateTimeOffset.UtcNow
        });
        await db.SaveChangesAsync();
    }
}
