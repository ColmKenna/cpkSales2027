using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Data;
using Sales.Api.Features.Visits;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed class NotSuppliedTests(StaffSite site) : IClassFixture<StaffSite>
{
    [Fact]
    public async Task Should_ShowWhatWasNotSupplied_When_AProductIsRetiredBeforeTheCutOff()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        string key = Guid.NewGuid().ToString("N")[..8];
        Guid[] products = await site.AddProductsAsync($"{key} cream", $"{key} gel");
        int mixed = await AddPendingAsync(products), empty = await AddPendingAsync(products[1]);

        using HttpClient api = site.Api(site.CreateAccount(["Head Office User"]));
        await AssertStatusAsync(HttpStatusCode.OK,
            api.PostAsync($"/api/v1/staff/head-office/products/{products[1]}/retirement", null));
        using HttpClient browser = site.Browser(rep);
        string orders = $"/rep/locations/{location}/orders";
        Assert.Contains("It comes off the Order at the order cut-off", await ReadAsync(browser, $"{orders}/{mixed}?tab=review"));

        await PassCutOffAsync();

        using HttpClient headOffice = site.Browser(site.CreateAccount(["Head Office User"]));
        string page = await ReadAsync(headOffice, $"/head-office/orders/{mixed}");
        Assert.Contains("<h2>Accepted</h2>", page);
        Assert.Matches($@"(?s)<h2>Not supplied</h2>.*<strong>{key} gel</strong>.*<span>3 not supplied: retired</span>.*<h2>Products</h2>.*{key} cream", page);
        Assert.Matches("Total without tax: <strong>.3\\.00</strong>", page);
        string cancelled = await ReadAsync(headOffice, $"/head-office/orders/{empty}");
        Assert.Contains("<h2>Cancelled</h2>", cancelled);
        Assert.Contains("Cancelled at the order cut-off, because every product on it was Unavailable by then.", cancelled);
        Assert.Contains("3 not supplied: retired", cancelled);
        Assert.DoesNotContain("<h2>Products</h2>", cancelled);

        string saved = await ReadAsync(browser, $"{orders}/{empty}/details");
        Assert.Contains("Cancelled at the order cut-off, because every product on it was Unavailable by then.", saved);
        Assert.Matches($"(?s)<h2>Not supplied</h2>.*{key} gel.*3 not supplied: retired.*You have not told the customer yet", saved);
        Assert.DoesNotContain("<h2>Products</h2>", saved);

        // Rep home counts both Orders until the rep says that the customer knows.
        const string home = "/rep/home";
        string alert = await ReadAsync(browser, home);
        Assert.Contains("<summary>2 Orders to tell customers about</summary>", alert);
        Assert.Matches($@"(?s)<li id=""not-supplied-{mixed}"">.*?Murphy's Pharmacy.*?Accepted.*?{key} gel.*?3 not supplied: retired.*?Told them</button>", alert);
        Assert.Matches($@"(?s)<li id=""not-supplied-{empty}"">.*?Cancelled.*?{key} gel", alert);
        string told = await PostAlertAsync("Told", alert, mixed);
        Assert.Contains("<summary>1 Order to tell the customer about</summary>", told);
        Assert.Matches($@"(?s)<li id=""not-supplied-{mixed}"" class=""told"">.*?Told them at <time.*?Undo</button>", told);
        Assert.Contains("2 Orders to tell customers about", await PostAlertAsync("Undo", told, mixed));

        // The Order's own page gives the same answer, and stays after the alert is gone.
        string details = $"{orders}/{mixed}/details";
        string answered = await PostDetailsAsync("Told", await ReadAsync(browser, details));
        Assert.Matches("(?s)You told the customer:\\s+<time.*Undo</button>.*<h2>Products</h2>", answered);
        Assert.Contains("<summary>1 Order to tell the customer about</summary>", await ReadAsync(browser, home));
        Assert.Contains("Told them</button>", await PostDetailsAsync("Undo", answered));

        // Another rep has no alert, and cannot answer this one.
        using HttpClient otherRep = site.Browser(site.CreateAccount(["Field Salesperson"]));
        string otherHome = await ReadAsync(otherRep, home);
        Assert.DoesNotContain("Not supplied", otherHome);
        await AssertStatusAsync(HttpStatusCode.NotFound,
            PostAsync(otherRep, $"{home}?handler=Told", otherHome, Fields(mixed)));
        await AssertStatusAsync(HttpStatusCode.NotFound,
            PostAsync(otherRep, $"{details}?handler=Told", otherHome));

        await site.RestrictAsync(products[1]);
        string restricted = await ReadAsync(browser, home);
        Assert.Contains("Unavailable product", restricted);
        Assert.DoesNotContain($"{key} gel", restricted);
        restricted = await ReadAsync(browser, details);
        Assert.Contains("Unavailable product", restricted);
        Assert.DoesNotContain($"{key} gel", restricted);

        // A Call at the Location clears them all.
        using HttpClient repApi = site.Api(rep);
        await AssertStatusAsync(HttpStatusCode.OK, repApi.PostAsJsonAsync(
            $"/api/v1/staff/rep/locations/{location}/calls",
            new { submissionId = Guid.NewGuid(), channel = "Phone", pitchNotes = "Told them about the gel" }));
        Assert.DoesNotContain("Not supplied", await ReadAsync(browser, home));
        string settled = await ReadAsync(browser, details);
        Assert.Matches("A Call was recorded at the Location after the cut-off:\\s+<time", settled);
        Assert.DoesNotContain("Told them</button>", settled);

        // The Location's next rep can read the Order, but only the one who took it answers for it.
        await using (AsyncServiceScope scope = site.ApiServices.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<OrderingDbContext>().Calls
                .Where(call => call.LocationId == location).ExecuteDeleteAsync();
        StaffSite.Account next = site.CreateAccount(["Field Salesperson"]);
        await site.AssignAsync(location, next.Subject);
        using HttpClient nextBrowser = site.Browser(next);
        string read = await ReadAsync(nextBrowser, details);
        Assert.Contains("has not told the customer yet.", read);
        Assert.DoesNotContain("Told them</button>", read);
        await AssertStatusAsync(HttpStatusCode.NotFound, PostAsync(nextBrowser, $"{details}?handler=Told", read));

        (string, string)[] Fields(int order) => [("locationId", $"{location}"), ("orderId", $"{order}")];

        async Task<string> PostAlertAsync(string handler, string html, int order)
        {
            using HttpResponseMessage response =
                await PostAsync(browser, $"{home}?handler={handler}", html, Fields(order));
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            Assert.EndsWith($"#not-supplied-{order}", response.Headers.Location!.OriginalString);
            string shown = await ReadAsync(browser, response.Headers.Location.OriginalString.Split('#')[0]);
            Assert.Contains("<details class=\"not-supplied\" open", shown);
            return shown;
        }

        async Task<string> PostDetailsAsync(string handler, string html)
        {
            using HttpResponseMessage response = await PostAsync(browser, $"{details}?handler={handler}", html);
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            Assert.EndsWith($"{details}#not-supplied", response.Headers.Location!.OriginalString);
            return await ReadAsync(browser, details);
        }

        async Task<int> AddPendingAsync(params Guid[] ordered)
        {
            await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
            OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
            var order = new LocationOrder
            {
                LocationId = location, RepId = rep.Subject, State = LocationOrderState.Pending,
                CapturedAtUtc = DateTimeOffset.UtcNow, SubmittedAtUtc = DateTimeOffset.UtcNow,
                Lines =
                [
                    .. ordered.Select(product => new LocationOrderLine { ProductId = product, Quantity = 3, UnitPrice = 1m })
                ]
            };
            db.LocationOrders.Add(order);
            await db.SaveChangesAsync();
            return order.Id;
        }

        // Makes the orders ones from yesterday, whose cut-off has passed. Only one has anything left to accept.
        async Task PassCutOffAsync()
        {
            await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
            DateTimeOffset yesterday = DateTimeOffset.UtcNow.AddDays(-1);
            await scope.ServiceProvider.GetRequiredService<OrderingDbContext>().LocationOrders
                .Where(order => order.Id == mixed || order.Id == empty)
                .ExecuteUpdateAsync(order => order.SetProperty(o => o.SubmittedAtUtc, yesterday));
            Assert.Equal(1, await scope.ServiceProvider.GetRequiredService<OrderAcceptanceStore>().AcceptDueAsync());
        }
    }
}
