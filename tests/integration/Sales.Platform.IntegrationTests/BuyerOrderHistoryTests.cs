using System.Net;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Data;
using Sales.Api.Features.Directory;
using Sales.Api.Features.SelfService;
using Sales.Api.Features.Visits;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed partial class BuyerOrderHistoryTests(StaffSite site) : IClassFixture<StaffSite>, IAsyncLifetime
{
    [GeneratedRegex("<details")]
    private static partial Regex HistoryDetailsPattern();

    [GeneratedRegex("href=\"([^\"]*after=[^\"]*)\">Older orders")]
    private static partial Regex OlderOrdersLinkPattern();

    [GeneratedRegex(@"Order number (\d+)</a>")]
    private static partial Regex OrderNumberPattern();

    private const string History = "/customer/orders";
    private const string RepName = "Pat Field";

    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    private AsyncServiceScope _scope;
    private OrderingDbContext _db = null!;

    [GeneratedRegex("<[^>]+>")]
    private static partial Regex Tag();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Space();

    public ValueTask InitializeAsync()
    {
        _scope = site.ApiServices.CreateAsyncScope();
        _db = _scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync() => _scope.DisposeAsync();

    [Fact]
    public async Task Should_ListEveryOrderForTheLocation_When_OthersPlacedSome()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        (_, int elsewhere) = await site.AddRepAsync();
        await NameAsync(rep);
        Guid product = Assert.Single(await site.AddProductsAsync("History cream"));
        using HttpClient buyer = site.Browser();
        int mary = await buyer.InviteBuyerAsync(_db, location);
        using HttpClient other = site.Browser();
        int tom = await other.InviteBuyerAsync(_db, location, "Tom");
        Assert.Contains("There are no orders yet.", await ReadAsync(buyer, History));

        int own = await AddAsync(Order(location, null, mary, LocationOrderState.Pending, 0, (product, 2)));
        int colleagues = await AddAsync(Order(location, null, tom, LocationOrderState.Cancelled, 3, (product, 2)));
        int reps = await AddAsync(Order(location, rep.Subject, null, LocationOrderState.Accepted, 5, (product, 2)));
        int draft = await AddAsync(Order(location, null, tom, LocationOrderState.Draft, 1, (product, 2)));
        int hidden = await AddAsync(Order(elsewhere, rep.Subject, null, LocationOrderState.Accepted, 1, (product, 2)));

        Assert.Contains("Order history</a>", await ReadAsync(buyer, "/customer"));
        string html = await ReadAsync(buyer, History);
        Assert.Equal([own, colleagues, reps], NumbersIn(html));
        string text = Text(html);
        Assert.Matches($"Order number {own} Placed on [^O]* by you Waiting to be processed We process it on", text);
        Assert.Matches($"Order number {colleagues} Placed on [^O]* by Tom Cancelled", text);
        Assert.Matches($"Order number {reps} Placed on [^O]* through our rep Accepted", text);
        Assert.DoesNotContain(RepName, text);

        // One location needs no choice.
        Assert.DoesNotContain("<select", html);
        foreach (int unreadable in new[] { draft, hidden })
            await AssertStatusAsync(HttpStatusCode.NotFound, buyer.GetAsync($"{History}/{unreadable}"));
        await AssertStatusAsync(HttpStatusCode.NotFound, buyer.GetAsync($"{History}?locationId={elsewhere}"));
        await AssertStatusAsync(HttpStatusCode.NotFound, buyer.GetAsync($"{History}?after={hidden}"));
        using HttpClient nobody = site.Browser();
        await AssertStatusAsync(HttpStatusCode.Redirect, nobody.GetAsync(History));
    }

    [Fact]
    public async Task Should_SayWhatWasSentAndIsOutstanding_When_ARepsOrderIsSentInParts()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        await NameAsync(rep);
        Guid[] products = await site.AddProductsAsync("Sent cream", "Sent gel");
        LocationOrder order = Order(location, rep.Subject, null, LocationOrderState.Accepted, 2, (products[0], 10), (products[1], 6));
        LocationOrderLine lowered = order.Lines.First();
        lowered.UnitPrice = 0.8m;
        lowered.OverridePrice = 0.8m;
        lowered.PriceBeforeOverride = 1m;
        lowered.OverrideReason = "Matching a rival";
        order.Lines.Add(new LocationOrderLine
        {
            ProductId = products[0], IsFree = true, Quantity = 3, UnitPrice = 0m, GivenOn = BusinessCalendar.DayOf(Now)
        });
        int id = await AddAsync(order);
        using HttpClient buyer = site.Browser();
        await buyer.InviteBuyerAsync(_db, location);
        string nothing = Text(await ReadAsync(buyer, $"{History}/{id}"));
        Assert.Contains("10 outstanding", nothing);
        Assert.Contains("6 outstanding", nothing);

        // The free ones go last.
        await SendAsync(id, 1, (products[0], 4));
        await SendAsync(id, 0, (products[0], 8), (products[1], 6));
        string html = await ReadAsync(buyer, $"{History}/{id}");
        Assert.Contains("<h2>Partly sent</h2>", html);
        Assert.Contains("<h2>2 products</h2>", html);
        string text = Text(html);
        Assert.Matches($"4 sent {Day(1)} · 6 sent {Day(0)} Sent cream SENT CREAM 3 free of charge", text);
        Assert.Contains($"2 sent {Day(0)} · 1 outstanding", text);
        Assert.Contains($"6 sent {Day(0)}", text);
        Assert.Matches("Total without tax: .14\\.00", text);
        foreach (string secret in new[] { "Matching a rival", "Override", "instead of", RepName })
            Assert.DoesNotContain(secret, html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("name=\"quantity\"", html);
        Assert.Contains("Partly sent 1 of 2 products outstanding", Text(await ReadAsync(buyer, History)));

        await SendAsync(id, 0, (products[0], 1));
        string all = await ReadAsync(buyer, $"{History}/{id}");
        Assert.Contains("<h2>Sent</h2>", all);
        Assert.Contains("We have sent everything on this order.", all);
        Assert.DoesNotContain("outstanding", all);
    }

    [Fact]
    public async Task Should_KeepOrdersForSeveralBranchesTogether_When_NoBranchIsChosen()
    {
        (StaffSite.Account rep, int master) = await site.AddRepAsync();
        Guid product = Assert.Single(await site.AddProductsAsync("Chain cream"));
        int[] branches = await AddBranchesAsync(master, "Arklow shop", "Bray shop");
        using HttpClient buyer = site.Browser();
        int mary = await buyer.InviteBuyerAsync(_db, master);
        using HttpClient shop = site.Browser();
        await shop.InviteBuyerAsync(_db, branches[0], "Ann");
        int[] online =
        [
            await AddAsync(Order(branches[0], null, mary, LocationOrderState.Accepted, 4, (product, 2)), master, 900_001),
            await AddAsync(Order(branches[1], null, mary, LocationOrderState.Accepted, 4, (product, 2)), master, 900_001)
        ];
        int single = await AddAsync(Order(master, rep.Subject, null, LocationOrderState.Accepted, 3, (product, 2)));

        // A rep submits theirs one at a time, so another order can come between them.
        int[] reps =
        [
            await AddAsync(Order(branches[0], rep.Subject, null, LocationOrderState.Accepted, 5, (product, 2)), master, 900_002),
            await AddAsync(Order(branches[1], rep.Subject, null, LocationOrderState.Pending, 0, (product, 2)), master, 900_002)
        ];
        await SendAsync(online[1], 0, (product, 2));

        string html = await ReadAsync(buyer, History);
        Assert.Equal([.. reps, single, .. online], NumbersIn(html));
        Assert.Equal(2, HistoryDetailsPattern().Count(html));
        string text = Text(html);
        Assert.Matches("Order for 2 branches Placed on [^O]* by you · 1 accepted, 1 sent", text);
        Assert.Matches("Order for 2 branches Placed on [^O]* through our rep · 1 accepted, 1 waiting to be processed", text);

        string bray = await ReadAsync(buyer, $"{History}?locationId={branches[1]}");
        Assert.Equal([reps[1], online[1]], NumbersIn(bray));
        Assert.DoesNotContain("<details", bray);
        Assert.Contains($"value=\"{branches[1]}\" selected", bray);

        // A buyer of one branch doesn't learn that others got something too.
        string own = await ReadAsync(shop, History);
        Assert.Equal([online[0], reps[0]], NumbersIn(own));
        Assert.DoesNotContain("<details", own);
    }

    [Fact]
    public async Task Should_ContinueOnTheNextPage_When_ThereAreManyOrders()
    {
        (StaffSite.Account rep, int master) = await site.AddRepAsync();
        Guid product = Assert.Single(await site.AddProductsAsync("Paged cream"));
        int[] branches = await AddBranchesAsync(master, "Arklow shop", "Bray shop");
        using HttpClient buyer = site.Browser();
        await buyer.InviteBuyerAsync(_db, master);

        // The oldest of these were made together, and are the last entry of the first page.
        int[] together =
        [
            await AddAsync(Order(branches[0], rep.Subject, null, LocationOrderState.Accepted, 70, (product, 1)), master, 900_003),
            await AddAsync(Order(branches[1], rep.Subject, null, LocationOrderState.Accepted, 40, (product, 1)), master, 900_003)
        ];
        List<int> newer = [];
        for (int i = 1; i < BuyerOrderHistory.PageSize; i++)
            newer.Add(await AddAsync(Order(master, rep.Subject, null, LocationOrderState.Accepted, i, (product, 1))));
        int oldest = await AddAsync(Order(master, rep.Subject, null, LocationOrderState.Accepted, 60, (product, 1)));

        string first = await ReadAsync(buyer, History);
        Assert.Equal([.. newer, .. together], NumbersIn(first));
        string next = WebUtility.HtmlDecode(OlderOrdersLinkPattern().Match(first).Groups[1].Value);
        string second = await ReadAsync(buyer, next);
        Assert.Equal([oldest], NumbersIn(second));
        Assert.DoesNotContain("Older orders", second);
        Assert.Contains("Newest orders", second);
    }

    private static LocationOrder Order(int location, string? rep, int? buyer, LocationOrderState state, int daysAgo,
        params (Guid Product, int Quantity)[] lines) => new()
        {
            LocationId = location,
            RepId = rep,
            CustomerContactId = buyer,
            State = state,
            CapturedAtUtc = Now.AddDays(-daysAgo),
            SubmittedAtUtc = state == LocationOrderState.Draft ? null : Now.AddDays(-daysAgo),
            AcceptedAtUtc = state == LocationOrderState.Accepted ? Now.AddDays(-daysAgo) : null,
            Lines =
            [
                .. lines.Select(line => new LocationOrderLine { ProductId = line.Product, Quantity = line.Quantity, UnitPrice = 1m })
            ]
        };

    private async Task<int> AddAsync(LocationOrder order, int? master = null, int? together = null)
    {
        _db.LocationOrders.Add(order);
        _db.Entry(order).Property(o => o.OrderedById).CurrentValue = master;
        _db.Entry(order).Property(o => o.SplitFromId).CurrentValue = together;
        await _db.SaveChangesAsync();
        return order.Id;
    }

    private async Task SendAsync(int order, int daysAgo, params (Guid Product, decimal Quantity)[] lines)
    {
        int revision = await _db.LocationOrders.Where(o => o.Id == order).Select(o => o.Revision).SingleAsync();
        RecordDespatchResult sent = await _scope.ServiceProvider.GetRequiredService<DespatchStore>().RecordAsync(
            order, "head-office", new NewDespatch(Guid.NewGuid(), revision, BusinessCalendar.DayOf(Now).AddDays(-daysAgo),
                [.. lines.Select(line => new DespatchEntry(line.Product, line.Quantity))]));
        Assert.Equal(RecordDespatchStatus.Done, sent.Status);
    }

    private async Task<int[]> AddBranchesAsync(int master, params string[] names)
    {
        Location head = await _db.Locations.AsNoTracking().SingleAsync(l => l.Id == master);
        Location[] added =
        [
            .. names.Select(name => new Location
            {
                CustomerId = head.CustomerId, Name = name, NormalizedName = name.ToUpperInvariant(), TownId = head.TownId,
                MasterLocationId = master
            })
        ];
        _db.Locations.AddRange(added);
        await _db.SaveChangesAsync();
        return [.. added.Select(branch => branch.Id)];
    }

    /// <summary>Gives the rep a name that is not part of any other text on a page.</summary>
    private Task<int> NameAsync(StaffSite.Account rep) => _db.Reps.Where(r => r.Id == rep.Subject)
        .ExecuteUpdateAsync(r => r.SetProperty(x => x.Name, RepName));

    private static string Day(int daysAgo) => BusinessCalendar.DayOf(Now).AddDays(-daysAgo)
        .ToString("d MMM", System.Globalization.CultureInfo.InvariantCulture);

    private static int[] NumbersIn(string html) =>
        [.. OrderNumberPattern().Matches(html).Select(match => int.Parse(match.Groups[1].Value))];

    private static string Text(string html) => Space().Replace(WebUtility.HtmlDecode(Tag().Replace(html, " ")), " ");
}
