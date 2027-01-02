using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Sales.Api;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Pricing;
using Sales.Api.Features.Visits;

namespace Sales.Platform.IntegrationTests.SqlServer;

/// <summary>Covers prices, price tiers and promotions, on SQL Server.</summary>
public sealed class PricingSqlServerTests(OrderingSqlServer sqlServer) : OrderingSqlServerTestBase(sqlServer)
{
    [Fact]
    public async Task Should_KeepHistoryInStepWithThePrice_When_ChangesRace()
    {
        await MigrateAsync();
        await using OrderingDbContext db = CreateContext();
        Guid product = (await new CatalogStore(db, TimeProvider.System).TryAddAsync("SUN-200", "SPF30", 12m)).Item!.Id;
        const int rivalCount = 8;

        ChangeBasePriceResult[] results = await Task.WhenAll(Enumerable.Range(1, rivalCount).Select(async rival =>
        {
            await using OrderingDbContext own = CreateContext();
            return await new ProductStore(own, TimeProvider.System)
                .ChangeBasePriceAsync(product, 12m + rival, replacesPrice: 12m);
        }));

        ChangeBasePriceResult winner = Assert.Single(results, result => result.Status == ChangeBasePriceStatus.Changed);
        Assert.Equal(
            rivalCount - 1, results.Count(result => result.Status == ChangeBasePriceStatus.CurrentPriceChanged));
        ProductRecord saved = (await new ProductStore(db, TimeProvider.System).FindAsync(product))!;
        Assert.Equal(winner.Item, saved.Item);
        Assert.Equal([winner.Item!.UnitPrice, 12m], saved.Prices.Select(entry => entry.Price));
    }

    [Fact]
    public async Task Should_KeepTheFirstPrice_When_AnotherIsSavedAtTheSameInstant()
    {
        await MigrateAsync();
        await using OrderingDbContext other = CreateContext();
        Guid product = (await new CatalogStore(other, TimeProvider.System).TryAddAsync("SUN-200", "SPF30", 12m)).Item!.Id;
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow.AddMinutes(1));
        await using var db = new OrderingDbContext(new DbContextOptionsBuilder<OrderingDbContext>()
            .UseSqlServer(_connectionString)
            .AddInterceptors(new BeforeSaveInterceptor(
                () => new ProductStore(other, clock).ChangeBasePriceAsync(product, 13m, replacesPrice: 12m)))
            .Options);

        ChangeBasePriceResult late = await new ProductStore(db, clock).ChangeBasePriceAsync(product, 14m, replacesPrice: 12m);

