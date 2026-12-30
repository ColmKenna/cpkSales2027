using System.Net;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Data;
using Sales.Api.Features;
using Sales.Api.Features.Catalog;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed partial class CategoryTests(StaffSite site) : IClassFixture<StaffSite>
{
    private const string Categories = "/api/v1/staff/head-office/categories";
    private const string Page = "/head-office/categories";

    [Fact]
    public async Task Should_ShowCountsBothWaysWithSubcategoriesAndProducts_When_OpeningACategory()
    {
        int skincare = await AddPathAsync("Health", "Skincare");
        int suncare = await AddPathAsync("Health", "Skincare", "Suncare");
        int kids = await AddPathAsync("Health", "Skincare", "Suncare", "Kids");
        await AddProductsAsync(skincare, "SKIN", 12);
        await AddProductsAsync(suncare, "SUN", 100);
        await AddProductsAsync(kids, "KIDS", 68);
        using HttpClient browser = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));

        string top = await ReadAsync(browser, Page);
        string health = await ReadAsync(browser, CategoryLink(top, "Health"));
        string html = await ReadAsync(browser, CategoryLink(health, "Skincare"));

        Assert.Contains("<h1>Skincare</h1>", html);
        Assert.Contains("<p>180 products beneath · 12 here</p>", html);
        Assert.Matches(@"Suncare <span>168 products →</span>", html);
        Assert.DoesNotContain("Kids <span>", html);
        Assert.Contains(">In Skincare</h2>", html);
        Assert.Equal(12, ProductSku().Count(html));
        Assert.Contains(">SKIN-001</a></td>", html);
        Assert.DoesNotContain("SUN-001", html);
        Assert.Contains(@"<a href=""/head-office/categories"">Categories</a>", html);
        Assert.Matches(@"<a href=""/head-office/categories/\d+"">Health</a>", html);
    }

    [Fact]
    public async Task Should_ShowWhereEachCategoryIs_When_SearchFindsTheSameNameTwice()
    {
        int hair = await AddPathAsync("Personal", "Haircare", "Accessories");
        int nails = await AddPathAsync("Beauty", "Nails", "Accessories");
        using HttpClient browser = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));

        string found = await ReadAsync(browser, $"{Page}?search=accessories");
        string none = await ReadAsync(browser, $"{Page}?search=Atlantis");

        Assert.Contains($@"<a href=""{Page}/{hair}"">Personal > Haircare > Accessories</a>", found);
        Assert.Contains($@"<a href=""{Page}/{nails}"">Beauty > Nails > Accessories</a>", found);
        Assert.Contains("No category name contains “Atlantis”.", none);
    }

    [Fact]
    public async Task Should_AddToTheOpenCategoryAndExplainRefusals_When_FollowingTheForm()
    {
        using HttpClient browser = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        Assert.Contains($@"href=""{Page}""", await browser.GetStringAsync("/head-office/worklist"));
        string top = await browser.GetStringAsync(Page);

        using HttpResponseMessage added = await PostAsync(browser, FormAction(top), top, ("Name", " Household "));
        Assert.Equal(HttpStatusCode.Redirect, added.StatusCode);
        Assert.Equal(Page, added.Headers.Location!.OriginalString);
        string topAfter = await ReadAsync(browser, Page);
        Assert.Contains("Added Household.", topAfter);

        string householdPage = CategoryLink(topAfter, "Household");
        string household = await browser.GetStringAsync(householdPage);
        Assert.Contains("0 products beneath · 0 here", WebUtility.HtmlDecode(household));
        Assert.Contains("No subcategories.", household);
        Assert.Contains("No products directly in this category.", household);
        using HttpResponseMessage child = await PostAsync(
            browser, FormAction(household), household, ("Name", "Cleaning"));
        Assert.StartsWith($"{householdPage}?addedId=", child.Headers.Location!.OriginalString, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Recategorise products?", await ReadAsync(browser, child.Headers.Location.OriginalString));
        Assert.NotEmpty(CategoryLink(await ReadAsync(browser, householdPage), "Cleaning"));

        using HttpResponseMessage duplicate = await PostAsync(
            browser, FormAction(household), household, ("Name", "CLEANING"));
        using HttpResponseMessage blank = await PostAsync(browser, FormAction(household), household, ("Name", " "));
        string duplicateHtml = await duplicate.Content.ReadAsStringAsync();
        Assert.Contains("A category with this name already exists here.", duplicateHtml);
        Assert.Contains(@"value=""CLEANING""", duplicateHtml);
        Assert.Contains("<h1>Household</h1>", duplicateHtml);
        Assert.Contains("Enter a name.", await blank.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Should_AskWhichProductsBelongInIt_When_ASubcategoryIsAddedBesideProducts()
    {
        int parent = await AddPathAsync("Prompted");
        await AddProductsAsync(parent, "ASK", 12);
        using HttpClient browser = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        string page = $"{Page}/{parent}";
        string html = await browser.GetStringAsync(page);
        Assert.DoesNotContain("Recategorise products?", html);

        using HttpResponseMessage added = await PostAsync(browser, page, html, ("Name", "Sprays"));
        string asked = await ReadAsync(browser, added.Headers.Location!.OriginalString);
        Assert.Contains("Added Sprays.", asked);
        Assert.Contains("Recategorise products?", asked);
        Assert.Contains("Prompted has 12 products of its own.", asked);
        Assert.Contains("ASK-012 ASK product 12</label>", asked);
        Assert.DoesNotContain(@"checked=""checked""", asked);
        Assert.Contains($@"href=""{page}"">Leave the rest here</a>", asked);

        string move = Assert.Single(MoveForm().Matches(asked)).Groups[1].Value;
        string nothing = await PostPageAsync(browser, move, html);
        Assert.Contains("Tick at least one product to move.", nothing);
        AssertInvalid("ProductIds", nothing);
        await AssertStatusAsync(HttpStatusCode.BadRequest, PostAsync(browser, move, html, ("ProductIds", "wrong")));

        (string, string)[] ticked =
            [("ProductIds", $"{await FindIdAsync("ASK-001")}"), ("ProductIds", $"{await FindIdAsync("ASK-002")}")];
        using HttpResponseMessage moved = await PostAsync(browser, move, html, ticked);
        string after = await ReadAsync(browser, moved.Headers.Location!.OriginalString);
        Assert.Contains("Moved 2 products to Sprays.", after);
        Assert.Contains("<p>12 products beneath · 10 here</p>", after);
        Assert.Matches("Sprays <span>2 products →</span>", after);
        Assert.Contains("Prompted has 10 products of its own.", after);
        using HttpResponseMessage repeated = await PostAsync(browser, move, html, ticked);
        Assert.Contains("Nothing was moved", await ReadAsync(browser, repeated.Headers.Location!.OriginalString));

        // Only a subcategory of this category can be asked about.
        Assert.DoesNotContain("Recategorise products?", await ReadAsync(browser, $"{page}?addedId={parent}"));
    }

    [Fact]
    public async Task Should_KeepAskingOnEachPage_When_TheProductsFillSeveral()
    {
        int parent = await AddPathAsync("Prompted pages");
        int child = await AddPathAsync("Prompted pages", "Refills");
        await AddProductsAsync(parent, "MANY", 51);
        using HttpClient browser = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));

        string first = await ReadAsync(browser, $"{Page}/{parent}?addedId={child}");
        string last = await ReadAsync(browser, NextPageLink().Match(first).Groups[1].Value);

        Assert.Contains("Only the products on this page are listed.", first);
        Assert.DoesNotContain("MANY product 51</label>", first);
        Assert.Contains("MANY product 51</label>", last);
        string move = Assert.Single(MoveForm().Matches(last)).Groups[1].Value;
        string refused = await PostPageAsync(browser, move, last);
        Assert.Contains("MANY product 51</label>", refused); // The same page of products stays open.
    }

    [Fact]
    public async Task Should_ShowTheNewNameInEveryBreadcrumb_When_ACategoryIsRenamed()
    {
        int suncare = await AddPathAsync("Renaming", "Suncare range");
        int kids = await AddPathAsync("Renaming", "Suncare range", "Kids");
        await AddPathAsync("Renaming", "Haircare range");
        await AddProductsAsync(kids, "NAMED", 1);
        using HttpClient browser = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        using HttpClient rep = site.Api(site.CreateAccount([StaffRoles.Rep]));
        string page = $"{Page}/{suncare}", rename = $"{page}?handler=Rename";
        string html = await browser.GetStringAsync(page);
        Assert.Contains($@"action=""{rename}""", html);
        Assert.Contains(@"value=""Suncare range""", html);
        Assert.DoesNotContain("autofocus", html);

        string duplicate = await PostPageAsync(browser, rename, html, ("NewName", "HAIRCARE RANGE"));
        Assert.Contains("Another category here already has this name.", duplicate);
        Assert.Contains(@"value=""HAIRCARE RANGE""", duplicate);
        Assert.Contains("<h1>Suncare range</h1>", duplicate);
        Assert.Contains("autofocus", duplicate);
        Assert.Contains("Enter a name.", await PostPageAsync(browser, rename, html, ("NewName", " ")));

        using HttpResponseMessage renamed = await PostAsync(browser, rename, html, ("NewName", " Sun Protection "));
        Assert.Equal(page, renamed.Headers.Location!.OriginalString);
        string after = await ReadAsync(browser, page);
        Assert.Contains("The category is now called Sun Protection.", after);
        Assert.Contains("<h1>Sun Protection</h1>", after);

        string crumb = $@"<a href=""{page}"">Sun Protection</a>";
        Assert.Contains(crumb, await ReadAsync(browser, $"{Page}/{kids}"));
        Assert.Contains(crumb, await ReadAsync(browser, $"/head-office/products/{await FindIdAsync("NAMED-001")}"));
        Assert.Contains("Renaming > Sun Protection > Kids", await ReadAsync(browser, $"{Page}?search=kids"));
        string repCategories = await rep.GetStringAsync("/api/v1/staff/rep/products/categories");
        Assert.Contains(@"[""Renaming"",""Sun Protection"",""Kids""]", repCategories);
        Assert.DoesNotContain("Suncare range", repCategories);
    }

    [Fact]
    public async Task Should_ShowWhatMovesBeforeMovingIt_When_ADestinationIsChosen()
    {
        int suncare = await AddPathAsync("Moving", "Beachwear");
        foreach (string child in new[] { "Adults", "Babies", "Aftersun" })
            await AddPathAsync("Moving", "Beachwear", child);
        int sprays = await AddPathAsync("Moving", "Beachwear", "Adults", "Sprays");
        int seasonal = await AddPathAsync("Moving", "Seasonal lines");
        await AddProductsAsync(suncare, "BEACH", 100);
        await AddProductsAsync(sprays, "SPRAY", 80);
        using HttpClient browser = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        using HttpClient rep = site.Api(site.CreateAccount([StaffRoles.Rep]));
        string page = $"{Page}/{suncare}/move";
        Assert.Contains($@"href=""{page}"">Choose where to move it</a>", await ReadAsync(browser, $"{Page}/{suncare}"));

        string start = await ReadAsync(browser, page);
        Assert.Contains("Now at: <strong>Moving > Beachwear</strong>", start);
        Assert.DoesNotContain("move</strong> with it", start);
        string found = await ReadAsync(browser, $"{page}?search=seasonal lines");
        string choice = DestinationLink(found, "Moving > Seasonal lines");
        string preview = await ReadAsync(browser, choice);
        Assert.Contains("Move Beachwear to Seasonal lines?", preview);
        Assert.Contains("<strong>4 subcategories and 180 products move</strong> with it", preview);
        Assert.Contains("Its new place is Moving > Seasonal lines > Beachwear", preview);
        Assert.Contains("Moving > Beachwear > Adults > Sprays", await ReadAsync(browser, $"{Page}?search=sprays"));

        // The page counted 180 products, so it does not move 181.
        await AddProductsAsync(sprays, "LATE", 1);
        (string, string)[] fields =
            [("DestinationId", $"{seasonal}"), ("Subcategories", "4"), ("Products", "180")];
        string stale = await PostPageAsync(browser, page, preview, fields);
        Assert.Contains("so nothing was moved", stale);
        Assert.Contains("4 subcategories and 181 products move", stale);
        Assert.Contains(@"name=""Products"" value=""181""", stale);

        fields[2] = ("Products", "181");
        using HttpResponseMessage moved = await PostAsync(browser, page, stale, fields);
        Assert.Equal($"{Page}/{suncare}", moved.Headers.Location!.OriginalString);
        string after = await ReadAsync(browser, moved.Headers.Location.OriginalString);
        Assert.Contains("Moved Beachwear to Seasonal lines.", after);
        Assert.Contains($@"<a href=""{Page}/{seasonal}"">Seasonal lines</a>", after);
        Assert.Contains("Moving > Seasonal lines > Beachwear > Adults > Sprays", await ReadAsync(browser, $"{Page}?search=sprays"));
        Assert.Contains(@"[""Moving"",""Seasonal lines"",""Beachwear"",""Adults"",""Sprays""]",
            await rep.GetStringAsync("/api/v1/staff/rep/products/categories"));

        string top = await ReadAsync(browser, $"{page}?toTop=true");
        Assert.Contains("Move Beachwear to the top level?", top);
        using HttpResponseMessage toTop = await PostAsync(
            browser, page, top, ("ToTop", "true"), ("Subcategories", "4"), ("Products", "181"));
        Assert.Contains("Moved Beachwear to the top level.", await ReadAsync(browser, toTop.Headers.Location!.OriginalString));
        Assert.DoesNotContain("move it to the", await ReadAsync(browser, page));
    }

    [Fact]
    public async Task Should_ExplainAndOfferNoMove_When_TheDestinationIsNotAllowed()
    {
        int outer = await AddPathAsync("Fixed", "Outer");
        int inner = await AddPathAsync("Fixed", "Outer", "Middle", "Inner");
        int parent = await AddPathAsync("Fixed");
        int other = await AddPathAsync("Fixed twin");
        await AddPathAsync("Fixed twin", "OUTER");
        using HttpClient browser = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        string page = $"{Page}/{outer}/move";

        string inside = await ReadAsync(browser, $"{page}?destinationId={inner}");
        string itself = await ReadAsync(browser, $"{page}?destinationId={outer}");
        string already = await ReadAsync(browser, $"{page}?destinationId={parent}");
        string duplicate = await ReadAsync(browser, $"{page}?destinationId={other}");

        Assert.Contains("Inner is inside Outer, so it would move too. Choose a category outside Outer.", inside);
        Assert.Contains("A category can't move into itself.", itself);
        Assert.Contains("Outer is already in Fixed", already);
        Assert.Contains("There is already a category called Outer in Fixed twin.", duplicate);
        Assert.All([inside, itself, already, duplicate], html => Assert.DoesNotContain(@"name=""Subcategories""", html));

        // A form that is sent anyway moves nothing.
        string forced = await PostPageAsync(
            browser, page, inside, ("DestinationId", $"{inner}"), ("Subcategories", "2"), ("Products", "0"));
        Assert.Contains("so nothing was moved", forced);
        Assert.Contains("Fixed > Outer > Middle > Inner", await ReadAsync(browser, $"{Page}?search=inner"));
        await AssertStatusAsync(HttpStatusCode.BadRequest, PostAsync(browser, page, inside, ("Products", "0")));
        await AssertStatusAsync(HttpStatusCode.BadRequest, browser.GetAsync($"{page}?destinationId=wrong"));
        await AssertStatusAsync(HttpStatusCode.NotFound, browser.GetAsync($"{page}?destinationId=999999"));
        await AssertStatusAsync(HttpStatusCode.NotFound, browser.GetAsync($"{Page}/999999/move"));
    }

    [Fact]
    public async Task Should_MoveOnlyTheTickedProducts_When_AFilteredListIsReviewed()
    {
        int skincare = await AddPathAsync("Bulk", "Skin lines");
        int suncare = await AddPathAsync("Bulk", "Sun lines");
        await AddProductsAsync(skincare, "LOTION", 12);
        await AddProductsAsync(skincare, "SOAP", 3);
        using HttpClient browser = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        using HttpClient rep = site.Api(site.CreateAccount([StaffRoles.Rep]));
        string page = $"{Page}/{skincare}/products/move";
        Assert.Contains($@"href=""{page}"">Move products</a>", await ReadAsync(browser, $"{Page}/{skincare}"));
        Assert.DoesNotContain(">Move products</a>", await ReadAsync(browser, $"{Page}/{suncare}"));

        string start = await ReadAsync(browser, page);
        Assert.Contains("Skin lines has 15 products of its own.", start);
        Assert.Contains("SOAP product 3", start);
        Assert.DoesNotContain("checkbox", start);

        string found = await ReadAsync(browser, $"{page}?filter=lotion&search=sun lines");
        Assert.Contains("12 products in Skin lines match “lotion”.", found);
        Assert.DoesNotContain("SOAP", found);
        string choice = DestinationLink(found, "Bulk > Sun lines");
        string review = await ReadAsync(browser, choice);
        Assert.Contains("Moving to: <strong>Bulk > Sun lines</strong>", review);
        Assert.Contains("LOTION-012 LOTION product 12</label>", review);
        Assert.Equal(12, TickedProduct().Count(review));
        Assert.DoesNotContain("SOAP", review);

        string action = Assert.Single(ReviewForm().Matches(review)).Groups[1].Value;
        string noneTicked = await PostPageAsync(browser, action, review);
        Assert.Contains("Tick at least one product to move.", noneTicked);
        AssertInvalid("ProductIds", noneTicked);
        Assert.Contains("LOTION-012", noneTicked);
        Assert.Matches(@"id=""products-error""[^>]*autofocus", noneTicked); // It is far down the page.
        Assert.DoesNotContain("autofocus", review);
        Assert.Equal(0, TickedProduct().Count(noneTicked));

        // Two exceptions are unticked, and a product that arrives after the review stays too.
        await AddProductsAsync(skincare, "LOTIONLATE", 1);
        (string, string)[] ticked =
            [.. TickedProduct().Matches(review).Skip(2).Select(match => ("ProductIds", match.Groups[1].Value))];
        using HttpResponseMessage moved = await PostAsync(browser, action, review, ticked);
        Assert.Equal($"{Page}/{skincare}", moved.Headers.Location!.OriginalString);
        string after = await ReadAsync(browser, moved.Headers.Location.OriginalString);
        Assert.Contains("Moved 10 products to Sun lines.", after);
        Assert.Equal(
            ["LOTION-001", "LOTION-002", "LOTIONLATE-001", "SOAP-001", "SOAP-002", "SOAP-003"],
            ProductSku().Matches(after).Select(match => match.Groups[1].Value));
        Assert.Contains("<p>10 products beneath · 10 here</p>", await ReadAsync(browser, $"{Page}/{suncare}"));
        Assert.Contains(@"""LOTION-003""", await rep.GetStringAsync($"/api/v1/staff/rep/products?categoryId={suncare}"));

        // Somebody who still has the old list open is told what was left out.
        (string, string)[] stale = [.. ticked.Take(2), ("ProductIds", $"{await FindIdAsync("LOTION-001")}")];
        using HttpResponseMessage repeated = await PostAsync(browser, action, review, stale);
        Assert.Contains("Moved 1 product to Sun lines. 2 others were no longer in this category.",
            await ReadAsync(browser, repeated.Headers.Location!.OriginalString));
    }

    [Fact]
    public async Task Should_KeepTheFilterAndDestination_When_TheMatchesFillSeveralPages()
    {
        int source = await AddPathAsync("Bulk pages");
        int target = await AddPathAsync("Bulk pages target");
        await AddProductsAsync(source, "HEAP", 201);
        await AddProductsAsync(source, "REST", 1);
        using HttpClient browser = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));

        string first = await ReadAsync(browser, $"{Page}/{source}/products/move?destinationId={target}&filter=heap");
        string last = await ReadAsync(browser, NextPageLink().Match(first).Groups[1].Value);

        Assert.Contains("201 products in Bulk pages match “heap”.", first);
        Assert.Contains("Only the products on this page are listed.", first);
        Assert.Equal(200, TickedProduct().Count(first));
        Assert.Contains("HEAP-201", last);
        Assert.Equal(1, TickedProduct().Count(last));

        // A whole page can be moved in one go.
        using HttpResponseMessage moved = await PostAsync(
            browser, Assert.Single(ReviewForm().Matches(first)).Groups[1].Value, first,
            [.. TickedProduct().Matches(first).Select(match => ("ProductIds", match.Groups[1].Value))]);
        Assert.Contains("Moved 200 products to Bulk pages target.",
            await ReadAsync(browser, moved.Headers.Location!.OriginalString));
    }

    [Fact]
    public async Task Should_OfferNoMove_When_TheProductsOrDestinationDoNotAllowIt()
    {
        int source = await AddPathAsync("Unmovable");
        await AddProductsAsync(source, "STUCK", 1);
        using HttpClient browser = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        string page = $"{Page}/{source}/products/move";

        string same = await ReadAsync(browser, $"{page}?destinationId={source}");
        string none = await ReadAsync(browser, $"{page}?filter=nothing&search=Atlantis");

        Assert.Contains("The products are already in Unmovable. Choose another category.", same);
        Assert.Empty(ReviewForm().Matches(same));
        Assert.Contains("No product in Unmovable matches “nothing”.", none);
        Assert.Contains("No category name contains “Atlantis”.", none);
        string token = await browser.GetStringAsync($"{Page}/{source}");
        (string, string) product = ("ProductIds", $"{await FindIdAsync("STUCK-001")}");
        await AssertStatusAsync(HttpStatusCode.BadRequest, PostAsync(browser, page, token, product));
        await AssertStatusAsync(HttpStatusCode.BadRequest,
            PostAsync(browser, $"{page}?destinationId={source}", token, product));
        await AssertStatusAsync(HttpStatusCode.NotFound,
            PostAsync(browser, $"{page}?destinationId=999999", token, product));
        await AssertStatusAsync(HttpStatusCode.NotFound, browser.GetAsync($"{page}?destinationId=999999"));
        await AssertStatusAsync(HttpStatusCode.NotFound, browser.GetAsync($"{Page}/999999/products/move"));
        await AssertStatusAsync(HttpStatusCode.BadRequest, browser.GetAsync($"{page}?destinationId=wrong"));
        await AssertStatusAsync(HttpStatusCode.BadRequest,
            browser.GetAsync($"{page}?filter={new string('a', 201)}"));
    }

    [Fact]
    public async Task Should_KeepTheCategoryAndShowTheRest_When_FollowingProductPages()
    {
        int category = await AddPathAsync("Paged");
        await AddProductsAsync(category, "PAGE", 51);
        using HttpClient browser = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));

        string first = await browser.GetStringAsync($"{Page}/{category}");
        string last = await browser.GetStringAsync(
            WebUtility.HtmlDecode(NextPageLink().Match(first).Groups[1].Value));

        Assert.Equal(50, ProductSku().Count(first));
        Assert.Contains("<h1>Paged</h1>", last);
        Assert.Equal(["PAGE-051"], ProductSku().Matches(last).Select(match => match.Groups[1].Value));
        Assert.DoesNotContain("Next page", last);
    }

    [Fact]
    public async Task Should_AskForADestinationAndTheName_When_ArchivingACategoryWithChildren()
    {
        int lotions = await AddPathAsync("Archiving", "Lotions");
        int kids = await AddPathAsync("Archiving", "Lotions", "Kids lotions");
        int gels = await AddPathAsync("Archiving", "Gels");
        await AddProductsAsync(lotions, "ARCHLOTION", 2);
        await AddProductsAsync(kids, "ARCHKIDS", 3);
        using HttpClient browser = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        using HttpClient rep = site.Api(site.CreateAccount([StaffRoles.Rep]));
        string page = $"{Page}/{lotions}/archive";
        Assert.Contains($@"href=""{page}"">Archive category</a>", await ReadAsync(browser, $"{Page}/{lotions}"));

        string start = await ReadAsync(browser, page);
        Assert.Contains("<strong>1 subcategory and 5 products</strong>", start);
        Assert.Contains($@"href=""{Page}/{lotions}/products/move""", start);
        Assert.Contains($@"href=""{Page}/{kids}/move""", start);
        Assert.Contains("Lotions and 1 subcategory are archived", start);
        Assert.DoesNotContain("to confirm", start);
        Assert.Contains("Kids lotions is inside Lotions", await ReadAsync(browser, $"{page}?destinationId={kids}"));

        string choice = DestinationLink(await ReadAsync(browser, $"{page}?search=gels"), "Archiving > Gels");
        string ready = await ReadAsync(browser, choice);
        Assert.Contains("Moving to: <strong>Archiving > Gels</strong>", ready);
        Assert.Contains("Type <strong>Lotions</strong> to confirm", ready);

        (string, string)[] fields = [("Subcategories", "1"), ("Products", "5"), ("ConfirmName", "Lotion")];
        Assert.Contains("Type Lotions to confirm.", await PostPageAsync(browser, choice, ready, fields));
        Assert.Contains("Type Lotions to confirm.", await PostPageAsync(browser, choice, ready, fields[..2]));

        // The page counted 5 products, so it does not move 6.
        fields[2] = ("ConfirmName", "lotions");
        await AddProductsAsync(kids, "ARCHLATE", 1);
        string stale = await PostPageAsync(browser, choice, ready, fields);
        Assert.Contains("so nothing was archived", stale);
        Assert.Contains("<strong>1 subcategory and 6 products</strong>", stale);
        Assert.DoesNotContain(@"value=""lotions""", stale);

        fields[1] = ("Products", "6");
        using HttpResponseMessage archived = await PostAsync(browser, choice, stale, fields);
        string parent = await ReadAsync(browser, archived.Headers.Location!.OriginalString);
        Assert.Contains("<h1>Archiving</h1>", parent);
        Assert.Contains("Archived Lotions and 1 subcategory. Moved 6 products to Gels.", parent);
        Assert.Contains("Archived subcategories", parent);
        Assert.Contains("<p>6 products beneath · 6 here</p>", await ReadAsync(browser, $"{Page}/{gels}"));
        string repCategories = await rep.GetStringAsync("/api/v1/staff/rep/products/categories");
        Assert.Contains(@"[""Archiving"",""Gels""]", repCategories);
        Assert.DoesNotContain("Lotions", repCategories);
        Assert.Contains("Lotions is already archived", await ReadAsync(browser, page));
    }

    [Fact]
    public async Task Should_OfferNothingNewUntilItIsActiveAgain_When_ACategoryIsArchived()
    {
        int shut = await AddPathAsync("Shut");
        int inner = await AddPathAsync("Shut", "Shut inner");
        int busy = await AddPathAsync("Busy");
        await AddProductsAsync(busy, "BUSY", 1);
        using HttpClient browser = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        using HttpClient api = site.Api(site.CreateAccount([StaffRoles.HeadOffice]));
        string shutPage = $"{Page}/{shut}";
        string formBefore = await browser.GetStringAsync(shutPage);
        string empty = await ReadAsync(browser, $"{Page}/{inner}/archive");
        Assert.Contains("It holds no products and no active subcategories.", empty);
        Assert.DoesNotContain("to confirm", empty);

        // It holds a subcategory but no products, so only the name is asked for.
        using HttpResponseMessage archived = await PostAsync(
            browser, $"{shutPage}/archive", empty, ("Subcategories", "1"), ("Products", "0"), ("ConfirmName", " Shut "));
        Assert.Equal(Page, archived.Headers.Location!.OriginalString);
        string top = await ReadAsync(browser, Page);
        Assert.Contains("Archived Shut and 1 subcategory.", top);
        Assert.Contains("Archived top categories", top);

        string html = await ReadAsync(browser, shutPage);
        Assert.Contains("This category is archived", html);
        Assert.DoesNotContain("Add product", html);
        Assert.DoesNotContain("Add subcategory", html);
        Assert.Contains("first un-archive", await ReadAsync(browser, $"{Page}/{inner}"));
        Assert.Contains(">Shut (archived)</a>", await ReadAsync(browser, $"{Page}?search=shut"));
        Assert.DoesNotContain(">Shut", await ReadAsync(browser, $"{Page}/{busy}/move?search=shut"));
        Assert.Contains("Shut is archived", await ReadAsync(browser, $"{Page}/{busy}/move?destinationId={shut}"));

        // Pages that were open before it was archived change nothing, and say why.
        Assert.Contains("so nothing was added", await PostPageAsync(browser, shutPage, formBefore, ("Name", "Late")));
        Assert.Contains("Shut is archived", await PostPageAsync(
            browser, $"{Page}/{busy}/products/move?destinationId={shut}", formBefore,
            ("ProductIds", $"{await FindIdAsync("BUSY-001")}")));
        using HttpResponseMessage newProduct = await browser.GetAsync($"{shutPage}/products/new");
        Assert.Equal(shutPage, newProduct.Headers.Location!.OriginalString);
        await AssertStatusAsync(HttpStatusCode.NotFound, api.PostAsJsonAsync(
            $"{Categories}/{shut}/products", new { sku = "SHUT-1", name = "Late", unitPrice = 1m }));

        using HttpResponseMessage tooSoon = await PostAsync(
            browser, $"{Page}/{inner}?handler=Unarchive", html, ("archivedId", $"{inner}"));
        Assert.Contains("the category above it is archived", WebUtility.HtmlDecode(await tooSoon.Content.ReadAsStringAsync()));
        using HttpResponseMessage active = await PostAsync(
            browser, $"{Page}?handler=Unarchive", html, ("archivedId", $"{shut}"));
        Assert.Contains("Shut is active again.", await ReadAsync(browser, active.Headers.Location!.OriginalString));
        Assert.Contains("Add product", await ReadAsync(browser, shutPage));
    }

    [Theory]
    [InlineData(StaffRoles.Rep)]
    [InlineData(StaffRoles.Manager)]
    [InlineData("SysAdmin")]
    public async Task Should_ReturnAndSaveNothing_When_CallerIsNotHeadOffice(string role)
    {
        string secret = $"Hidden {Guid.NewGuid():N}";
        int category = await AddPathAsync(secret);
        StaffSite.Account user = site.CreateAccount([role]);
        using HttpClient browser = site.Browser(user);
        using HttpClient api = site.Api(user);

        foreach (string path in new[] { Page, $"{Page}/{category}", $"{Page}/{category}/move", $"{Page}/{category}/archive", $"{Page}/{category}/products/move", $"{Page}?search=Hidden" })
        {
            using HttpResponseMessage response = await browser.GetAsync(path);
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.DoesNotContain(secret, await response.Content.ReadAsStringAsync());
        }

        string move = $"{Categories}/{category}/move";
        string archive = $"{Categories}/{category}/archive";
        foreach (string path in new[] { Categories, $"{Categories}/{category}", move, archive, $"{Categories}/{category}/products", $"{Categories}/search?name=Hidden" })
            await AssertStatusAsync(HttpStatusCode.Forbidden, api.GetAsync(path));
        await AssertStatusAsync(HttpStatusCode.Forbidden, api.PostAsJsonAsync(move, new { subcategories = 0, products = 0 }));
        await AssertStatusAsync(HttpStatusCode.Forbidden, api.PostAsJsonAsync(archive, new { subcategories = 0, products = 0 }));
        await AssertStatusAsync(HttpStatusCode.Forbidden, api.PostAsync($"{Categories}/{category}/unarchive", null));
        string refusedName = $"Refused {Guid.NewGuid():N}";
        await AssertStatusAsync(HttpStatusCode.Forbidden, api.PostAsJsonAsync(Categories, new { name = refusedName }));
        await AssertStatusAsync(HttpStatusCode.Forbidden,
            api.PutAsJsonAsync($"{Categories}/{category}/name", new { name = refusedName }));
        await AssertStatusAsync(HttpStatusCode.Forbidden, api.PostAsJsonAsync(
            $"{Categories}/{category}/products/move", new { destinationId = category, productIds = new[] { Guid.NewGuid() } }));
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        Assert.False(await db.Categories.AnyAsync(c => c.Name == refusedName || (c.Id == category && c.IsArchived)));
    }

    [Fact]
    public async Task Should_RefuseInvalidRequests_When_CallingTheApiDirectly()
    {
        int category = await AddPathAsync("Direct");
        using HttpClient api = site.Api(site.CreateAccount([StaffRoles.HeadOffice]));
        using HttpClient browser = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        string tooLong = new('a', ProductCategory.MaxNameLength + 1);

        await AssertStatusAsync(HttpStatusCode.BadRequest, api.PostAsJsonAsync(Categories, new { name = " " }));
        await AssertStatusAsync(HttpStatusCode.BadRequest, api.PostAsJsonAsync(Categories, new { name = tooLong }));
        await AssertStatusAsync(HttpStatusCode.Conflict, api.PostAsJsonAsync(Categories, new { name = "DIRECT" }));
        await AssertStatusAsync(HttpStatusCode.NotFound,
            api.PostAsJsonAsync(Categories, new { name = "Child", parentId = 999999 }));
        await AssertStatusAsync(HttpStatusCode.BadRequest,
            api.PutAsJsonAsync($"{Categories}/{category}/name", new { name = tooLong }));
        await AssertStatusAsync(HttpStatusCode.NotFound,
            api.PutAsJsonAsync($"{Categories}/999999/name", new { name = "Missing" }));
        string move = $"{Categories}/{category}/products/move";
        await AssertStatusAsync(HttpStatusCode.BadRequest, api.PostAsJsonAsync(move, new { destinationId = category }));
        await AssertStatusAsync(HttpStatusCode.BadRequest, api.PostAsJsonAsync(
            move, new { destinationId = category, productIds = new Guid[CursorPagination.MaxPageLimit + 1] }));
        await AssertStatusAsync(HttpStatusCode.BadRequest, api.PostAsJsonAsync(
            move, new { destinationId = category, productIds = new[] { Guid.NewGuid() } }));
        await AssertStatusAsync(HttpStatusCode.NotFound, api.GetAsync($"{Categories}/999999/archive"));
        await AssertStatusAsync(HttpStatusCode.NotFound,
            api.PostAsJsonAsync($"{Categories}/999999/archive", new { subcategories = 0, products = 0 }));
        await AssertStatusAsync(HttpStatusCode.NotFound, api.PostAsync($"{Categories}/999999/unarchive", null));
        await AssertStatusAsync(HttpStatusCode.NotFound, browser.GetAsync($"{Page}/{category}/archive?destinationId=999999"));
        string products = $"{Categories}/{category}/products";
        await AssertStatusAsync(HttpStatusCode.NotFound, api.GetAsync($"{Categories}/999999/products"));
        await AssertStatusAsync(HttpStatusCode.BadRequest, api.GetAsync($"{products}?after={tooLong}"));
        await AssertStatusAsync(HttpStatusCode.BadRequest, api.GetAsync($"{products}?search={tooLong}{tooLong}"));
        await AssertStatusAsync(HttpStatusCode.NotFound, api.PostAsJsonAsync(
            move, new { destinationId = 999999, productIds = new[] { Guid.NewGuid() } }));
        await AssertStatusAsync(HttpStatusCode.NotFound, api.GetAsync($"{Categories}/999999"));
        await AssertStatusAsync(HttpStatusCode.BadRequest, api.GetAsync($"{Categories}/{category}?after={tooLong}"));
        await AssertStatusAsync(HttpStatusCode.BadRequest, api.GetAsync($"{Categories}/search"));
        await AssertStatusAsync(HttpStatusCode.BadRequest, api.GetAsync($"{Categories}/search?name={tooLong}"));
        await AssertStatusAsync(HttpStatusCode.NotFound, browser.GetAsync($"{Page}/999999"));
        await AssertStatusAsync(HttpStatusCode.BadRequest, browser.GetAsync($"{Page}?search={tooLong}"));
    }

    [GeneratedRegex(@"<a href=""([^""]+)"">\s*([^<]*?)\s*<span>")]
    private static partial Regex ChildLink();

    [GeneratedRegex(@"<form method=""post""[^>]*action=""(/head-office/categories[^""?]*)""")]
    private static partial Regex AddForm();

    [GeneratedRegex(@"<form method=""post""[^>]*action=""([^""]*handler=MoveProducts[^""]*)""")]
    private static partial Regex MoveForm();

    [GeneratedRegex(@"<form method=""post""[^>]*action=""([^""]*/products/move[^""]*)""")]
    private static partial Regex ReviewForm();

    [GeneratedRegex(@"name=""ProductIds"" value=""([^""]+)"" checked=""checked""")]
    private static partial Regex TickedProduct();

    [GeneratedRegex(@"<td class=""cell-wrap""><a href=""[^""]+"">([A-Z]+-\d{3})</a></td>")]
    private static partial Regex ProductSku();

    [GeneratedRegex(@"href=""([^""]+)"">Next page</a>")]
    private static partial Regex NextPageLink();

    private static string CategoryLink(string html, string name) =>
        Assert.Single(ChildLink().Matches(html), link => link.Groups[2].Value == name).Groups[1].Value;

    private static string DestinationLink(string html, string path) =>
        Assert.Single(PlainLink().Matches(html), link => link.Groups[2].Value == path).Groups[1].Value;

    [GeneratedRegex(@"<li><a href=""([^""]+)"">(.*?)</a></li>")]
    private static partial Regex PlainLink();

    private static string FormAction(string html) => Assert.Single(AddForm().Matches(html)).Groups[1].Value;

    private async Task<Guid> FindIdAsync(string sku)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<OrderingDbContext>()
            .CatalogItems.AsNoTracking().SingleAsync(item => item.Sku == sku)).Id;
    }

    /// <summary>Adds the categories on the path that do not exist yet and returns the id of the last one.</summary>
    private async Task<int> AddPathAsync(params string[] names)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<CategoryStore>();
        int? parentId = null;
        foreach (string name in names)
        {
            CategoryPage siblings = (await store.FindAsync(parentId, null))!;
            parentId = siblings.Subcategories.SingleOrDefault(category => category.Name == name)?.Id
                       ?? (await store.AddAsync(name, parentId)).Category!.Id;
        }

        return parentId!.Value;
    }

    private async Task AddProductsAsync(int categoryId, string prefix, int count)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        db.CatalogItems.AddRange(Enumerable.Range(1, count).Select(index => new CatalogItem
        {
            Id = Guid.CreateVersion7(),
            Sku = $"{prefix}-{index:D3}",
            Name = $"{prefix} product {index}",
            UnitPrice = 1m,
            CategoryId = categoryId
        }));
        await db.SaveChangesAsync();
    }
}
