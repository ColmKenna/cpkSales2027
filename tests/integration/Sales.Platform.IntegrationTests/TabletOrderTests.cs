extern alias Tablet;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Auth;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Pricing;
using Sales.Api.Features.Visits;
using Tablet::Sales.Tablet.Core.Calls;
using Tablet::Sales.Tablet.Core.Orders;
using Tablet::Sales.Tablet.Core.Work;
using RepSnapshot = Tablet::Sales.Tablet.Core.Day.RepSnapshot;
using SnapshotLocation = Tablet::Sales.Tablet.Core.Day.SnapshotLocation;
using SnapshotOrder = Tablet::Sales.Tablet.Core.Day.SnapshotOrder;
using UsualQuantity = Tablet::Sales.Tablet.Core.Day.UsualQuantity;

namespace Sales.Platform.IntegrationTests;

/// <summary>Orders that a rep takes on a tablet. TabletPriceTests sends those with every kind of price and offer.</summary>
public sealed class TabletOrderTests(StaffSite site) : IClassFixture<StaffSite>
{
    [Fact]
    public async Task Should_KeepTheAgreedPrices_When_EverythingCostsSomethingElseByTheTimeOfTheSync()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        Guid[] products = await site.AddProductsAsync($"Balm {location}", $"Gauze {location}");
        await AllowAsync(rep, new Allowances(50m, 0));
        await SetPriceAsync(products[0], 10m);
        await SetPriceAsync(products[1], 4m);
        int promotion = await site.WithDbAsync(async db =>
        {
            int customer = await db.Locations.Where(l => l.Id == location).Select(l => l.CustomerId).SingleAsync();
            var spend = new SpendThresholdPromotion
            {
                Name = $"Spend {location}", NormalizedName = $"SPEND {location}", MinimumSpend = 50m, OrderDiscount = 5m,
                CreatedAtUtc = DateTimeOffset.UtcNow, Customers = { new PromotionCustomer { CustomerId = customer } }
            };
            db.Promotions.Add(spend);
            await db.SaveChangesAsync();
            return spend.Id;
        });
        RepSnapshot day = await site.DownloadAsync(rep);
        CapturedOrder order = day.TakeOrder(location, [new(products[0], 6m), new(products[1], 2m, 3.5m)]);
        (order.IsFlagged, order.FlagNote) = (true, " Deliver to the back door. ");
        Assert.Equal(62m, order.Agreed!.Total);

        await SetPriceAsync(products[0], 25m);
        await AllowAsync(rep, new Allowances(0m, 0));
        await site.WithDbAsync(db => db.Promotions.Where(p => p.Id == promotion)
            .ExecuteUpdateAsync(p => p.SetProperty(x => x.EndsOn, RepTablet.Today.AddDays(-1))));

        SentWork sent = await site.SendAcceptedAsync(order, rep);
        Assert.Empty(sent.Changes);
        Assert.Empty(sent.OffSaleIds);
        Assert.True(sent.CutOffAt > DateTimeOffset.UtcNow);
        Assert.Equal(sent.Id, (await site.SendAcceptedAsync(order, rep)).Id);

        LocationOrder saved = Assert.Single(await site.WithDbAsync(db =>
            db.LocationOrders.AsNoTracking().Where(o => o.LocationId == location).ToListAsync()));
        Assert.Equal((LocationOrderState.Pending, day.Id), (saved.State, saved.SnapshotId));
        Assert.Equal((true, "Deliver to the back door."), (saved.IsFlagged, saved.FlagNote));

