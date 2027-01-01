using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Data;
using Sales.Api.Features.Visits;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed partial class RecordDespatchTests(StaffSite site) : IClassFixture<StaffSite>
{
    private static readonly DateOnly Today = new BusinessCalendar(TimeProvider.System).Today;
    private static readonly string DayText = Today.ToString("d MMM", CultureInfo.InvariantCulture);

    [GeneratedRegex("<[^>]+>")]
    private static partial Regex Tag();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Space();

    [GeneratedRegex(@"name=""(SubmissionId|Revision|DespatchedOn|Lines\[\d+\]\.\w+)""[^>]*?value=""([^""]*)""", RegexOptions.Singleline)]
    private static partial Regex Field();

    [Fact]
    public async Task Should_ShowTheRepWhatIsOutstanding_When_TheOrderIsSentInParts()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        Guid[] products = await site.AddProductsAsync("SPF30", "SPF50");
        int order = await AddAcceptedOrderAsync(rep, location, products);
        string details = $"/head-office/orders/{order}";
        string form = $"{details}/despatch";
        using HttpClient office = site.Browser(site.CreateAccount(["Head Office User"]));
        using HttpClient reader = site.Browser(rep);
        string accepted = await ReadAsync(office, details);
        Assert.Contains($@"href=""{form}""", accepted);
        Assert.Contains(@"<dd class=""typed"">Not entered yet</dd>", accepted);
        Assert.Contains("Address: Not entered yet", await ReadAsync(office, form));
        await SetAddressAsync(location, "5 Ferrybank, Y14 X2R7");
        Assert.Contains(@"<dd class=""typed"">5 Ferrybank, Y14 X2R7</dd>", await ReadAsync(office, details));

        // Everything outstanding, today.
        string page = await ReadAsync(office, form);
        Assert.Contains("Address: 5 Ferrybank, Y14 X2R7", page);
        Dictionary<string, string> fields = FieldsOf(page);
        Assert.Equal(("36", "36"), (fields["Lines[0].Quantity"], fields["Lines[1].Quantity"]));
        Assert.Equal(Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), fields["DespatchedOn"]);

        // Too many, not a number, and a day that has not come.
        string wrong = await PostPageAsync(office, form, page, With(fields,
            ("Lines[0].Quantity", "40"), ("Lines[1].Quantity", "ten"),
            ("DespatchedOn", Today.AddDays(1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))));
        Assert.Contains("Only 36 outstanding", wrong);
        Assert.Contains("Enter a whole number, or 0 if none went", wrong);
        Assert.Contains("Enter today or an earlier date", wrong);
        Assert.Equal(("40", "ten"), (FieldsOf(wrong)["Lines[0].Quantity"], FieldsOf(wrong)["Lines[1].Quantity"]));
        Assert.Equal(fields["SubmissionId"], FieldsOf(wrong)["SubmissionId"]);
        Assert.Contains("Only 36 outstanding",
            await PostPageAsync(office, form, page, With(fields, ("Lines[0].Quantity", "40"))));
        Assert.Contains("at least one product", await PostPageAsync(
            office, form, page, With(fields, ("Lines[0].Quantity", "0"), ("Lines[1].Quantity", "0"))));
        Assert.Contains("<h2>Accepted</h2>", await ReadAsync(office, details));

        // Sent twice, as a double click does.
        (string, string)[] part = With(fields, ("Lines[0].Quantity", "24"), ("Lines[1].Quantity", "0"));
        for (int i = 0; i < 2; i++)
        {
            using HttpResponseMessage response = await PostAsync(office, form, page, part);
            Assert.Equal(details, response.Headers.Location?.OriginalString);
        }

        string partly = Text(await ReadAsync(office, details));
        Assert.Contains("Despatch recorded. Some of", partly);
        Assert.Contains($"24 despatched {DayText} · 12 outstanding", partly);
        string repPage = $"/rep/locations/{location}/orders/{order}/details";
        string seen = await ReadAsync(reader, repPage);
        Assert.Contains("<h2>Accepted, partly despatched</h2>", seen);
        Assert.Contains($"24 despatched {DayText} · 12 outstanding", Text(seen));
        foreach (string list in new[] { "/rep/home", $"/rep/locations/{location}" })
            Assert.Contains("<strong>Accepted, partly despatched</strong>", await ReadAsync(reader, list));
        Assert.Contains("· Partly despatched", Text(await ReadAsync(office, "/head-office/orders")));

        // A form that was open meanwhile shows the order instead of recording the report again.
        using HttpResponseMessage stale = await PostAsync(
            office, form, page, With(fields, ("SubmissionId", Guid.NewGuid().ToString()), ("Lines[0].Quantity", "1")));
        Assert.Equal(details, stale.Headers.Location?.OriginalString);
        Assert.Contains("This Order changed after the form opened", await ReadAsync(office, details));

        string rest = await ReadAsync(office, form);
        Assert.Equal(("12", "36"), (FieldsOf(rest)["Lines[0].Quantity"], FieldsOf(rest)["Lines[1].Quantity"]));
        using HttpResponseMessage all = await PostAsync(office, form, rest, With(FieldsOf(rest)));
        Assert.Equal(details, all.Headers.Location?.OriginalString);
        string finished = await ReadAsync(office, details);
        Assert.Contains("<h2>Accepted (all despatched)</h2>", finished);
        Assert.Contains($"36 despatched {DayText}", Text(finished));
        Assert.DoesNotContain("outstanding", finished);
        Assert.DoesNotContain(form, finished);
        Assert.Contains("<h2>Accepted (all despatched)</h2>", await ReadAsync(reader, repPage));
        using HttpResponseMessage nothingLeft = await office.GetAsync(form);
        Assert.Equal(details, nothingLeft.Headers.Location?.OriginalString);
    }

    [Fact]
    public async Task Should_RefuseTheDespatch_When_TheRequestIsNotValidOrNotFromHeadOffice()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        Guid product = Assert.Single(await site.AddProductsAsync("Refused balm"));
        int order = await AddAcceptedOrderAsync(rep, location, product);
        string path = $"/api/v1/staff/head-office/orders/{order}/despatches";
        using HttpClient anonymous = site.Api();
        using HttpClient others = site.Api(site.CreateAccount(["Sales Manager", "Field Salesperson"]));
        using HttpClient office = site.Api(site.CreateAccount(["Head Office User"]));

        await AssertStatusAsync(HttpStatusCode.Unauthorized, anonymous.PostAsJsonAsync(path, Body((product, 1))));
        await AssertStatusAsync(HttpStatusCode.Forbidden, others.PostAsJsonAsync(path, Body((product, 1))));
        await AssertStatusAsync(HttpStatusCode.BadRequest, office.PostAsJsonAsync(path, Body()));
        await AssertStatusAsync(HttpStatusCode.BadRequest, office.PostAsJsonAsync(path, Body((product, 0))));
        await AssertStatusAsync(HttpStatusCode.BadRequest, office.PostAsJsonAsync(path, Body((product, 1), (product, 1))));
        await AssertStatusAsync(HttpStatusCode.NotFound, office.PostAsJsonAsync(
            "/api/v1/staff/head-office/orders/999999/despatches", Body((product, 1))));
        using HttpResponseMessage tooMany = await office.PostAsJsonAsync(path, Body((product, 40)));
        Assert.Equal(HttpStatusCode.BadRequest, tooMany.StatusCode);
        Assert.Contains("Only 36 outstanding", await tooMany.Content.ReadAsStringAsync());
        await AssertStatusAsync(HttpStatusCode.OK, office.PostAsJsonAsync(path, Body((product, 36))));

        static object Body(params (Guid Product, int Quantity)[] lines) => new
        {
            submissionId = Guid.NewGuid(),
            revision = 0,
            despatchedOn = Today,
            lines = lines.Select(line => new { productId = line.Product, quantity = line.Quantity })
        };
    }

    private async Task<int> AddAcceptedOrderAsync(StaffSite.Account rep, int location, params Guid[] products)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var order = new LocationOrder
        {
            LocationId = location, RepId = rep.Subject, State = LocationOrderState.Accepted, CapturedAtUtc = now,
            SubmittedAtUtc = now, AcceptedAtUtc = now,
            Lines = [.. products.Select(product => new LocationOrderLine { ProductId = product, Quantity = 36, UnitPrice = 1m })]
        };
        db.LocationOrders.Add(order);
        await db.SaveChangesAsync();
        return order.Id;
    }

    private async Task SetAddressAsync(int location, string address)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<OrderingDbContext>().Locations.Where(l => l.Id == location)
            .ExecuteUpdateAsync(l => l.SetProperty(shop => shop.Address, address));
    }

    private static string Text(string html) => Space().Replace(Tag().Replace(html, ""), " ");

    private static Dictionary<string, string> FieldsOf(string html) =>
        Field().Matches(html).ToDictionary(field => field.Groups[1].Value, field => field.Groups[2].Value);

    private static (string, string)[] With(Dictionary<string, string> fields, params (string Name, string Value)[] changes)
    {
        var sent = new Dictionary<string, string>(fields);
        foreach ((string name, string value) in changes)
            sent[name] = value;
        return [.. sent.Select(field => (field.Key, field.Value))];
    }
}