        Assert.Equal(ChangeBasePriceStatus.CurrentPriceChanged, late.Status);
        ProductRecord saved = (await new ProductStore(other, clock).FindAsync(product))!;
        Assert.Equal([13m, 12m], saved.Prices.Select(entry => entry.Price));
    }

    [Fact]
    public async Task Should_KeepOnePricePerDayAndCatchUp_When_PricesAreScheduled()
    {
        await MigrateAsync();
        await using OrderingDbContext db = CreateContext();
        Guid product = (await new CatalogStore(db, TimeProvider.System).TryAddAsync("SUN-200", "SPF30", 12m)).Item!.Id;
        var day = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(30));

        SchedulePriceStatus[] rivals = await Task.WhenAll(Enumerable.Range(1, 6).Select(async rival =>
        {
            await using OrderingDbContext own = CreateContext();
            return await new ProductStore(own, TimeProvider.System).SchedulePriceAsync(product, 12m + rival, day);
        }));

        Assert.Single(rivals, SchedulePriceStatus.Scheduled);
        Assert.Equal(5, rivals.Count(status => status == SchedulePriceStatus.DuplicateDate));
        decimal scheduled = Assert.Single(
            (await new ProductStore(db, TimeProvider.System).FindAsync(product))!.ScheduledPrices).Price;

        // Several servers start the same price at once.
        var due = new FakeTimeProvider(DateTimeOffset.UtcNow.AddDays(31));
        await Task.WhenAll(Enumerable.Range(0, 4).Select(async _ =>
        {
            await using OrderingDbContext own = CreateContext();
            await new ProductStore(own, due).StartDuePricesAsync();
        }));
        ProductRecord started = (await new ProductStore(db, TimeProvider.System).FindAsync(product))!;
        Assert.Equal((scheduled, 0), (started.Item.UnitPrice, started.ScheduledPrices.Count));
        Assert.Equal([scheduled, 12m], started.Prices.Select(entry => entry.Price));

        // An application that was stopped when the day began catches up when it starts.
        Guid late = (await new CatalogStore(db, TimeProvider.System).TryAddAsync("SUN-300", "SPF50", 15m)).Item!.Id;
        var lastWeek = new FakeTimeProvider(DateTimeOffset.UtcNow.AddDays(-7));
        await new ProductStore(db, lastWeek).SchedulePriceAsync(
            late, 16m, DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-3)));
        await using WebApplicationFactory<SalesApiEntryPoint> factory = CreateFactory("Production");
        using HttpClient client = factory.CreateClient();
        for (int i = 0; i < 100 && await ReadPriceAsync() != 16m; i++)
            await Task.Delay(100);
        Assert.Equal(16m, await ReadPriceAsync());

        async Task<decimal> ReadPriceAsync() =>
            (await new ProductStore(db, TimeProvider.System).FindAsync(late))!.Item.UnitPrice;
    }

    [Fact]
    public async Task Should_StartEachHistoryWithTheCurrentPrice_When_ProductsPredateIt()
    {
        await using OrderingDbContext db = CreateContext();
        await db.Database.MigrateAsync("AddCategories");
        var product = Guid.NewGuid();
        await db.Database.ExecuteSqlAsync(
            $"INSERT INTO CatalogItems (Id, Sku, Name, UnitPrice) VALUES ({product}, 'OLD-1', 'Existing', 12.00)");

        await db.Database.MigrateAsync();

        var products = new ProductStore(db, new FakeTimeProvider(FixedUtcNow));
        Assert.Equal([new BasePriceEntry(12m, UnitOfMeasure.Each, null)], (await products.FindAsync(product))!.Prices);
        await products.ChangeBasePriceAsync(product, 12.50m, replacesPrice: 12m);
        Assert.Equal(
            [new BasePriceEntry(12.50m, UnitOfMeasure.Each, FixedUtcNow), new BasePriceEntry(12m, UnitOfMeasure.Each, null)],
            (await products.FindAsync(product))!.Prices);
    }

    [Fact]
    public async Task Should_StartFromTheBasePriceNow_When_AFixedPriceWasSavedBeforeDriftWasRecorded()
    {
        await using OrderingDbContext db = CreateContext();
        await db.Database.MigrateAsync("AddPriceTiers");
        Guid spf30 = Guid.NewGuid(), balm = Guid.NewGuid();
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO CatalogItems (Id, Sku, Name, UnitPrice, Unit, MinimumQuantity, QuantityStep)
            VALUES ({spf30}, 'SUN-200', 'SPF30', 10, 0, 1, 1), ({balm}, 'SUN-300', 'Balm', 5, 0, 1, 1);
            INSERT INTO PriceTiers (Name, NormalizedName, PercentOff) VALUES ('Tier A', 'TIER A', 10);
            INSERT INTO PriceTierProducts (TierId, ProductId, FixedPrice, PercentOff, Unit)
            SELECT Id, {spf30}, 9, NULL, 0 FROM PriceTiers UNION ALL SELECT Id, {balm}, NULL, 20, 0 FROM PriceTiers;
            """);

        await db.Database.MigrateAsync();

        var tiers = new PriceTierStore(db);
        int tier = Assert.Single(await tiers.ListAsync()).Id;
        PriceTierPrices saved = (await tiers.FindAsync(tier, null))!;
        Assert.Equal([10m, null], saved.Prices.Select(price => price.BasePriceWhenSet));
        Assert.Equal(0, saved.Tier.DriftedCount);
        await new ProductStore(db, TimeProvider.System).ChangeBasePriceAsync(spf30, 12m, 10m);
        Assert.Equal(1, (await tiers.FindAsync(tier, null))!.Tier.DriftedCount);
    }

    [Fact]
    public async Task Should_ReplaceNoTierPriceUnseen_When_TwoChangesRace()
    {
        await MigrateAsync();
        await using OrderingDbContext db = CreateContext();
        var tiers = new PriceTierStore(db);
        int tier = (await tiers.AddAsync("Tier A", 10m))!.Id;
        Assert.Null(await tiers.AddAsync("TIER A", null));
        var catalog = new CatalogStore(db, TimeProvider.System);
        Guid spf30 = (await catalog.TryAddAsync("SUN-200", "SPF30", 12m)).Item!.Id;
        Guid balm = (await catalog.TryAddAsync("SUN-300", "Balm", 12.35m)).Item!.Id;

        // Both saw no price, so the second one is refused whichever that is.
        ChangePriceTierStatus[] results = await Task.WhenAll(SetAsync(8.50m), SetAsync(9m));

        Assert.Equal([ChangePriceTierStatus.Saved, ChangePriceTierStatus.TermsChanged], results.Order());
        PriceTierPrices prices = (await tiers.PriceAsync(tier, [spf30, balm]))!;
        Assert.Equal(
            [results[0] == ChangePriceTierStatus.Saved ? 8.50m : 9m, 11.12m], prices.Prices.Select(p => p.Price));
        Assert.Equal(spf30, Assert.Single((await tiers.FindAsync(tier, "SUN-100"))!.Prices).Product.Id);
        Assert.Empty((await tiers.FindAsync(tier, "SUN-200"))!.Prices);

        async Task<ChangePriceTierStatus> SetAsync(decimal price)
        {
            await using var own = new OrderingDbContext(new DbContextOptionsBuilder<OrderingDbContext>()
                .UseSqlServer(_connectionString, sql => sql.EnableRetryOnFailure())
                .Options);
            return await new PriceTierStore(own).SetTermsAsync(
                tier, [new TierTermsChange(spf30, new TierTerms(price, null), UnitOfMeasure.Each, TierTerms.None)]);
        }
    }

    [Fact]
    public async Task Should_ReplaceNoCustomerTiersUnseen_When_TwoChangesRace()
    {
        await MigrateAsync();
        await using OrderingDbContext db = CreateContext();
        var geography = new GeographyStore(db);
        int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int county = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        int town = (await geography.AddAsync("Rathdrum", region, county)).Place!.Id;
        var customers = new CustomerStore(db);
        int customer = (await customers.AddAsync("Murphy Group"))!.Id;
        int shop = (await customers.AddLocationAsync(customer, "Shop", town)).Location!.Id;
        Guid spf30 = (await new CatalogStore(db, TimeProvider.System).TryAddAsync("SUN-200", "SPF30", 12m)).Item!.Id;
        var tiers = new PriceTierStore(db);
        int ten = (await tiers.AddAsync("Tier A", 10m))!.Id, twenty = (await tiers.AddAsync("Tier B", 20m))!.Id;

        // Both saw no tiers, so the second one is refused whichever that is.
        SetCustomerPriceTiersStatus[] results = await Task.WhenAll(SetAsync(ten), SetAsync(twenty));

        Assert.Equal([SetCustomerPriceTiersStatus.Saved, SetCustomerPriceTiersStatus.TiersChanged], results.Order());
        bool isFirst = results[0] == SetCustomerPriceTiersStatus.Saved;
        CustomerPriceTiers saved = (await new CustomerPriceTierStore(db, tiers).FindAsync(customer))!;
        Assert.Equal([isFirst ? ten : twenty], saved.AssignedIds);
        Assert.Equal(isFirst ? 10.80m : 9.60m, Assert.Single(saved.Sample).Customer.Price);
        Assert.Equal(saved.Sample[0].Customer.Price, Assert.Single(
            await new RepProductStore(db, TimeProvider.System).ReadAtAsync(shop, "colm", [spf30])).UnitPrice);

        async Task<SetCustomerPriceTiersStatus> SetAsync(int tier)
        {
            await using var own = new OrderingDbContext(new DbContextOptionsBuilder<OrderingDbContext>()
                .UseSqlServer(_connectionString, sql => sql.EnableRetryOnFailure())
                .Options);
            return await new CustomerPriceTierStore(own, new PriceTierStore(own)).SetAsync(customer, [tier], []);
        }
    }

    [Fact]
    public async Task Should_SaveOneQuantityBreak_When_TwoFromTheSameQuantityRace()
    {
        await MigrateAsync();
        await using OrderingDbContext db = CreateContext();
        Guid gauze = (await new CatalogStore(db, TimeProvider.System).TryAddAsync(
            "GAU-100", "Gauze", 5m, measure: new ProductMeasure(UnitOfMeasure.Metre, 0.5m, 0.25m))).Item!.Id;

        AddQuantityBreakResult[] results = await Task.WhenAll(AddAsync(4.50m), AddAsync(4.25m));

        Assert.Equal(
            [AddQuantityBreakStatus.Added, AddQuantityBreakStatus.DuplicateQuantity],
            results.Select(result => result.Status).Order());
        decimal price = results[0].Status == AddQuantityBreakStatus.Added ? 4.50m : 4.25m;
        var store = new QuantityBreakStore(db);
        Assert.Equal(price, Assert.Single(await store.ListAsync(gauze)).Price);
        RepProduct product = Assert.Single(
            await new RepProductStore(db, TimeProvider.System).ReadAsync("colm", [gauze]));
        Assert.Equal([5m, price], new[] { product.PriceAt(2.25m), product.PriceAt(2.375m) });
        Assert.True(await store.RemoveAsync(gauze, 2.375m, UnitOfMeasure.Metre));
        Assert.Empty(await store.ListAsync(gauze));

        async Task<AddQuantityBreakResult> AddAsync(decimal breakPrice)
        {
            await using OrderingDbContext own = CreateContext();
            return await new QuantityBreakStore(own).AddAsync(gauze, 2.375m, breakPrice, UnitOfMeasure.Metre);
        }
    }

    [Fact]
    public async Task Should_NeverGiveMoreFreeThanTheAllowance_When_OrdersRaceForTheLastOfIt()
    {
        await MigrateAsync();
        await using OrderingDbContext db = CreateContext();
        var geography = new GeographyStore(db);
        int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int county = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        int town = (await geography.AddAsync("Rathdrum", region, county)).Place!.Id;
        var customers = new CustomerStore(db);
        int customer = (await customers.AddAsync("Murphy Group"))!.Id;
        int location = (await customers.AddLocationAsync(customer, "Murphy's Rathdrum", town)).Location!.Id;
        var rep = new StaffMember("rep-a", "Colm", null);
        await new CoverageStore(db, geography, new RepStore(db), TimeProvider.System).AssignAsync(
            new PlaceKey(CoverageLevel.Location, location), rep, "manager", [new ExpectedMove(null, 1)]);
        await new RepAllowanceStore(db, new RepStore(db)).SetAsync(rep, new Allowances(0m, 10));
        Guid product = (await new CatalogStore(db, TimeProvider.System).TryAddAsync("PLA-1", "Plasters", 2m)).Item!.Id;
        await db.CatalogItems.Where(item => item.Id == product)
            .ExecuteUpdateAsync(item => item.SetProperty(i => i.MarkedAs, ProductAvailability.Discontinuing));

        // Four orders want 4 each, so only two can have it. Each request is sent twice, as a double click does.
        Guid[] submissions = [.. Enumerable.Range(0, 4).Select(_ => Guid.NewGuid())];
        DraftOrderResult[] results = await Task.WhenAll(submissions.Concat(submissions).Select(async submission =>
        {
            await using OrderingDbContext own = CreateContext();
            return await new DraftOrderStore(
                    own,
                    new CoverageStore(own, new GeographyStore(own), new RepStore(own), TimeProvider.System),
                    new RepProductStore(own, TimeProvider.System),
                    TestCutOff.FarAway(),
                    TimeProvider.System)
                .StartFreeAsync(location, "rep-a", submission, new OrderEntry(product, 4m));
        }));

        Assert.Equal(4, results.Count(result => result.Status == DraftOrderStatus.Done));
        Assert.Equal(4, results.Count(result => result.Status == DraftOrderStatus.OverFreeAllowance));
        Assert.Equal(2, await db.LocationOrders.CountAsync());
        Assert.Equal(8m, await db.LocationOrderLines.SumAsync(line => line.Quantity));
    }

    [Fact]
    public async Task Should_KeepPromotionsAsTheyWere_When_BundlesAreAdded()
    {
        await using OrderingDbContext db = CreateContext();
        await db.Database.MigrateAsync("AddPromotions");
        var product = Guid.NewGuid();
        await db.Database.ExecuteSqlAsync(
            $"""
             INSERT INTO CatalogItems (Id, Sku, Name, UnitPrice, Unit, MinimumQuantity, QuantityStep, HasLeftRange, MarkedAs)
             VALUES ({product}, 'SPF-30', 'SPF30', 10, 0, 1, 1, 0, 0);
             INSERT INTO Promotions (Name, NormalizedName, TriggerProductId, TriggerQuantity, TriggerUnit, RewardProductId,
                 RewardQuantity, RewardUnit, RewardPrice, CreatedAtUtc)
             VALUES ('Summer', 'SUMMER', {product}, 10, 0, {product}, 2, 0, 0, '2026-07-01T23:30:00');
             """);

        await db.Database.MigrateAsync();

        // Its first day is the one on which it was created in Ireland, where it was past midnight.
        PromotionSummary promotion =
            Assert.Single((await new PromotionStore(db, TimeProvider.System).ListAsync()).Items).Promotion;
        Assert.Equal((new DateOnly(2026, 7, 2), null), (promotion.StartsOn, promotion.EndsOn));
        Assert.Empty(promotion.PriceTiers.Concat(promotion.Customers));
        BuyXGetYTerms terms = Assert.IsType<BuyXGetYTerms>(promotion.Terms);
        Assert.Equal(("SPF30", 10m, 2m, 0m), (terms.TriggerName, terms.TriggerQuantity, terms.RewardQuantity, terms.RewardPrice));
    }

    [Fact]
    public async Task Should_AddTheRewardOnce_When_PromotionsAndSubmissionsRace()
    {
        await MigrateAsync();
        await using OrderingDbContext db = CreateContext();
        var geography = new GeographyStore(db);
        int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int county = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        int town = (await geography.AddAsync("Rathdrum", region, county)).Place!.Id;
        var customers = new CustomerStore(db);
        int customer = (await customers.AddAsync("Murphy Group"))!.Id;
        int location = (await customers.AddLocationAsync(customer, "Murphy's Rathdrum", town)).Location!.Id;
        await new CoverageStore(db, geography, new RepStore(db), TimeProvider.System).AssignAsync(
            new PlaceKey(CoverageLevel.Location, location), new StaffMember("rep-a", "Colm", null), "manager",
            [new ExpectedMove(null, 1)]);
        var catalog = new CatalogStore(db, TimeProvider.System);
        Guid spf30 = (await catalog.TryAddAsync("SPF-30", "SPF30", 10m)).Item!.Id;
        Guid aftersun = (await catalog.TryAddAsync("AFT-1", "Aftersun", 8m)).Item!.Id;
        int range = (await new ProductRangeStore(db).CreateAsync("Suncare", new HashSet<Guid> { spf30 })).Range!.Id;

        // Two people create the same promotion, and only one of them can use its name.
        AddPromotionResult[] added = await Task.WhenAll(Enumerable.Range(0, 2).Select(async _ =>
        {
            await using OrderingDbContext own = CreateContext();
            return await new PromotionStore(own, TimeProvider.System).AddAsync(new NewPromotion(
                "Summer", null, range, 10m, UnitOfMeasure.Each, aftersun, 2m, UnitOfMeasure.Each, 0m, null));
        }));
        Assert.Equal([AddPromotionStatus.Added, AddPromotionStatus.DuplicateName], added.Select(result => result.Status).Order());
        int promotion = added.Single(result => result.Id is not null).Id!.Value;

        int order = (await Store(db).StartAsync(location, "rep-a", Guid.NewGuid(), new OrderEntry(spf30, 20m))).OrderId!.Value;
        DraftOrderResult[] submitted = await Task.WhenAll(Enumerable.Range(0, 4).Select(async _ =>
        {
            await using OrderingDbContext own = CreateContext();
            return await Store(own).SubmitAsync(
                location, "rep-a", order, [new ReviewedLine(spf30, 20m, 10m)], [new ReviewedOffer(promotion, 4m, 0m)]);
        }));

        Assert.All(submitted, result => Assert.Equal(DraftOrderStatus.Done, result.Status));
        LocationOrderLine reward = await db.LocationOrderLines.AsNoTracking().SingleAsync(line => line.IsReward);
        Assert.Equal((aftersun, 4m, 0m), (reward.ProductId, reward.Quantity, reward.UnitPrice!.Value));
        Assert.Equal(4m, (await db.LocationOrderOffers.AsNoTracking().SingleAsync()).Quantity);

        // Once it has ended, the name can be used again.
        var promotions = new PromotionStore(db, TimeProvider.System);
        Assert.True(await promotions.EndAsync(promotion));
        Assert.Equal(AddPromotionStatus.Added, (await promotions.AddAsync(new NewPromotion(
            "Summer", spf30, null, 10m, UnitOfMeasure.Each, spf30, 1m, UnitOfMeasure.Each, 5m, 1))).Status);

        // A bundle is read from the same table, and applies only to an order with all of it.
        int bundle = (await promotions.AddBundleAsync("Starter", 15m,
            [new(spf30, 1m, UnitOfMeasure.Each), new(aftersun, 1m, UnitOfMeasure.Each)])).Id!.Value;
        int second = (await Store(db).StartAsync(location, "rep-a", Guid.NewGuid(), new OrderEntry(spf30, 2m))).OrderId!.Value;
        Assert.Empty((await Store(db).ReadAsync(location, "rep-a", second)).Order!.Offers);
        await Store(db).SetLineAsync(new SetLineRequest(location, "rep-a", second, new OrderEntry(aftersun, 2m)));
        DraftOrderOffer applied = Assert.Single((await Store(db).ReadAsync(location, "rep-a", second)).Order!.Offers);
        Assert.Equal((bundle, 2m, 6m), (applied.PromotionId, applied.Quantity, applied.Discount));
        Assert.Equal(DraftOrderStatus.Done, (await Store(db).SubmitAsync(
            location, "rep-a", second, [new(spf30, 2m, 10m), new(aftersun, 2m, 8m)], [new(bundle, 2m, 6m)])).Status);

        // So is a mix and match, whose saving is shared out over the lines that it stored.
        int category = (await new CategoryStore(db).AddAsync("Suncare", null)).Category!.Id;
        await db.CatalogItems.Where(item => item.Id == spf30 || item.Id == aftersun)
            .ExecuteUpdateAsync(item => item.SetProperty(i => i.CategoryId, category));
        int mix = (await promotions.AddMixAndMatchAsync(new NewMixAndMatch("Any 3", 3, 18m, null, category, []))).Id!.Value;
        int third = (await Store(db).StartAsync(location, "rep-a", Guid.NewGuid(), new OrderEntry(aftersun, 3m))).OrderId!.Value;
        await Store(db).SetLineAsync(new SetLineRequest(location, "rep-a", third, new OrderEntry(spf30, 1m)));
        applied = Assert.Single((await Store(db).ReadAsync(location, "rep-a", third)).Order!.Offers);
        Assert.Equal((mix, 1m, 8m), (applied.PromotionId, applied.Quantity, applied.Discount));
        Assert.Equal(DraftOrderStatus.Done, (await Store(db).SubmitAsync(
            location, "rep-a", third, [new(spf30, 1m, 10m), new(aftersun, 3m, 8m)], [new(mix, 1m, 8m)])).Status);
        Assert.Equal(DraftOrderStatus.Done, (await Store(db).SetLineAsync(
            new SetLineRequest(location, "rep-a", third, new OrderEntry(spf30, 2m), LocationOrderState.Pending))).Status);
        Assert.Equal([1m, 2m], await db.Set<OfferMatch>().Select(match => match.Quantity).OrderBy(q => q).ToListAsync());

        await db.CatalogItems.Where(item => item.Id == aftersun)
            .ExecuteUpdateAsync(item => item.SetProperty(i => i.MarkedAs, ProductAvailability.Unavailable));
        var later = new FakeTimeProvider(DateTimeOffset.UtcNow.AddDays(2));
        await new OrderAcceptanceStore(db, TestCutOff.At(17, later), later).AcceptDueAsync();
        Assert.Equal(3.33m, (await db.LocationOrderOffers.AsNoTracking().SingleAsync(offer => offer.OrderId == second)).Discount);

        // 20 of the 28 that saved 10 is left.
        Assert.Equal(7.14m, (await db.LocationOrderOffers.AsNoTracking().SingleAsync(offer => offer.OrderId == third)).Discount);

        // A spend threshold is in the same table too, and needs no products.
        // It is for a tier, and a better one for another customer does not count.
        int tier = (await new PriceTierStore(db).AddAsync("Tier A", 0m))!.Id;
        db.CustomerPriceTiers.Add(new CustomerPriceTier { CustomerId = customer, TierId = tier });
        await db.SaveChangesAsync();
        int stranger = (await customers.AddAsync("Byrne Group"))!.Id;
        await promotions.AddSpendThresholdAsync("Not theirs", 20m, 5m, new NewReach(null, null, [], [stranger]));
        int threshold = (await promotions.AddSpendThresholdAsync(
            "Spend 20", 20m, 2.5m, new NewReach(null, null, [tier], []))).Id!.Value;
        Assert.Equal("Byrne Group", Assert.Single((await promotions.ReadChoicesAsync("byrne", [customer])).Found).Name);

        // A promotion that another one beats for the customers of the tier is not added until the caller has seen that.
        var toTier = new NewReach(null, DateOnly.FromDateTime(DateTime.UtcNow.AddDays(30)), [tier], []);
        PromotionOverlap overlap = Assert.Single((await promotions.AddSpendThresholdAsync("Less", 20m, 2m, toTier, [])).Overlaps!);
        Assert.Equal((threshold, 2.5m, 2m), (overlap.Promotion.Id, overlap.Saving, overlap.AddedSaving));
        overlap = Assert.Single((await promotions.AddMixAndMatchAsync(
            new NewMixAndMatch("Dearer", 3, 19m, null, category, []), toTier, [])).Overlaps!, found => found.Promotion.Id == mix);
        Assert.Equal((6m, 5m, 1, 1), (overlap.Saving, overlap.AddedSaving, overlap.Others, overlap.OthersBeaten));
        int fourth = (await Store(db).StartAsync(location, "rep-a", Guid.NewGuid(), new OrderEntry(spf30, 2m))).OrderId!.Value;
        Assert.Equal(DraftOrderStatus.Done, (await Store(db).SubmitAsync(
            location, "rep-a", fourth, [new(spf30, 2m, 10m)], [new(threshold, 1m, 2.5m)])).Status);
        LocationOrderOffer spend = Assert.Single(await SavedOffer.ReadAsync(db, fourth, TestContext.Current.CancellationToken));
        Assert.Equal((20m, 2.5m), (Assert.IsType<SpendThresholdPromotion>(spend.Promotion).MinimumSpend, spend.Discount));

        // Aftersun is retired by now, so the bundle cannot apply, and the first promotion has ended.
        Assert.Equal(
            [("Any 3", 2, null), ("Not theirs", null, null), ("Spend 20", null, null),
                ("Starter", 2, PromotionObstacleReason.ProductsUnavailable), ("Summer", (int?)1, (PromotionObstacleReason?)null)],
            (await promotions.ListAsync()).Items
                .Select(listed => (listed.Promotion.Terms.Name, listed.ProductCount, listed.Obstacle?.Reason)));
        Assert.Empty((await promotions.ListAsync(PromotionStatus.Scheduled)).Items);
        ListedPromotion ended = Assert.Single((await promotions.ListAsync(PromotionStatus.Ended)).Items);
        Assert.Equal((promotion, 2), (ended.Promotion.Id, ended.ProductCount));
        Assert.NotNull(ended.EndedEarlyOn);

        static DraftOrderStore Store(OrderingDbContext own) => new(
            own,
            new CoverageStore(own, new GeographyStore(own), new RepStore(own), TimeProvider.System),
            new RepProductStore(own, TimeProvider.System),
            TestCutOff.FarAway(),
            TimeProvider.System);
    }
}