        // The website and the next download have it at the same total.
        using HttpClient browser = site.Browser(rep);
        string page = await browser.GetStringAsync($"/rep/locations/{location}/orders/{sent.Id}/details");
        Assert.Contains("62.00", page);
        SnapshotOrder recent = Assert.Single(
            (await site.DownloadAsync(rep)).FindLocation(location)!.RecentOrders);
        Assert.Equal((sent.Id, "Pending", null, 62m), (recent.Id, recent.State, recent.TakenBy, recent.Total));
        Assert.Equal(2, recent.Lines.Length);
        Assert.Equal((5m, true, "Deliver to the back door."), (recent.OfferDiscount, recent.IsFlagged, recent.FlagNote));
        var offer = Assert.Single(recent.Offers!);
        Assert.Equal(($"Spend {location}", "On the whole Order", 5m, false), (offer.Name, offer.GetsText, offer.Discount, offer.IsPartial));
        Assert.Contains(offer.Name, page);
        var lowered = recent.Lines.Single(line => line.ProductId == products[1]).Override!;
        Assert.Equal((4m, RepTablet.Reason), (lowered.InsteadOf, lowered.Reason));
    }

    [Fact]
    public async Task Should_BringBackWhatBecameOfAnOrder_When_TheRepSyncsAgain()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        Guid[] products = await site.AddProductsAsync($"Balm {location}", $"Gauze {location}");
        RepSnapshot day = await site.DownloadAsync(rep);
        int accepted = (await site.SendAcceptedAsync(day.TakeOrder(location, [new(products[0], 6m), new(products[1], 2m)]), rep)).Id;
        int rejected = (await site.SendAcceptedAsync(day.TakeOrder(location, [new(products[0], 1m)]), rep)).Id;
        DateOnly today = RepTablet.Today;
        await using (AsyncServiceScope scope = site.ApiServices.CreateAsyncScope())
        {
            await site.WithDbAsync(db => db.LocationOrders.Where(order => order.Id == accepted).ExecuteUpdateAsync(order => order
                .SetProperty(o => o.State, LocationOrderState.Accepted).SetProperty(o => o.AcceptedAtUtc, DateTimeOffset.UtcNow)));
            await scope.ServiceProvider.GetRequiredService<DespatchStore>().RecordAsync(accepted, "office", new NewDespatch(
                Guid.NewGuid(), await RevisionOfAsync(accepted), today, [new DespatchEntry(products[0], 4m)]));
            var holds = scope.ServiceProvider.GetRequiredService<OrderHoldStore>();
            await holds.HoldAsync(rejected, "office", await RevisionOfAsync(rejected), "Check their credit");
            await holds.RejectAsync(rejected, "office", await RevisionOfAsync(rejected), "Their account is closed");
        }

        SnapshotOrder[] recent = (await site.DownloadAsync(rep)).FindLocation(location)!.RecentOrders;

        SnapshotOrder refused = recent.Single(order => order.Id == rejected);
        Assert.Equal(("Rejected", "Their account is closed"), (refused.StateName, refused.RejectionReason));
        Assert.NotNull(refused.RejectedAt);
        SnapshotOrder sent = recent.Single(order => order.Id == accepted);
        Assert.Equal("Accepted, partly despatched", sent.StateName);
        Assert.NotNull(sent.AcceptedAt);
        Assert.Equal(
            [(today, 4m)],
            sent.Lines.Single(line => line.ProductId == products[0]).Despatches.Select(despatch => (despatch.On, despatch.Quantity)));
        Assert.Empty(sent.Lines.Single(line => line.ProductId == products[1]).Despatches);

        Task<int> RevisionOfAsync(int order) =>
            site.WithDbAsync(db => db.LocationOrders.Where(o => o.Id == order).Select(o => o.Revision).SingleAsync());
    }

    [Fact]
    public async Task Should_AcceptAnOrderAndSaySo_When_TheLocationAndAProductWereTakenAwaySince()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        Guid[] products = await site.AddProductsAsync($"Balm {location}", $"Gauze {location}", $"Tea {location}");
        RepSnapshot day = await site.DownloadAsync(rep);
        CapturedOrder order = day.TakeOrder(
            location, [new(products[0], 3m), new(products[1], 2m), new(products[2], 1m)]);

        await MarkAsync(products[0], ProductAvailability.Unavailable);
        await site.RestrictAsync(products[1]);
        await site.AssignAsync(location, site.CreateAccount(["Field Salesperson"]).Subject);
        await site.WithDbAsync(db =>
        {
            db.PermanentClosures.Add(new PermanentClosure
            {
                LocationId = location, ClosedById = "office", ClosedAtUtc = DateTimeOffset.UtcNow
            });
            return db.SaveChangesAsync();
        });

        SentWork sent = await site.SendAcceptedAsync(order, rep);

        Assert.Equal(["LocationReassigned", "LocationClosed"], sent.Changes);
        Assert.All(sent.Changes, change => Assert.NotNull(SentWork.Describe(change, "Order")));
        Assert.Contains(products[0], sent.OffSaleIds);
        Assert.DoesNotContain(products[2], sent.OffSaleIds);
        Assert.Equal(3, await site.WithDbAsync(db => db.LocationOrderLines.CountAsync(line => line.OrderId == sent.Id)));
    }

    [Fact]
    public async Task Should_LinkTheOrderToItsCall_When_BothComeFromTheTablet()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        Guid product = Assert.Single(await site.AddProductsAsync($"Balm {location}"));
        RepSnapshot day = await site.DownloadAsync(rep);
        var call = new CapturedCall
        {
            Id = Guid.NewGuid(), RepId = day.RepId, SnapshotId = day.Id, LocationId = location, Location = "Shop",
            Place = "Town", StartedAt = day.TakenAt, SavedAt = DateTimeOffset.UtcNow, Channel = CapturedCall.Phone,
            PitchNotes = "Wants more"
        };
        CapturedOrder order = day.TakeOrder(location, [new(product, 3m)], call);

        int callId = (await site.SendAcceptedAsync(call, rep)).Id;
        int orderId = (await site.SendAcceptedAsync(order, rep)).Id;

        Assert.Equal(callId, await site.WithDbAsync(db =>
            db.LocationOrders.Where(o => o.Id == orderId).Select(o => o.CallId).SingleAsync()));

        // The answer to the Call was lost, so it comes again after its Order.
        Assert.Equal(callId, (await site.SendAcceptedAsync(call, rep)).Id);
        Assert.Equal(1, await site.WithDbAsync(db => db.Calls.CountAsync(c => c.LocationId == location)));
    }

    [Fact]
    public async Task Should_AcceptAnOrderAndSaySo_When_TheFreeAllowanceWasUsedInTheMeantime()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        Guid old = Assert.Single(await site.AddProductsAsync($"Balm {location}"));
        await MarkAsync(old, ProductAvailability.Discontinuing);
        await AllowAsync(rep, new Allowances(0m, 5));

        // The rep has two tablets, and neither knows of the other.
        RepSnapshot first = await site.DownloadAsync(rep), second = await site.DownloadAsync(rep);
        CapturedOrder one = first.TakeOrder(location, [new(old, 3m, IsFree: true)]);
        CapturedOrder two = second.TakeOrder(location, [new(old, 4m, IsFree: true)]);

        Assert.Empty((await site.SendAcceptedAsync(one, rep)).Changes);
        Assert.Equal(2m, (await site.DownloadAsync(rep)).Pricing.FreeRemaining);
        string change = Assert.Single((await site.SendAcceptedAsync(two, rep)).Changes);
        Assert.Equal("OverFreeAllowance", change);
        Assert.NotNull(SentWork.Describe(change, "Order"));
        Assert.Equal(0m, (await site.DownloadAsync(rep)).Pricing.FreeRemaining);
    }

    [Fact]
    public async Task Should_DownloadWhatAnOrderNeeds_When_TheLocationOrderedBefore()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        Guid[] products = await site.AddProductsAsync($"Balm {location}", $"New balm {location}", $"Tea {location}");
        await site.WithDbAsync(db =>
        {
            db.ProductReplacements.Add(new ProductReplacement { ProductId = products[0], ReplacementId = products[1] });
            return db.SaveChangesAsync();
        });
        RepSnapshot day = await site.DownloadAsync(rep);
        Assert.Empty(day.FindReplacements(products[0]));
        foreach (decimal quantity in new[] { 4m, 6m })
            await site.SendAcceptedAsync(
                day.TakeOrder(location, [new(products[1], quantity), new(products[2], quantity)]), rep);
        await site.SendAcceptedAsync(day.TakeOrder(location, [new(products[1], 1m)]), rep);
        await MarkAsync(products[0], ProductAvailability.Unavailable);

        RepSnapshot next = await site.DownloadAsync(rep);
        SnapshotLocation shop = next.FindLocation(location)!;

        Assert.Equal(products[1], Assert.Single(next.FindReplacements(products[0])).Id);
        Assert.Equal([1m, 12m, 8m], shop.RecentOrders.Select(order => order.Lines.Sum(line => line.Quantity)));
        Assert.Equal(
            [new UsualQuantity(products[1], "Each", 4m), new UsualQuantity(products[2], "Each", 5m)],
            shop.Usual.OrderBy(usual => usual.Quantity));

        // An Order that has the Replacement says what it is there for.
        CapturedOrder order = next.TakeOrder(location, [new(products[1], 2m)]);
        order.Replace(products[0], products[1]);
        int id = (await site.SendAcceptedAsync(order, rep)).Id;
        OrderReplacement replaced = Assert.Single(await site.WithDbAsync(db =>
            db.OrderReplacements.AsNoTracking().Where(link => link.OrderId == id).ToListAsync()));
        Assert.Equal((products[0], products[1]), (replaced.ProductId, replaced.ReplacementId));
    }

    [Fact]
    public async Task Should_NotSaveAnOrder_When_TheServerCannotAcceptIt()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        (StaffSite.Account other, int elsewhere) = await site.AddRepAsync();
        Guid[] products = await site.AddProductsAsync($"Balm {location}", $"Secret {location}");
        RepSnapshot unrestricted = await site.DownloadAsync(rep);
        await site.RestrictAsync(products[1]);
        RepSnapshot day = await site.DownloadAsync(rep);

        // A total that does not follow from the rep's own snapshot is a fault of the app.
        CapturedOrder cheap = Take();
        cheap.Agreed = cheap.Agreed! with { Lines = [cheap.Agreed.Lines[0] with { UnitPrice = 0.5m }] };
        await RefuseAsync(cheap, rep);
        CapturedOrder discounted = Take();
        discounted.Agreed = discounted.Agreed! with { Offers = [new AgreedOffer(1, "Made up", null, 1m, 1m)] };
        await RefuseAsync(discounted, rep);
        CapturedOrder hidden = unrestricted.TakeOrder(location, [new(products[1], 1m)]);
        hidden.SnapshotId = day.Id;
        await RefuseAsync(hidden, rep);

        CapturedOrder unknown = Take();
        unknown.SnapshotId = Guid.NewGuid();
        await RefuseAsync(unknown, rep);
        await RefuseAsync(Take(), other);
        Assert.Equal(
            UploadStatus.NotAllowed, (await site.SendAsync(Take(), site.CreateAccount(["Sales Manager"]))).Status);
        Assert.Equal(0, await site.WithDbAsync(db => db.LocationOrders.CountAsync(o =>
            o.LocationId == location || o.LocationId == elsewhere)));

        // Being refused does not use up its id, so the rep can correct the same Order and send it again.
        cheap.Agreed = Take().Agreed;
        await site.SendAcceptedAsync(cheap, rep);

        CapturedOrder Take() => day.TakeOrder(location, [new(products[0], 3m)]);

        async Task RefuseAsync(CapturedOrder order, StaffSite.Account account) =>
            Assert.Equal(UploadStatus.Refused, (await site.SendAsync(order, account)).Status);
    }

    [Fact]
    public async Task Should_ClampPastMonthCapturedTimestamp_When_CheckingFreeAllowanceAndMonthlyAccounting()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        Guid old = Assert.Single(await site.AddProductsAsync($"Balm {location}"));
        await MarkAsync(old, ProductAvailability.Discontinuing);
        await AllowAsync(rep, new Allowances(0m, 2));

        RepSnapshot initial = await site.DownloadAsync(rep);
        CapturedOrder backdated = initial.TakeOrder(location, [new(old, 2m, IsFree: true)]);
        backdated.PricedAt = initial.TakenAt.AddMonths(-1);
        SentWork saved = await site.SendAcceptedAsync(backdated, rep);

        DateTimeOffset snapshotTakenAtUtc = await site.WithDbAsync(db =>
            db.RepSnapshots.Where(s => s.Id == initial.Id).Select(s => s.TakenAtUtc).SingleAsync());
        DateOnly? givenOn = await site.WithDbAsync(db =>
            db.LocationOrderLines.Where(line => line.OrderId == saved.Id && line.IsFree)
                .Select(line => line.GivenOn)
                .SingleAsync());
        Assert.Equal<DateOnly?>(BusinessCalendar.DayOf(snapshotTakenAtUtc), givenOn);

        RepSnapshot exhausted = await site.DownloadAsync(rep);
        Assert.Equal(0m, exhausted.Pricing.FreeRemaining);

        // Sending a past-month timestamp against a snapshot with no free allowance left must be refused.
        CapturedOrder bypass = initial.TakeOrder(location, [new(old, 1m, IsFree: true)]);
        bypass.SnapshotId = exhausted.Id;
        bypass.PricedAt = exhausted.TakenAt.AddMonths(-1);
        Assert.Equal(UploadStatus.Refused, (await site.SendAsync(bypass, rep)).Status);
        Assert.Equal(1, await site.WithDbAsync(db => db.LocationOrders.CountAsync(o => o.LocationId == location)));
    }

    [Fact]
    public async Task Should_RejectEarlyFuturePromotion_While_AllowingLegitimatePostMidnightOrder()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        Guid product = Assert.Single(await site.AddProductsAsync($"Balm {location}"));
        await SetPriceAsync(product, 10m);
        DateOnly today = RepTablet.Today;
        DateOnly tomorrow = today.AddDays(1);
        await site.WithDbAsync(async db =>
        {
            int customer = await db.Locations.Where(l => l.Id == location).Select(l => l.CustomerId).SingleAsync();
            db.Promotions.AddRange(
                new SpendThresholdPromotion
                {
                    Name = $"Starts tomorrow {location}",
                    NormalizedName = $"STARTS TOMORROW {location}",
                    StartsOn = tomorrow,
                    MinimumSpend = 50m,
                    OrderDiscount = 5m,
                    CreatedAtUtc = DateTimeOffset.UtcNow,
                    Customers = { new PromotionCustomer { CustomerId = customer } }
                },
                new SpendThresholdPromotion
                {
                    Name = $"Starts today {location}",
                    NormalizedName = $"STARTS TODAY {location}",
                    StartsOn = today,
                    MinimumSpend = 50m,
                    OrderDiscount = 3m,
                    CreatedAtUtc = DateTimeOffset.UtcNow,
                    Customers = { new PromotionCustomer { CustomerId = customer } }
                });
            await db.SaveChangesAsync();
            return 0;
        });

        RepSnapshot day = await site.DownloadAsync(rep);

        // Claiming tomorrow's promotion with a future timestamp before midnight must be refused.
        CapturedOrder early = day.TakeOrder(location, [new(product, 6m)], on: tomorrow);
        early.PricedAt = BusinessCalendar.At(tomorrow, new TimeOnly(9, 0));
        Assert.Equal(55m, early.Agreed!.Total);
        Assert.Equal(UploadStatus.Refused, (await site.SendAsync(early, rep)).Status);

        // A legitimate post-midnight order taken today from yesterday's snapshot still succeeds with today's promotion.
        await site.WithDbAsync(db => db.RepSnapshots.Where(s => s.Id == day.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(
                x => x.TakenAtUtc, BusinessCalendar.At(today.AddDays(-1), new TimeOnly(22, 0)))));
        CapturedOrder afterMidnight = day.TakeOrder(location, [new(product, 6m)], on: today);
        Assert.Equal(57m, afterMidnight.Agreed!.Total);
        SentWork sent = await site.SendAcceptedAsync(afterMidnight, rep);

        SnapshotOrder recent = Assert.Single(
            (await site.DownloadAsync(rep)).FindLocation(location)!.RecentOrders);
        Assert.Equal((sent.Id, 57m), (recent.Id, recent.Total));
    }

    private Task<int> SetPriceAsync(Guid product, decimal price) => site.WithDbAsync(db =>
        db.CatalogItems.Where(item => item.Id == product)
            .ExecuteUpdateAsync(item => item.SetProperty(i => i.UnitPrice, price)));

    private Task<int> MarkAsync(Guid product, ProductAvailability availability) => site.WithDbAsync(db =>
        db.CatalogItems.Where(item => item.Id == product)
            .ExecuteUpdateAsync(item => item.SetProperty(i => i.MarkedAs, availability)));

    private async Task AllowAsync(StaffSite.Account rep, Allowances allowances)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<RepAllowanceStore>()
            .SetAsync(new StaffMember(rep.Subject, "Rep", null), allowances);
    }
}
