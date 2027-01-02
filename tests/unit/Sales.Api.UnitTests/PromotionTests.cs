using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Time.Testing;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Pricing;
using Sales.Api.Features.Visits;
using Sales.Platform.IntegrationTests;

namespace Sales.Api.UnitTests;

public sealed class PromotionTests : OrderingTestBase
{
    private const string Colm = "rep-colm";
    private const LocationOrderState Pending = LocationOrderState.Pending;
    private static readonly DateTimeOffset Start = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);

    private readonly FakeTimeProvider _clock = new(Start);
    private DraftOrderStore _store = null!;
    private PromotionStore _promotions = null!;
    private int _customer;
    private int _shop;
    private Guid _spf30;
    private Guid _spf50;
    private Guid _aftersun;

    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();
        var geography = new GeographyStore(_db);
        int town = await geography.AddTownAsync("Rathdrum");
        var customers = new CustomerStore(_db);
        _customer = (await customers.AddAsync("Murphy Group"))!.Id;
        _shop = (await customers.AddLocationAsync(_customer, "Murphy's Pharmacy", town)).Location!.Id;
        var coverage = new CoverageStore(_db, geography, new RepStore(_db), _clock);
        Assert.Equal(AssignStatus.Assigned, await coverage.AssignAsync(
            new PlaceKey(CoverageLevel.Location, _shop), new StaffMember(Colm, "Colm", null), "manager",
            [new ExpectedMove(null, 1)]));
        var catalog = new CatalogStore(_db, _clock);
        _spf30 = (await catalog.TryAddAsync("SPF-30", "SPF30", 10m)).Item!.Id;
        _spf50 = (await catalog.TryAddAsync("SPF-50", "SPF50", 12m)).Item!.Id;
        _aftersun = (await catalog.TryAddAsync("AFT-1", "Aftersun", 8m)).Item!.Id;
        _promotions = new PromotionStore(_db, _clock);
        _store = new DraftOrderStore(
            _db, coverage, new RepProductStore(_db, _clock), TestCutOff.At(17, _clock), _clock);
        await new RepAllowanceStore(_db, new RepStore(_db))
            .SetAsync(new StaffMember(Colm, "Colm", null), new Allowances(20m, 0));
    }

    [Fact]
    public async Task BuyerCannotSeeOffersWithinReachOnARepsPendingOrder()
    {
        await AddBundleAsync();
        int order = await StartAsync(1m);
        await SetAsync(order, _spf50, 1m);
        await SubmitAsync(order);
        Assert.Single((await ReadAsync(order)).WithinReach);

        OrderTaker buyer = OrderTaker.From(new CustomerAccess
        {
            ContactId = 42, LocationId = _shop, Email = "buyer@example.org", RequestedBy = Colm
        });
        DraftOrder? placed = await _store.ReadPlacedAsync(_shop, buyer, order);
        Assert.NotNull(placed);
        Assert.Empty(placed.WithinReach);
        Assert.Equal(2, placed.Lines.Count);
    }

    [Fact]
    public async Task Should_AddTheRewardAndFixItAtSubmission_When_AFreeOfferIsEarned()
    {
        int offer = await AddAsync();
        int order = await StartAsync(9m);
        Assert.Empty((await ReadAsync(order)).Offers);

        await SetAsync(order, _spf30, 25m);
        DraftOrder draft = await ReadAsync(order);
        Assert.Equal([(_spf30, 25m, 10m, false, true), (_aftersun, 4m, 0m, true, false)],
            draft.Lines.OrderBy(line => line.IsReward)
                .Select(line => (line.ProductId, line.Quantity, line.UnitPrice!.Value, line.IsReward, line.IsInOffer)));
        DraftOrderOffer earned = Assert.Single(draft.Offers);
        Assert.Equal((offer, 4m, 4m, 0m), (earned.PromotionId, earned.Earned, earned.Quantity, earned.Discount));
        Assert.Equal("Summer", earned.Terms!.Name);

        // The rep has to have seen the offer.
        ReviewedLine line = new(_spf30, 25m, 10m);
        Assert.Equal(DraftOrderStatus.Changed, await SubmitAsync(order, [line]));
        Assert.Equal(DraftOrderStatus.Changed, await SubmitAsync(order, [line], new ReviewedOffer(offer, 2m, 0m)));
        for (int i = 0; i < 2; i++)
            Assert.Equal(DraftOrderStatus.Done, await SubmitAsync(order, [line], new ReviewedOffer(offer, 4m, 0m)));
        Assert.Equal([(_spf30, 25m, false), (_aftersun, 4m, true)], await ReadStoredAsync(order));
    }

    [Fact]
    public async Task Should_SayWhichOfferUsesHowMuchOfALine_When_AnOfferApplies()
    {
        int offer = await AddAsync();
        int order = await StartAsync(25m);
        await SetAsync(order, _spf50, 1m);
        Assert.Equal([(_spf30, offer, 20m)], await ReadLineOffersAsync(order));

        // A submitted order has the same ones, whatever has ended or started since.
        await SubmitAsync(order);
        await _promotions.EndAsync(offer);
        int mix = await AddMixAsync(products: [_spf30, _spf50]);
        Assert.Equal([(_spf30, offer, 20m)], await ReadLineOffersAsync(order));

        await SetAsync(order, _spf30, 9m, Pending);
        Assert.Equal([(_spf30, mix, 8m), (_spf50, mix, 1m)], await ReadLineOffersAsync(order));
    }

    [Fact]
    public async Task Should_FindTheOffersThatADraftWouldHave_When_TheOrderIsNotStored()
    {
        await AddAsync();
        await AddMixAsync(products: [_spf30, _spf50]);
        await AddThresholdAsync(200m, 15m);
        await AddThresholdAsync(400m, 50m);
        OrderEntry[] lines = [new(_spf30, 25m), new(_spf50, 2m)];

        UnsavedOrderOffers unsaved = (await _store.FindUnsavedOffersAsync(_shop, Colm, lines))!;
        Assert.Empty(await _db.LocationOrders.ToListAsync());
        Assert.False(_db.ChangeTracker.HasChanges());
        Assert.NotEmpty(unsaved.Offers);
        Assert.NotEmpty(unsaved.WithinReach);

        int order = await StartAsync(25m);
        await SetAsync(order, _spf50, 2m);
        DraftOrder draft = await ReadAsync(order);
        Assert.Equivalent(draft.Offers, unsaved.Offers, strict: true);
        Assert.Equivalent(draft.WithinReach, unsaved.WithinReach, strict: true);
        Assert.Equal(
            await ReadLineOffersAsync(order),
            unsaved.Lines.OrderBy(line => line.ProductId != _spf30)
                .SelectMany(line => line.Offers.Select(offer => (line.ProductId, offer.PromotionId, offer.Quantity))));
    }

    [Fact]
    public async Task Should_FindNoOffersForAnOrderThatIsNotStored_When_TheRepMayNotSeeTheProductOrTheLocation()
    {
        await AddAsync();
        OrderEntry[] lines = [new(_spf30, 10m)];
        Assert.Null(await _store.FindUnsavedOffersAsync(_shop, "rep-other", lines));

        await RestrictAsync(_spf30);
        UnsavedOrderOffers hidden = (await _store.FindUnsavedOffersAsync(_shop, Colm, lines))!;
        Assert.Empty(hidden.Offers);
        Assert.Empty(hidden.WithinReach);
        Assert.Empty(hidden.Lines);
    }

    [Fact]
    public async Task Should_StillSayThatALineIsInAnOffer_When_TheProductHasLeftTheRangeThatEarnedIt()
    {
        await AddAsync(range: await AddRangeAsync(_spf30, _spf50));
        int order = await StartAsync(10m);
        await SubmitAsync(order);
        await _db.RangeProducts.Where(link => link.ProductId == _spf30).ExecuteDeleteAsync();

        DraftOrderLine line = (await ReadAsync(order)).Lines.Single(line => !line.IsReward);
        Assert.True(line.IsInOffer);
        Assert.Empty(line.Offers);
    }

    [Fact]
    public async Task Should_SucceedAgain_When_ACopyOfTheSubmissionSavesWhileTheOrderIsRead()
    {
        int offer = await AddAsync();
        int order = await StartAsync(10m);
        ReviewedLine[] lines = [new(_spf30, 10m, 10m)];
        ReviewedOffer reviewed = new(offer, 2m, 0m);

        // The order is read as a draft, and its lines once the copy has added the reward to them.
        var between = new BeforeLinesInterceptor(async () =>
            Assert.Equal(DraftOrderStatus.Done, await SubmitAsync(order, lines, reviewed)));
        await using OrderingDbContext own = _database.CreateContext(between);
        var geography = new GeographyStore(own);
        var store = new DraftOrderStore(
            own, new CoverageStore(own, geography, new RepStore(own), _clock), new RepProductStore(own, _clock),
            TestCutOff.At(17, _clock), _clock);

        Assert.Equal(DraftOrderStatus.Done, (await store.SubmitAsync(_shop, Colm, order, lines, [reviewed])).Status);
        Assert.True(between.HasRun);
        Assert.Equal([(_spf30, 10m, false), (_aftersun, 2m, true)], await ReadStoredAsync(order));
    }

    [Fact]
    public async Task Should_KeepARewardBesideThePaidLine_When_TheCustomerAlsoBuysIt()
    {
        await AddAsync();
        int order = await StartAsync(10m);
        await SetAsync(order, _aftersun, 3m);

        Assert.Equal([(_spf30, 10m, false), (_aftersun, 3m, false), (_aftersun, 2m, true)],
            (await ReadAsync(order)).Lines.OrderBy(line => line.IsReward).ThenByDescending(line => line.Quantity)
            .Select(line => (line.ProductId, line.Quantity, line.IsReward)));
        await SubmitAsync(order);
        await _store.RemoveLineAsync(_shop, Colm, order, _aftersun, Pending);
        Assert.Equal([(_spf30, 10m, false), (_aftersun, 2m, true)], await ReadStoredAsync(order));

        // The reward is not a line that the rep could be left with.
        Assert.Equal(DraftOrderStatus.LastLine,
            (await _store.RemoveLineAsync(_shop, Colm, order, _spf30, Pending)).Status);
    }

    [Fact]
    public async Task Should_FollowTheQuantity_When_ASubmittedOrderChanges()
    {
        int offer = await AddAsync();
        int order = await StartAsync(20m);
        await SubmitAsync(order);
        await _promotions.EndAsync(offer);

        // The order keeps an offer that has ended since, for the quantity that it has.
        await SetAsync(order, _spf30, 30m, Pending);
        Assert.Equal([(_spf30, 30m, false), (_aftersun, 6m, true)], await ReadStoredAsync(order));
        await MarkAsync(_aftersun, ProductAvailability.TemporarilyUnavailable);
        await SetAsync(order, _spf30, 50m, Pending);
        Assert.Equal((_aftersun, 6m, true), (await ReadStoredAsync(order))[1]);
        await SetAsync(order, _spf30, 9m, Pending);
        Assert.Equal([(_spf30, 9m, false)], await ReadStoredAsync(order));
        Assert.Empty((await ReadAsync(order)).Offers);
        Assert.False((await ReadAsync(order)).Lines[0].IsInOffer);

        // Once it is gone it does not come back.
        await SetAsync(order, _spf30, 20m, Pending);
        Assert.Single(await ReadStoredAsync(order));
    }

    [Fact]
    public async Task Should_StopAtOnce_When_HeadOfficeEndsIt()
    {
        int offer = await AddAsync();
        int order = await StartAsync(10m);
        Assert.True(await _promotions.EndAsync(offer));
        Assert.True(await _promotions.EndAsync(offer));
        Assert.False(await _promotions.EndAsync(999));

        Assert.Single((await ReadAsync(order)).Lines);
        Assert.Empty(await ListAsync());
        Assert.Equal(DraftOrderStatus.Changed,
            await SubmitAsync(order, [new(_spf30, 10m, 10m)], new ReviewedOffer(offer, 2m, 0m)));
        await AddAsync();
    }

    [Fact]
    public async Task Should_TakeItOffTheTotal_When_TheRewardHasALowerPrice()
    {
        int offer = await AddAsync(price: 5m);
        int order = await StartAsync(10m);
        DraftOrder draft = await ReadAsync(order);
        Assert.Single(draft.Lines);
        Assert.Equal((2m, 0m, 0m), (draft.Offers[0].Earned, draft.Offers[0].Quantity, draft.Offers[0].Discount));
        Assert.False(draft.Lines[0].IsInOffer);

        await SetAsync(order, _aftersun, 5m);
        draft = await ReadAsync(order);
        Assert.Equal((2m, 2m, 6m), (draft.Offers[0].Earned, draft.Offers[0].Quantity, draft.Offers[0].Discount));
        Assert.All(draft.Lines, line => Assert.True(line.IsInOffer));

        ReviewedLine[] lines = [new(_spf30, 10m, 10m), new(_aftersun, 5m, 8m)];
        Assert.Equal(DraftOrderStatus.Changed, await SubmitAsync(order, lines, new ReviewedOffer(offer, 2m, 5m)));
        Assert.Equal(DraftOrderStatus.Done, await SubmitAsync(order, lines, new ReviewedOffer(offer, 2m, 6m)));
        await SetAsync(order, _aftersun, 1m, Pending);
        LocationOrderOffer stored = await _db.LocationOrderOffers.AsNoTracking().SingleAsync();
        Assert.Equal((1m, 3m), (stored.Quantity, stored.Discount));
    }

    [Fact]
    public async Task Should_TakeNoOtherDiscount_When_AnOfferUsesTheLine()
    {
        await AddAsync();
        int order = await StartAsync(9m);
        Assert.Equal(DraftOrderStatus.Done, await OverrideAsync(order, 9m));
        await SetAsync(order, _spf30, 10m);

        DraftOrderLine line = (await ReadAsync(order)).Lines.Single(l => !l.IsReward);
        Assert.Equal((10m, true, false), (line.UnitPrice!.Value, line.IsInOffer, line.NeedsNewPrice));
        Assert.Equal(DraftOrderStatus.InOffer, await OverrideAsync(order, 8.5m));

        // Without the offer the rep's price counts again, and with it, it is gone once the order is submitted.
        await SetAsync(order, _spf30, 9m);
        Assert.Equal(9m, (await ReadAsync(order)).Lines[0].UnitPrice);
        await SetAsync(order, _spf30, 10m);
        await SubmitAsync(order);
        LocationOrderLine stored = await _db.LocationOrderLines.AsNoTracking().SingleAsync(l => !l.IsReward);
        Assert.Equal((10m, null, null), (stored.UnitPrice, stored.OverridePrice, stored.PriceBeforeOverride));
        Assert.Equal(DraftOrderStatus.InOffer, await OverrideAsync(order, 9m, Pending));
    }

    [Fact]
    public async Task Should_KeepAnAgreedPrice_When_ASubmittedLineReachesTheOffer()
    {
        await AddAsync();
        int order = await StartAsync(9m);
        await OverrideAsync(order, 9m);
        await SubmitAsync(order);

        await SetAsync(order, _spf30, 20m, Pending);

        Assert.Equal([(_spf30, 20m, false)], await ReadStoredAsync(order));
        Assert.Equal(9m, (await ReadAsync(order)).Lines[0].UnitPrice);
    }

    [Fact]
    public async Task Should_CountEverythingInTheRange_When_TheTriggerIsARange()
    {
        int range = (await new ProductRangeStore(_db)
            .CreateAsync("Suncare", new HashSet<Guid> { _spf30, _spf50 })).Range!.Id;
        await AddAsync(range: range);
        int order = await StartAsync(6m);
        await SetAsync(order, _spf50, 4m);

        DraftOrder draft = await ReadAsync(order);
        BuyXGetYTerms terms = Assert.IsType<BuyXGetYTerms>(draft.Offers[0].Terms);
        Assert.Equal(("Suncare", true), (terms.TriggerName, terms.IsRange));
        Assert.Equal(2m, draft.Lines.Single(line => line.IsReward).Quantity);

        await _db.ProductRanges.ExecuteUpdateAsync(r => r.SetProperty(x => x.IsArchived, true));
        Assert.Empty((await ReadAsync(order)).Offers);
        Assert.Equal(AddPromotionStatus.NotFound, (await _promotions.AddAsync(New("Late", range: range))).Status);
    }

    [Fact]
    public async Task Should_OfferNothing_When_TheRepCannotOrderTheReward()
    {
        await AddAsync();
        int order = await StartAsync(10m);

        await MarkAsync(_aftersun, ProductAvailability.TemporarilyUnavailable);
        Assert.Empty((await ReadAsync(order)).Offers);
        await MarkAsync(_aftersun, ProductAvailability.Active);
        Assert.Single((await ReadAsync(order)).Offers);

        // The order keeps the offer once submitted, but does not name a product that is hidden from the rep.
        await SubmitAsync(order);
        var group = new RestrictionGroup { Name = "Pharmacy", NormalizedName = "PHARMACY" };
        _db.RestrictionGroups.Add(group);
        await _db.SaveChangesAsync();
        await new ProductStore(_db, _clock).SetRestrictionGroupAsync(_aftersun, group.Id);
        Assert.Null(Assert.Single((await ReadAsync(order)).Offers).Terms);
        Assert.Empty((await ReadAsync(await StartAsync(10m))).Offers);
    }

    [Fact]
    public async Task Should_KeepTheRewardUnlessItIsAllThatIsLeft_When_TheCutOffTakesTheTriggerOff()
    {
        await AddAsync();
        int alone = await StartAsync(10m), withMore = await StartAsync(10m);
        await SetAsync(withMore, _spf50, 1m);
        await SubmitAsync(alone);
        await SubmitAsync(withMore);
        await MarkAsync(_spf30, ProductAvailability.Unavailable);
        await AcceptAsync();

        Assert.Empty(await ReadStoredAsync(alone));
        Assert.Equal(LocationOrderState.Cancelled, await ReadStateAsync(alone));
        Assert.Equal([(_aftersun, NotSuppliedReason.OnlyRewardLeft), (_spf30, NotSuppliedReason.Retired)],
            (await _db.NotSuppliedLines.AsNoTracking().Where(line => line.OrderId == alone).ToListAsync())
            .OrderByDescending(line => line.IsReward).Select(line => (line.ProductId, line.Reason)));
        Assert.Equal(LocationOrderState.Accepted, await ReadStateAsync(withMore));
        Assert.Equal([(_spf50, 1m, false), (_aftersun, 2m, true)], await ReadStoredAsync(withMore));
        Assert.Equal(withMore, (await _db.LocationOrderOffers.AsNoTracking().SingleAsync()).OrderId);
    }

    [Fact]
    public async Task Should_TakeNothingOffTheTotal_When_TheCutOffTakesTheCheaperRewardOff()
    {
        await AddAsync(price: 5m);
        int order = await StartAsync(10m);
        await SetAsync(order, _aftersun, 2m);
        await SubmitAsync(order);
        Assert.Equal(6m, (await _db.LocationOrderOffers.AsNoTracking().SingleAsync()).Discount);
        await MarkAsync(_aftersun, ProductAvailability.Unavailable);
        await AcceptAsync();

        Assert.Equal([(_spf30, 10m, false)], await ReadStoredAsync(order));
        Assert.False(await _db.LocationOrderOffers.AnyAsync());
    }

    [Fact]
    public async Task Should_SendTheRewardLast_When_TheOrderAlsoHasThePaidProduct()
    {
        await AddAsync();
        int order = await StartAsync(10m);
        await SetAsync(order, _aftersun, 3m);
        await SubmitAsync(order);
        await AcceptAsync();
        var calendar = new BusinessCalendar(_clock);
        var orders = new HeadOfficeOrderStore(_db, TestCutOff.At(17, _clock), calendar);
        HeadOfficeOrderDetails accepted = (await orders.FindAsync(order))!;
        Assert.Equal("Summer", Assert.Single(accepted.Offers).Terms!.Name);

        await new DespatchStore(_db, calendar, _clock).RecordAsync(order, "office",
            new NewDespatch(Guid.NewGuid(), accepted.Revision, calendar.Today, [new(_aftersun, 4m)]));

        Assert.Equal([(false, 3m), (true, 1m)], (await orders.FindAsync(order))!.Lines
            .Where(line => line.Despatches.Count > 0)
            .Select(line => (line.IsReward, line.Despatches.Sum(despatch => despatch.Quantity))));
    }

    [Fact]
    public async Task Should_RefuseTerms_When_TheyDoNotFitTheProducts()
    {
        await AddAsync();
        await AssertAsync(AddPromotionStatus.DuplicateName, New("SUMMER"));
        await AssertAsync(AddPromotionStatus.NotFound, New("Other") with { RewardProductId = Guid.NewGuid() });
        await AssertAsync(AddPromotionStatus.PriceNotLower, New("Other", price: 8m));
        await AssertAsync(AddPromotionStatus.QuantityNotAllowed, New("Other") with { RewardQuantity = 1.5m });
        await AssertAsync(AddPromotionStatus.UnitChanged, New("Other") with { TriggerUnit = UnitOfMeasure.Kilogram });
        await AssertAsync(AddPromotionStatus.UnitChanged, New("Other") with { RewardUnit = UnitOfMeasure.Kilogram });
        Assert.Equal("Summer", Assert.Single(await ListAsync()).Terms.Name);

        async Task AssertAsync(AddPromotionStatus expected, NewPromotion promotion) =>
            Assert.Equal(expected, (await _promotions.AddAsync(promotion)).Status);
    }

    [Fact]
    public async Task Should_ApplyTheBundlePriceAndFixIt_When_TheOrderHasEveryProduct()
    {
        int bundle = await AddBundleAsync();
        int order = await StartAsync(1m);
        await SetAsync(order, _spf50, 1m);
        Assert.Empty((await ReadAsync(order)).Offers);

        // 10 + 12 + 8 for 24.
        await SetAsync(order, _aftersun, 1m);
        DraftOrder draft = await ReadAsync(order);
        DraftOrderOffer offer = Assert.Single(draft.Offers);
        Assert.Equal((bundle, 1m, 1m, 6m), (offer.PromotionId, offer.Earned, offer.Quantity, offer.Discount));
        BundleTerms terms = Assert.IsType<BundleTerms>(offer.Terms);
        Assert.Equal(24m, terms.Price);
        Assert.Equal(["Aftersun", "SPF30", "SPF50"], terms.Items.Select(item => item.ProductName));
        Assert.All(draft.Lines, line => Assert.True(line is { IsInOffer: true, IsReward: false }));
        Assert.Equal(DraftOrderStatus.InOffer, await OverrideAsync(order, 9m));

        ReviewedLine[] lines = [new(_spf30, 1m, 10m), new(_spf50, 1m, 12m), new(_aftersun, 1m, 8m)];
        Assert.Equal(DraftOrderStatus.Changed, await SubmitAsync(order, lines));
        Assert.Equal(DraftOrderStatus.Done, await SubmitAsync(order, lines, new ReviewedOffer(bundle, 1m, 6m)));

        // A submitted order keeps it after it has ended, for as many full sets as it has.
        await _promotions.EndAsync(bundle);
        foreach (Guid product in new[] { _spf30, _spf50, _aftersun })
            await SetAsync(order, product, 2m, Pending);
        Assert.Equal((2m, 12m), await ReadStoredOfferAsync());
        Assert.Equal(3, (await ReadStoredAsync(order)).Length);
        await _store.RemoveLineAsync(_shop, Colm, order, _spf50, Pending);
        Assert.False(await _db.LocationOrderOffers.AnyAsync());
        Assert.False(await _db.LocationOrderLines.AnyAsync(line => line.IsInOffer));
    }

    [Fact]
    public async Task Should_KeepTheShareOfWhatIsLeft_When_TheCutOffTakesPartOfABundleOff()
    {
        await AddBundleAsync();
        int order = await StartBundleAsync();
        await SubmitAsync(order);
        await MarkAsync(_spf50, ProductAvailability.Unavailable);
        await AcceptAsync();

        // 18 of the 30 is left, and so is 18/30 of the 6 that the bundle saved.
        Assert.Equal((1m, 3.6m), await ReadStoredOfferAsync());
        var orders = new HeadOfficeOrderStore(_db, TestCutOff.At(17, _clock), new BusinessCalendar(_clock));
        SavedOffer saved = Assert.Single((await orders.FindAsync(order))!.Offers);
        Assert.Equal((true, 1m, 3.6m), (saved.IsPartial, saved.Quantity, saved.Discount));
    }

    [Fact]
    public async Task Should_LeaveNoDiscount_When_TheCutOffTakesTheWholeBundleOff()
    {
        await AddBundleAsync();
        int order = await StartBundleAsync();
        await SubmitAsync(order);
        foreach (Guid product in new[] { _spf30, _spf50, _aftersun })
            await MarkAsync(product, ProductAvailability.Unavailable);
        await AcceptAsync();

        Assert.Equal(LocationOrderState.Cancelled, await ReadStateAsync(order));
        Assert.False(await _db.LocationOrderOffers.AnyAsync());
    }

    [Fact]
    public async Task Should_HideTheTerms_When_TheRepMayNoLongerSeeOneProductOfABundle()
    {
        await AddBundleAsync();
        int order = await StartBundleAsync();
        await SubmitAsync(order);
        var group = new RestrictionGroup { Name = "Pharmacy", NormalizedName = "PHARMACY" };
        _db.RestrictionGroups.Add(group);
        await _db.SaveChangesAsync();
        await new ProductStore(_db, _clock).SetRestrictionGroupAsync(_spf50, group.Id);

        DraftOrderOffer offer = Assert.Single((await ReadAsync(order)).Offers);
        Assert.Equal((null, 6m), (offer.Terms, offer.Discount));
    }

    [Fact]
    public async Task Should_RefuseABundle_When_ItDoesNotFitTheProducts()
    {
        await AddAsync();
        NewBundleItem spf30 = new(_spf30, 1m, UnitOfMeasure.Each), spf50 = new(_spf50, 1m, UnitOfMeasure.Each);
        await AssertAsync(AddPromotionStatus.DuplicateName, "SUMMER", 21m, spf30, spf50);
        await AssertAsync(AddPromotionStatus.NotFound, "Other", 21m, spf30, spf50 with { ProductId = Guid.NewGuid() });
        await AssertAsync(AddPromotionStatus.PriceNotLower, "Other", 22m, spf30, spf50);
        await AssertAsync(AddPromotionStatus.QuantityNotAllowed, "Other", 21m, spf30, spf50 with { Quantity = 1.5m });
        await AssertAsync(AddPromotionStatus.UnitChanged, "Other", 21m, spf30, spf50 with { Unit = UnitOfMeasure.Litre });
        await AssertAsync(AddPromotionStatus.Added, "Other", 21.99m, spf30, spf50);
        Assert.Equal(["Other", "Summer"], (await ListAsync()).Select(promotion => promotion.Terms.Name));

        async Task AssertAsync(AddPromotionStatus expected, string name, decimal price, params NewBundleItem[] items) =>
            Assert.Equal(expected, (await _promotions.AddBundleAsync(name, price, items)).Status);
    }

    [Fact]
    public async Task Should_GiveTheMixPriceAndFixIt_When_TheOrderHasEnoughFromTheRange()
    {
        int mix = await AddMixAsync(range: await AddRangeAsync(_spf30, _spf50, _aftersun));
        int order = await StartAsync(1m);
        await SetAsync(order, _spf50, 1m);
        Assert.Empty((await ReadAsync(order)).Offers);

        // 12 + 12 + 10 for 25, and the Aftersun at 8 is left alone.
        await SetAsync(order, _aftersun, 1m);
        await SetAsync(order, _spf50, 2m);
        DraftOrder draft = await ReadAsync(order);
        DraftOrderOffer offer = Assert.Single(draft.Offers);
        Assert.Equal((mix, 1m, 1m, 9m), (offer.PromotionId, offer.Earned, offer.Quantity, offer.Discount));
        MixAndMatchTerms terms = Assert.IsType<MixAndMatchTerms>(offer.Terms);
        Assert.Equal((3, 25m, "Suncare"), (terms.Quantity, terms.Price, terms.SourceName));
        Assert.Equal([(_spf30, true), (_spf50, true), (_aftersun, false)],
            draft.Lines.OrderBy(line => line.ResolvedPrice == 8m).ThenBy(line => line.ResolvedPrice)
                .Select(line => (line.ProductId, line.IsInOffer)));
        Assert.Equal(DraftOrderStatus.InOffer, await OverrideAsync(order, 9m));
        Assert.Equal([(_spf30, mix, 1m), (_spf50, mix, 2m)], await ReadLineOffersAsync(order));
        await SubmitAsync(order);
        Assert.Equal([(_spf30, 1m), (_spf50, 2m)], await ReadMatchesAsync());
        Assert.Equal([(_spf30, mix, 1m), (_spf50, mix, 2m)], await ReadLineOffersAsync(order));

        // A submitted order keeps it after it has ended and a product has left the range, and matches again.
        await _promotions.EndAsync(mix);
        await _db.RangeProducts.Where(link => link.ProductId == _spf50).ExecuteDeleteAsync();
        await SetAsync(order, _aftersun, 4m, Pending);
        Assert.Equal((1m, 9m), await ReadStoredOfferAsync());

        // 12 + 12 + 12 and then 10 + 8 + 8.
        await SetAsync(order, _spf50, 3m, Pending);
        Assert.Equal((2m, 12m), await ReadStoredOfferAsync());
        Assert.Equal([(_spf30, 1m), (_spf50, 3m), (_aftersun, 2m)], await ReadMatchesAsync());
        await _store.RemoveLineAsync(_shop, Colm, order, _spf50, Pending);
        Assert.Equal((1m, 1m), await ReadStoredOfferAsync());
        Assert.Equal([(_spf30, 1m), (_aftersun, 2m)], await ReadMatchesAsync());
        await SetAsync(order, _aftersun, 1m, Pending);
        Assert.False(await _db.LocationOrderOffers.AnyAsync());
        Assert.Empty(await ReadMatchesAsync());
    }

    [Fact]
    public async Task Should_CountEverythingBeneathIt_When_TheMixIsFromACategory()
    {
        var categories = new CategoryStore(_db);
        int suncare = (await categories.AddAsync("Suncare", null)).Category!.Id;
        int lotions = (await categories.AddAsync("Lotions", suncare)).Category!.Id;
        int other = (await categories.AddAsync("Other", null)).Category!.Id;
        await FileAsync(_spf30, suncare);
        await FileAsync(_spf50, lotions);
        await FileAsync(_aftersun, other);
        await AddMixAsync(category: suncare);
        int order = await StartAsync(1m);
        await SetAsync(order, _aftersun, 5m);
        await SetAsync(order, _spf50, 1m);
        Assert.Empty((await ReadAsync(order)).Offers);

        await SetAsync(order, _spf30, 2m);
        DraftOrderOffer offer = Assert.Single((await ReadAsync(order)).Offers);
        Assert.Equal((7m, "Suncare"), (offer.Discount, Assert.IsType<MixAndMatchTerms>(offer.Terms).SourceName));

        await FileAsync(_spf50, other);
        Assert.Empty((await ReadAsync(order)).Offers);
        await _db.Categories.Where(category => category.Id == lotions)
            .ExecuteUpdateAsync(category => category.SetProperty(c => c.IsArchived, true));
        Assert.Equal(AddPromotionStatus.NotFound,
            (await _promotions.AddMixAndMatchAsync(NewMix("Late", category: lotions))).Status);

        Task FileAsync(Guid product, int category) => _db.CatalogItems.Where(item => item.Id == product)
            .ExecuteUpdateAsync(item => item.SetProperty(i => i.CategoryId, category));
    }

    [Fact]
    public async Task Should_NameOnlyWhatTheRepMaySee_When_TheMixListsARestrictedProduct()
    {
        await AddMixAsync(products: [_spf30, _spf50, _aftersun]);
        await RestrictAsync(_aftersun);
        int order = await StartAsync(3m);

        MixAndMatchTerms terms = Assert.IsType<MixAndMatchTerms>(Assert.Single((await ReadAsync(order)).Offers).Terms);
        Assert.Null(terms.SourceName);
        Assert.Equal(["SPF30", "SPF50"], terms.ProductNames);

        // Once the order is submitted, the rep still sees it without the product, but not when it uses a hidden one.
        await SubmitAsync(order);
        Assert.Equal(terms.ProductNames,
            Assert.IsType<MixAndMatchTerms>(Assert.Single((await ReadAsync(order)).Offers).Terms).ProductNames);
        await RestrictAsync(_spf30);
        DraftOrderOffer hidden = Assert.Single((await ReadAsync(order)).Offers);
        Assert.Equal((null, 5m), (hidden.Terms, hidden.Discount));
    }

    [Fact]
    public async Task Should_KeepTheShareOfWhatIsLeft_When_TheCutOffTakesPartOfAMixOff()
    {
        await AddMixAsync(range: await AddRangeAsync(_spf30, _spf50, _aftersun));
        int order = await StartAsync(1m), untouched = await StartAsync(1m);
        await SetAsync(order, _spf50, 2m);
        await SetAsync(order, _aftersun, 1m);
        await SetAsync(untouched, _spf50, 1m);
        await SetAsync(untouched, _aftersun, 5m);
        await SubmitAsync(order);
        await SubmitAsync(untouched);
        await MarkAsync(_spf50, ProductAvailability.Unavailable);
        await AcceptAsync();

        // 10 of the 34 is left, and so is 10/34 of the 9 that the mix saved.
        var orders = new HeadOfficeOrderStore(_db, TestCutOff.At(17, _clock), new BusinessCalendar(_clock));
        SavedOffer saved = Assert.Single((await orders.FindAsync(order))!.Offers);
        Assert.Equal((true, 1m, 2.65m), (saved.IsPartial, saved.Quantity, saved.Discount));

        // 12 + 10 + 8 saved 5, and 18 of that 30 is left.
        Assert.Equal(3m, Assert.Single((await orders.FindAsync(untouched))!.Offers).Discount);
    }

    [Fact]
    public async Task Should_KeepTheWholeSaving_When_TheCutOffTakesOnlyOtherLinesOff()
    {
        await AddMixAsync(range: await AddRangeAsync(_spf30, _spf50, _aftersun));
        int order = await StartAsync(1m);
        await SetAsync(order, _spf50, 2m);
        await SetAsync(order, _aftersun, 1m);
        await SubmitAsync(order);
        await MarkAsync(_aftersun, ProductAvailability.Unavailable);
        await AcceptAsync();

        var orders = new HeadOfficeOrderStore(_db, TestCutOff.At(17, _clock), new BusinessCalendar(_clock));
        SavedOffer saved = Assert.Single((await orders.FindAsync(order))!.Offers);
        Assert.Equal((false, 9m), (saved.IsPartial, saved.Discount));
    }

    [Fact]
    public async Task Should_RefuseAMix_When_ItDoesNotFitTheProducts()
    {
        await AddAsync();
        Guid[] both = [_spf30, _spf50];
        await AssertAsync(AddPromotionStatus.DuplicateName, NewMix("SUMMER", products: both));
        await AssertAsync(AddPromotionStatus.NotFound, NewMix("Other", products: [_spf30, Guid.NewGuid()]));
        await AssertAsync(AddPromotionStatus.NotFound, NewMix("Other", range: 999));
        await AssertAsync(AddPromotionStatus.NotFound, NewMix("Other", category: 999));
        await AssertAsync(AddPromotionStatus.PriceNotLower, NewMix("Other", products: both) with { Price = 36m });
        await AssertAsync(AddPromotionStatus.Added, NewMix("Other", products: both) with { Price = 35.99m });
        await AssertAsync(AddPromotionStatus.Added, NewMix("Empty for now", range: await AddRangeAsync()));
        await _db.CatalogItems.Where(item => item.Id == _spf50)
            .ExecuteUpdateAsync(item => item.SetProperty(i => i.Unit, UnitOfMeasure.Kilogram));
        await AssertAsync(AddPromotionStatus.UnitChanged, NewMix("Another", products: both));

        async Task AssertAsync(AddPromotionStatus expected, NewMixAndMatch mix) =>
            Assert.Equal(expected, (await _promotions.AddMixAndMatchAsync(mix)).Status);
    }

    [Fact]
    public async Task Should_CountTheSpendBeforeTheRepsDiscount_When_AThresholdIsReached()
    {
        int threshold = await AddThresholdAsync(500m, 25m);
        int order = await StartAsync(49m);
        Assert.Empty((await ReadAsync(order)).Offers);

        // 51 at 10 come to 510, and the customer pays 489.60 of that before the 25 comes off.
        await SetAsync(order, _spf30, 51m);
        Assert.Equal(DraftOrderStatus.Done, await OverrideAsync(order, 9.6m));
        DraftOrder draft = await ReadAsync(order);
        DraftOrderLine line = Assert.Single(draft.Lines);
        Assert.Equal((9.6m, 10m, false), (line.UnitPrice!.Value, line.ResolvedPrice!.Value, line.IsInOffer));
        DraftOrderOffer offer = Assert.Single(draft.Offers);
        Assert.Equal((threshold, 1m, 1m, 25m), (offer.PromotionId, offer.Earned, offer.Quantity, offer.Discount));
        Assert.Equal(new SpendThresholdTerms("Spend 500", 500m, 25m), offer.Terms);

        Assert.Equal(DraftOrderStatus.Changed, await SubmitAsync(order, [new(_spf30, 51m, 9.6m)]));
        await SubmitAsync(order);
        Assert.Equal((1m, 25m), await ReadStoredOfferAsync());
        LocationOrderLine stored = await _db.LocationOrderLines.AsNoTracking().SingleAsync();
        Assert.Equal((9.6m, 10m, false), (stored.UnitPrice!.Value, stored.PriceBeforeOverride!.Value, stored.IsInOffer));

        // A submitted order follows its lines, and keeps a promotion that has ended while it still reaches it.
        await _promotions.EndAsync(threshold);
        await SetAsync(order, _spf30, 50m, Pending);
        Assert.Equal((1m, 25m), await ReadStoredOfferAsync());
        Assert.Equal(DraftOrderStatus.Done, await OverrideAsync(order, 8m, Pending));
        Assert.Equal((1m, 25m), await ReadStoredOfferAsync());
        await SetAsync(order, _spf30, 49m, Pending);
        Assert.Empty((await ReadAsync(order)).Offers);
        await SetAsync(order, _spf30, 51m, Pending);
        Assert.Empty((await ReadAsync(order)).Offers);
    }

    [Fact]
    public async Task Should_ComeOnTopOfOtherOffers_When_TheOrderReachesTheThresholdAfterThem()
    {
        int bundle = await AddBundleAsync();
        await AddThresholdAsync(24.01m, 5m);
        int order = await StartBundleAsync();

        // The products cost 30, and 24 with the bundle.
        Assert.Equal(bundle, Assert.Single((await ReadAsync(order)).Offers).PromotionId);
        int reached = await AddThresholdAsync(24m, 2m);
        Assert.Equal([(bundle, 6m), (reached, 2m)],
            (await ReadAsync(order)).Offers.Select(offer => (offer.PromotionId, offer.Discount)));
        await SubmitAsync(order);
        Assert.Equal([(bundle, 6m), (reached, 2m)],
            (await ReadAsync(order)).Offers.Select(offer => (offer.PromotionId, offer.Discount)));
    }

    [Fact]
    public async Task Should_NotTakeOffMoreThanTheCustomerPays_When_TheRepLowersThePrice()
    {
        await AddThresholdAsync(100m, 99m);
        int order = await StartAsync(10m);
        Assert.Equal(99m, Assert.Single((await ReadAsync(order)).Offers).Discount);

        await OverrideAsync(order, 8m);
        Assert.Equal(80m, Assert.Single((await ReadAsync(order)).Offers).Discount);
        await SubmitAsync(order);
        Assert.Equal(DraftOrderStatus.Done,
            (await _store.RemoveOverrideAsync(_shop, Colm, order, _spf30, Pending)).Status);
        Assert.Equal((1m, 99m), await ReadStoredOfferAsync());
    }

    [Fact]
    public async Task Should_KeepTheShareOfWhatIsLeft_When_TheCutOffTakesTheOrderBelowTheThreshold()
    {
        await AddThresholdAsync(100m, 25m);
        int below = await StartAsync(8m), above = await StartAsync(10m), nothing = await StartAsync(1m);
        await SetAsync(below, _spf50, 5m);
        await SetAsync(above, _spf50, 5m);
        await SetAsync(nothing, _spf50, 10m);
        await _store.RemoveLineAsync(_shop, Colm, nothing, _spf30);
        Assert.Equal(DraftOrderStatus.Done, await OverrideAsync(below, 9m));
        foreach (int order in new[] { below, above, nothing })
            await SubmitAsync(order);
        await MarkAsync(_spf50, ProductAvailability.Unavailable);
        await AcceptAsync();

        // 80 of the 140 is left before the rep's discount, and so is 80/140 of the 25.
        var orders = new HeadOfficeOrderStore(_db, TestCutOff.At(17, _clock), new BusinessCalendar(_clock));
        SavedOffer saved = Assert.Single((await orders.FindAsync(below))!.Offers);
        Assert.Equal((true, 1m, 14.29m), (saved.IsPartial, saved.Quantity, saved.Discount));

        // 100 still reaches it.
        saved = Assert.Single((await orders.FindAsync(above))!.Offers);
        Assert.Equal((false, 25m), (saved.IsPartial, saved.Discount));
        Assert.Equal(LocationOrderState.Cancelled, await ReadStateAsync(nothing));
        Assert.Empty((await orders.FindAsync(nothing))!.Offers);
    }

    [Fact]
    public async Task Should_RefuseAThreshold_When_ALivePromotionHasItsName()
    {
        int offer = await AddAsync();
        Assert.Equal(AddPromotionStatus.DuplicateName,
            (await _promotions.AddSpendThresholdAsync("SUMMER", 500m, 25m)).Status);
        await _promotions.EndAsync(offer);
        Assert.Equal(AddPromotionStatus.Added, (await _promotions.AddSpendThresholdAsync("SUMMER", 500m, 25m)).Status);
    }

    [Theory]
    [InlineData("BuyXGetY")]
    [InlineData("Bundle")]
    [InlineData("MixAndMatch")]
    [InlineData("SpendThreshold")]
    public async Task Should_CountOnItsDaysForItsTier_When_ItIsScheduled(string shape)
    {
        int tier = await AddTierAsync("Tier A"), other = await AddTierAsync("Tier B");
        int offer = await AddShapeAsync(shape, "October", new NewReach(new(2027, 10, 1), new(2027, 10, 31), [tier], []));
        await AddShapeAsync(shape, "Not for them", new NewReach(new(2027, 10, 1), null, [other], []));
        int order = await StartAsync(10m);
        await SetAsync(order, _aftersun, 1m);

        // Ireland is an hour ahead of UTC on the first day, and no longer on the last one.
        var midnight = new DateTimeOffset(2027, 9, 30, 23, 0, 0, TimeSpan.Zero);
        _clock.SetUtcNow(midnight.AddSeconds(-1));
        Assert.Empty((await ReadAsync(order)).Offers);
        Assert.Empty(await ListAsync());
        Assert.Equal(2, (await ListAsync(PromotionStatus.Scheduled)).Length);
        _clock.SetUtcNow(midnight);
        Assert.Empty((await ReadAsync(order)).Offers);
        await SetTiersAsync(tier);
        Assert.Equal(offer, Assert.Single((await ReadAsync(order)).Offers).PromotionId);

        _clock.SetUtcNow(new DateTimeOffset(2027, 10, 31, 23, 59, 59, TimeSpan.Zero));
        DraftOrder draft = await ReadAsync(order);
        Assert.Equal(offer, Assert.Single(draft.Offers).PromotionId);
        int submitted = await StartAsync(10m);
        await SetAsync(submitted, _aftersun, 1m);
        await SubmitAsync(submitted);

        // The rep saw the offer just before it stopped.
        _clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Empty((await ReadAsync(order)).Offers);
        Assert.Equal(DraftOrderStatus.Changed, await SubmitAsync(
            order,
            [.. draft.Lines.Where(line => !line.IsReward)
                .Select(line => new ReviewedLine(line.ProductId, line.Quantity, line.UnitPrice!.Value))],
            [.. draft.Offers.Select(o => new ReviewedOffer(o.PromotionId, o.Quantity, o.Discount))]));
        Assert.Equal("Not for them", Assert.Single(await ListAsync()).Terms.Name);

        // A submitted order keeps it, also through a change and without the tier.
        await SetTiersAsync();
        await SetAsync(submitted, _aftersun, 2m, Pending);
        Assert.Equal(offer, Assert.Single((await ReadAsync(submitted)).Offers).PromotionId);
    }

    [Fact]
    public async Task Should_CountForThemOnly_When_ItIsForSomeCustomers()
    {
        int other = (await new CustomerStore(_db).AddAsync("Byrne Group"))!.Id;
        await _promotions.AddAsync(New("Theirs"), new NewReach(null, null, [], [other]));
        int order = await StartAsync(10m);
        Assert.Empty((await ReadAsync(order)).Offers);

        int ours = (await _promotions.AddAsync(New("Ours"), new NewReach(null, null, [], [other, _customer]))).Id!.Value;
        Assert.Equal(ours, Assert.Single((await ReadAsync(order)).Offers).PromotionId);
        PromotionSummary listed = (await ListAsync())[0];
        Assert.Equal(["Byrne Group", "Murphy Group"], listed.Customers);
        Assert.Equal((new DateOnly(2026, 12, 1), null), (listed.StartsOn, listed.EndsOn));
    }

    [Fact]
    public async Task Should_StopItsStart_When_AScheduledOneIsEnded()
    {
        int offer = (await _promotions.AddAsync(New("Later"), new NewReach(new(2026, 12, 2), null, [], []))).Id!.Value;
        Assert.Equal(AddPromotionStatus.DuplicateName, (await _promotions.AddAsync(New("later"))).Status);
        Assert.True(await _promotions.EndAsync(offer));
        Assert.Empty(await ListAsync(PromotionStatus.Scheduled));

        _clock.Advance(TimeSpan.FromDays(1));
        Assert.Empty((await ReadAsync(await StartAsync(10m))).Offers);
        Assert.Equal(AddPromotionStatus.Added, (await _promotions.AddAsync(New("Later"))).Status);
    }

    [Fact]
    public async Task Should_FreeTheName_When_TheLastDayHasPassed()
    {
        int first = (await _promotions.AddAsync(New("Summer"), new NewReach(null, new(2026, 12, 1), [], []))).Id!.Value;
        Assert.Equal(AddPromotionStatus.DuplicateName, (await _promotions.AddAsync(New("Summer"))).Status);
        _clock.Advance(TimeSpan.FromDays(3));

        // It is over already, so ending it does not change when that was.
        Assert.True(await _promotions.EndAsync(first));
        Assert.Null(await ReadEndAsync());
        Assert.Equal(AddPromotionStatus.Added, (await _promotions.AddAsync(New("Summer"))).Status);
        Assert.Equal(new DateTimeOffset(2026, 12, 2, 0, 0, 0, TimeSpan.Zero), await ReadEndAsync());

        Task<DateTimeOffset?> ReadEndAsync() =>
            _db.Promotions.Where(p => p.Id == first).Select(p => p.EndedAtUtc).SingleAsync();
    }

    [Fact]
    public async Task Should_AddNothing_When_TheTierOrCustomerDoesNotExist()
    {
        foreach (NewReach reach in new[] { new NewReach(null, null, [999], []), new NewReach(null, null, [], [_customer, 999]) })
            Assert.Equal(AddPromotionStatus.NotFound, (await _promotions.AddAsync(New("Nobody"), reach)).Status);
        Assert.Empty(await ListAsync());
    }

    [Fact]
    public async Task Should_ListEachPromotionOnce_When_SomeAreScheduledOrEnded()
    {
        foreach ((string name, int day) in new[] { ("C", 3), ("B", 2), ("Z", 1), ("Y", 1) })
            await _promotions.AddAsync(New(name), new NewReach(new(2026, 12, day), null, [], []));
        Assert.Equal(["Y", "Z"], await NamesAsync(PromotionStatus.Live));
        Assert.Equal(["B", "C"], await NamesAsync(PromotionStatus.Scheduled));
        Assert.Empty(await NamesAsync(PromotionStatus.Ended));

        await _promotions.AddAsync(New("Runs out"), new NewReach(null, new(2026, 12, 2), [], []));
        await _promotions.AddAsync(New("Name reused"), new NewReach(null, new(2026, 12, 1), [], []));
        await _promotions.EndAsync(await IdAsync("C"));
        _clock.Advance(TimeSpan.FromDays(1));
        await _promotions.AddAsync(New("Name reused"));
        await _promotions.EndAsync(await IdAsync("Z"));
        await _promotions.AddAsync(New("Stopped"), new NewReach(null, new(2026, 12, 20), [], []));
        await _promotions.EndAsync(await IdAsync("Stopped"));
        _clock.Advance(TimeSpan.FromDays(1));

        Assert.Equal(["B", "Name reused", "Y"], await NamesAsync(PromotionStatus.Live));
        Assert.Empty(await NamesAsync(PromotionStatus.Scheduled));
        DateOnly first = new(2026, 12, 1), second = new(2026, 12, 2);
        Assert.Equal(
            [("Runs out", null, false), ("Stopped", second, false), ("Z", second, false), ("Name reused", null, false), ("C", first, true)],
            (await _promotions.ListAsync(PromotionStatus.Ended)).Items
                .Select(listed => (listed.Promotion.Terms.Name, listed.EndedEarlyOn, listed.IsCancelled)));

        async Task<string[]> NamesAsync(PromotionStatus status) =>
            [.. (await ListAsync(status)).Select(promotion => promotion.Terms.Name)];

        Task<int> IdAsync(string name) => _db.Promotions.Where(p => p.Name == name).Select(p => p.Id).SingleAsync();
    }

    [Fact]
    public async Task EndedPageMergesIrishMidnightAndExplicitEndsWithTheSameCursor()
    {
        int first = (await _promotions.AddSpendThresholdAsync("Explicit", 50m, 5m)).Id!.Value;
        int second = (await _promotions.AddAsync(New("Scheduled"), new NewReach(null, new(2027, 3, 28), [], []))).Id!.Value;
        _clock.SetUtcNow(BusinessCalendar.StartOf(new DateOnly(2027, 3, 29)));
        await _promotions.EndAsync(first);
        _clock.Advance(TimeSpan.FromMinutes(1));
        int third = (await _promotions.AddSpendThresholdAsync("Later", 50m, 5m)).Id!.Value;
        await _promotions.EndAsync(third);

        Assert.Equal([third, second, first], await IdsAfterAsync(-1));
        Assert.Equal([second, first], await IdsAfterAsync(third));
        Assert.Equal([first], await IdsAfterAsync(second));
        Assert.Empty(await IdsAfterAsync(first));

        async Task<int[]> IdsAfterAsync(int id) =>
            [.. (await _promotions.ListAsync(PromotionStatus.Ended, id)).Items.Select(item => item.Promotion.Id)];
    }

    [Fact]
    public async Task Should_ListEndedOnesInPages_When_ThereAreMany()
    {
        const int limit = CursorPagination.DefaultPageLimit;
        for (int i = 0; i <= limit; i++)
        {
            await _promotions.EndAsync((await _promotions.AddSpendThresholdAsync($"Spend {i}", 50m, 5m)).Id!.Value);
            _clock.Advance(TimeSpan.FromMinutes(1));
        }

        PromotionPage page = await _promotions.ListAsync(PromotionStatus.Ended);
        Assert.Equal((limit, $"Spend {limit}", "Spend 1"),
            (page.Items.Count, page.Items[0].Promotion.Terms.Name, page.Items[^1].Promotion.Terms.Name));
        Assert.Equal(page.Items[^1].Promotion.Id, page.Next);
        page = await _promotions.ListAsync(PromotionStatus.Ended, page.Next);
        Assert.Equal(("Spend 0", null), (Assert.Single(page.Items).Promotion.Terms.Name, page.Next));
    }

    [Theory]
    [InlineData("BuyXGetY", 2, true)]
    [InlineData("Bundle", 2, true)]
    [InlineData("MixAndMatch", 2, false)] // Any 3 can be 3 of the other one.
    [InlineData("SpendThreshold", null, false)]
    public async Task Should_SayThatItCannotApply_When_AProductThatItNeedsIsUnavailable(
        string shape, int? count, bool isStopped)
    {
        await AddShapeAsync(shape, "Summer", NewReach.Everyone);
        await AddShapeAsync(shape, "Later", new NewReach(new(2026, 12, 2), null, [], []));
        int order = await StartAsync(10m);
        ListedPromotion listed = await ReadOnlyAsync();
        Assert.Equal((count, null), (listed.ProductCount, listed.Obstacle));

        foreach (ProductAvailability availability in new[] { ProductAvailability.TemporarilyUnavailable, ProductAvailability.Unavailable })
        {
            await MarkAsync(_aftersun, availability);
            foreach (PromotionStatus status in new[] { PromotionStatus.Live, PromotionStatus.Scheduled })
            {
                PromotionObstacle? obstacle = (await ReadOnlyAsync(status)).Obstacle;
                Assert.Equal(isStopped ? PromotionObstacleReason.ProductsUnavailable : null, obstacle?.Reason);
                if (obstacle is not null)
                    Assert.Equal(new ObstacleProduct(_aftersun, "Aftersun"), Assert.Single(obstacle.Products));
            }

            // Orders agree.
            Assert.Equal(!isStopped, (await ReadAsync(order)).Offers.Count > 0);
        }

        await _promotions.EndAsync(listed.Promotion.Id);
        listed = await ReadOnlyAsync(PromotionStatus.Ended);
        Assert.Equal((count, null), (listed.ProductCount, listed.Obstacle));
    }

    [Fact]
    public async Task Should_SayThatItCannotApply_When_NothingToChooseFromIsLeft()
    {
        await AddMixAsync(products: [_spf50, _aftersun]);
        await MarkAsync(_aftersun, ProductAvailability.Unavailable);
        Assert.Null((await ReadOnlyAsync()).Obstacle);

        // A mix counts only what is sold as Each.
        await SellByKilogramAsync(_spf50);
        PromotionObstacle obstacle = (await ReadOnlyAsync()).Obstacle!;
        Assert.Equal(PromotionObstacleReason.NothingAvailable, obstacle.Reason);
        Assert.Empty(obstacle.Products);
    }

    [Fact]
    public async Task Should_CountWhatIsInTheRange_When_APromotionIsOnOne()
    {
        int range = await AddRangeAsync(_spf30, _spf50);
        await AddAsync(range: range);
        ListedPromotion listed = await ReadOnlyAsync();
        Assert.Equal((3, null), (listed.ProductCount, listed.Obstacle));

        // The reward is counted once when it is in the range too.
        await new ProductRangeStore(_db).AddProductsAsync(range, new HashSet<Guid> { _aftersun });
        Assert.Equal(3, (await ReadOnlyAsync()).ProductCount);
        await SellByKilogramAsync(_spf50);
        Assert.Equal(2, (await ReadOnlyAsync()).ProductCount);

        await _db.ProductRanges.Where(r => r.Id == range)
            .ExecuteUpdateAsync(r => r.SetProperty(x => x.IsArchived, true));
        Assert.Equal(PromotionObstacleReason.RangeArchived, (await ReadOnlyAsync()).Obstacle!.Reason);
    }

    [Fact]
    public async Task Should_CountEverythingBeneathIt_When_APromotionIsOnACategory()
    {
        var categories = new CategoryStore(_db);
        int suncare = (await categories.AddAsync("Suncare", null)).Category!.Id;
        int creams = (await categories.AddAsync("Creams", suncare)).Category!.Id;
        await AddMixAsync(category: suncare);
        ListedPromotion listed = await ReadOnlyAsync();
        Assert.Equal((0, PromotionObstacleReason.NothingAvailable), (listed.ProductCount, listed.Obstacle!.Reason));

        await PutInAsync(_spf30, suncare);
        await PutInAsync(_spf50, creams);
        listed = await ReadOnlyAsync();
        Assert.Equal((2, null), (listed.ProductCount, listed.Obstacle));
        await MarkAsync(_spf30, ProductAvailability.Unavailable);
        Assert.Null((await ReadOnlyAsync()).Obstacle);
        await MarkAsync(_spf50, ProductAvailability.TemporarilyUnavailable);
        Assert.NotNull((await ReadOnlyAsync()).Obstacle);

        Task PutInAsync(Guid product, int category) => _db.CatalogItems.Where(item => item.Id == product)
            .ExecuteUpdateAsync(item => item.SetProperty(i => i.CategoryId, category));
    }

    [Fact]
    public async Task Should_SayThatItCannotApply_When_AProductIsSoldByAnotherUnit()
    {
        await AddAsync();
        await SellByKilogramAsync(_spf30);

        PromotionObstacle obstacle = (await ReadOnlyAsync()).Obstacle!;
        Assert.Equal((PromotionObstacleReason.UnitChanged, "SPF30"),
            (obstacle.Reason, Assert.Single(obstacle.Products).Name));
        int order = (await _store.StartAsync(
            _shop, Colm, Guid.NewGuid(), new OrderEntry(_spf30, 10m, UnitOfMeasure.Kilogram))).OrderId!.Value;
        Assert.Empty((await ReadAsync(order)).Offers);
    }

    [Fact]
    public async Task Should_FindCustomersThatAreNotChosenYet_When_PartOfANameIsGiven()
    {
        var customers = new CustomerStore(_db);
        for (int i = 0; i <= PromotionStore.MaxCustomersFound; i++)
            await customers.AddAsync($"Pharmacy {i:00}");
        await AddTierAsync("Tier A");

        AudienceChoices choices = await _promotions.ReadChoicesAsync(" murPHY", []);
        Assert.Equal("Murphy Group", Assert.Single(choices.Found).Name);
        Assert.Equal((false, new DateOnly(2026, 12, 1), "Tier A"),
            (choices.HasMore, choices.Today, Assert.Single(choices.PriceTiers).Name));
        choices = await _promotions.ReadChoicesAsync("ph", [_customer, 999]);
        Assert.Equal("Murphy Group", Assert.Single(choices.Chosen).Name);
        Assert.Equal((true, PromotionStore.MaxCustomersFound, "Pharmacy 00"),
            (choices.HasMore, choices.Found.Count, choices.Found[0].Name));
        choices = await _promotions.ReadChoicesAsync("%", []);
        Assert.Empty(choices.Found);
        Assert.Empty((await _promotions.ReadChoicesAsync(null, [])).Found);
    }

    [Theory]
    [InlineData(-1, null, true, false)]
    [InlineData(366, null, true, false)]
    [InlineData(365, null, false, false)]
    [InlineData(null, 0, false, false)]
    [InlineData(null, -1, false, true)]
    [InlineData(2, 1, false, true)]
    [InlineData(2, 2, false, false)]
    [InlineData(0, 800, false, true)]
    public void Should_RefuseDays_When_TheyAreInThePastOrTheWrongWayRound(
        int? start, int? end, bool isStartRefused, bool isEndRefused)
    {
        var today = new DateOnly(2026, 12, 1);
        DateOnly? startsOn = start is { } s ? today.AddDays(s) : null, endsOn = end is { } e ? today.AddDays(e) : null;
        Assert.Equal(isStartRefused, PromotionRules.FindStartProblem(startsOn, today) is not null);
        Assert.Equal(isEndRefused, PromotionRules.FindEndProblem(startsOn, endsOn, today) is not null);
    }

    [Fact]
    public async Task Should_SayWhatIsWithinReach_When_ADraftIsNearlyThere()
    {
        await AddAsync();
        await AddBundleAsync();
        await AddThresholdAsync(150m, 15m);
        int order = await StartAsync(8m);
        await SetAsync(order, _spf50, 1m);

        // 8 x 10 and 12 is 92, which is 58 short. The bundle would take one of the 8 away, but saves 6 at once.
        IReadOnlyList<DraftOfferWithinReach> offers = (await ReadAsync(order)).WithinReach;
        Assert.Equal(["Summer", "Spend 150", "Summer Starter"], offers.Select(offer => offer.Terms.Name));
        MissingProduct missing = Assert.Single(offers[0].Missing);
        Assert.Equal((_spf30, 2m, true), (missing.Product!.Id, missing.Quantity, missing.IsOnOrder));
        Assert.Equal((2m, 16m), (offers[0].Gains, offers[0].Saving));
        Assert.Equal((58m, 15m, 0m), (offers[1].MoreSpend, offers[1].Saving, offers[1].InsteadOf));
        missing = Assert.Single(offers[2].Missing);
        Assert.Equal(("AFT-1", 1m, false), (missing.Product!.Sku, missing.Quantity, missing.IsOnOrder));
        Assert.Equal(6m, offers[2].Saving);

        // Doing what it says gives the offer.
        await SetAsync(order, _spf30, 10m);
        DraftOrderOffer earned = Assert.Single((await ReadAsync(order)).Offers);
        Assert.Equal(("Summer", 16m), (earned.Terms!.Name, earned.Saving));
        await SubmitAsync(order);
        DraftOrder pending = await ReadAsync(order);
        Assert.Equal(16m, Assert.Single(pending.Offers).Saving);
        Assert.Equal("Spend 150", Assert.Single(pending.WithinReach).Terms.Name);
    }

    [Fact]
    public async Task Should_NotMentionAnOffer_When_TheRepMayNotSeeOrOrderWhatIsMissing()
    {
        await AddBundleAsync();
        int order = await StartAsync(1m);
        await SetAsync(order, _spf50, 1m);
        Assert.Single((await ReadAsync(order)).WithinReach);

        await MarkAsync(_aftersun, ProductAvailability.TemporarilyUnavailable);
        Assert.Empty((await ReadAsync(order)).WithinReach);
        await MarkAsync(_aftersun, ProductAvailability.Active);
        Assert.Single((await ReadAsync(order)).WithinReach);
        await RestrictAsync(_aftersun);
        Assert.Empty((await ReadAsync(order)).WithinReach);
    }

    [Fact]
    public async Task Should_NotAskForMoreOfAnAgreedPrice_When_TheOrderIsSubmitted()
    {
        await AddAsync();
        int order = await StartAsync(8m);
        await OverrideAsync(order, 9m);
        Assert.Single((await ReadAsync(order)).WithinReach);
        await SubmitAsync(order);

        Assert.Empty((await ReadAsync(order)).WithinReach);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Should_SayWhichOfferIsLost_When_AChangeTakesItAway(bool isSubmitted)
    {
        await AddAsync();
        int order = await StartAsync(20m);
        await SetAsync(order, _spf50, 1m);
        LocationOrderState state = isSubmitted ? Pending : LocationOrderState.Draft;
        if (isSubmitted)
            await SubmitAsync(order);

        // Less of the reward is no lost offer.
        Assert.Null((await ChangeAsync(10m)).LostOffers);
        DraftOrderOffer lost = Assert.Single((await ChangeAsync(9m)).LostOffers!);
        Assert.Equal(("Summer", 2m), (lost.Terms!.Name, lost.Quantity));
        Assert.Null((await ChangeAsync(8m)).LostOffers);
        await ChangeAsync(10m);
        Assert.Single((await _store.RemoveLineAsync(_shop, Colm, order, _spf30, state)).LostOffers!);

        Task<DraftOrderResult> ChangeAsync(decimal quantity) =>
            _store.SetLineAsync(new SetLineRequest(_shop, Colm, order, new OrderEntry(_spf30, quantity), state));
    }

    [Fact]
    public async Task Should_NotCallAnOfferLost_When_ABetterOneReplacesItOrOnlyItsRewardIsGone()
    {
        await AddThresholdAsync(100m, 10m);
        await AddThresholdAsync(200m, 30m);
        await AddAsync(price: 5m);
        int order = await StartAsync(11m);
        await SetAsync(order, _aftersun, 2m);

        // The larger threshold replaces the smaller one, and the other way round the larger one is lost.
        DraftOrderResult result = await _store.SetLineAsync(new SetLineRequest(_shop, Colm, order, new OrderEntry(_spf30, 21m)));
        Assert.Null(result.LostOffers);
        result = await _store.SetLineAsync(new SetLineRequest(_shop, Colm, order, new OrderEntry(_spf30, 11m)));
        Assert.Equal("Spend 200", Assert.Single(result.LostOffers!).Terms!.Name);

        result = await _store.RemoveLineAsync(_shop, Colm, order, _aftersun);
        Assert.Null(result.LostOffers);
        Assert.Contains((await ReadAsync(order)).Offers, offer => offer is { Earned: 2m, Quantity: 0m });
    }

    [Fact]
    public async Task Should_CheckTheRewardsUnitBeforeAndAfter_When_ItsLineInAnotherUnitIsRemoved()
    {
        // The pair saves 1, and the offer that is added once the order is submitted is worth 16.
        await SellByKilogramAsync(_aftersun);
        Assert.Equal(AddPromotionStatus.Added, (await _promotions.AddBundleAsync("Pair", 19m,
            [new(_spf50, 1m, UnitOfMeasure.Each), new(_aftersun, 1m, UnitOfMeasure.Kilogram)])).Status);
        int order = await StartAsync(10m);
        await SetAsync(order, _spf50, 1m);
        Assert.Equal(DraftOrderStatus.Done, (await _store.SetLineAsync(new SetLineRequest(
            _shop, Colm, order, new OrderEntry(_aftersun, 1m, UnitOfMeasure.Kilogram)))).Status);
        await SubmitAsync(order);
        await SellByAsync(_aftersun, UnitOfMeasure.Each);
        await AddAsync();

        DraftOrderResult result = await _store.RemoveLineAsync(_shop, Colm, order, _aftersun, Pending);

        // The kilogram kept the free reward off the order until now, so that is a gain that makes up for the pair.
        Assert.Equal(DraftOrderStatus.Done, result.Status);
        Assert.Null(result.LostOffers);
        Assert.Equal(
            new[] { (_spf30, 10m, false), (_spf50, 1m, false), (_aftersun, 2m, true) }.ToHashSet(),
            (await ReadStoredAsync(order)).ToHashSet());
    }

    [Fact]
    public async Task Should_NotNameALostOffer_When_TheRepMayNoLongerSeeItsProduct()
    {
        await AddBundleAsync();
        int order = await StartBundleAsync();
        await SubmitAsync(order);
        await RestrictAsync(_spf50);

        DraftOrderResult result = await _store.RemoveLineAsync(_shop, Colm, order, _aftersun, Pending);
        Assert.Null(Assert.Single(result.LostOffers!).Terms);
    }

    private async Task<PromotionSummary[]> ListAsync(PromotionStatus status = PromotionStatus.Live) =>
        [.. (await _promotions.ListAsync(status)).Items.Select(listed => listed.Promotion)];

    /// <summary>Reads the only promotion with a status.</summary>
    private async Task<ListedPromotion> ReadOnlyAsync(PromotionStatus status = PromotionStatus.Live) =>
        Assert.Single((await _promotions.ListAsync(status)).Items);

    private Task SellByKilogramAsync(Guid product) => SellByAsync(product, UnitOfMeasure.Kilogram);

    private Task SellByAsync(Guid product, UnitOfMeasure unit) => _db.CatalogItems.Where(item => item.Id == product)
        .ExecuteUpdateAsync(item => item.SetProperty(i => i.Unit, unit));

    /// <summary>Adds an offer that an order of 10 SPF30 and 1 Aftersun earns.</summary>
    private async Task<int> AddShapeAsync(string shape, string name, NewReach reach) => (shape switch
    {
        "BuyXGetY" => await _promotions.AddAsync(New(name), reach),
        "Bundle" => await _promotions.AddBundleAsync(name, 15m,
            [new(_spf30, 1m, UnitOfMeasure.Each), new(_aftersun, 1m, UnitOfMeasure.Each)], reach),
        "MixAndMatch" => await _promotions.AddMixAndMatchAsync(NewMix(name, products: [_spf30, _aftersun]), reach),
        _ => await _promotions.AddSpendThresholdAsync(name, 50m, 5m, reach)
    }).Id!.Value;

    private async Task<int> AddTierAsync(string name) => (await new PriceTierStore(_db).AddAsync(name, 0m))!.Id;

    private async Task SetTiersAsync(params int[] tiers)
    {
        await _db.CustomerPriceTiers.ExecuteDeleteAsync();
        foreach (int tier in tiers)
            _db.CustomerPriceTiers.Add(new CustomerPriceTier { CustomerId = _customer, TierId = tier });
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
    }

    private async Task<int> AddThresholdAsync(decimal spend, decimal discount) =>
        (await _promotions.AddSpendThresholdAsync(FormattableString.Invariant($"Spend {spend:0.##}"), spend, discount)).Id!.Value;

    /// <summary>Any 3 for 25.</summary>
    private static NewMixAndMatch NewMix(string name, int? range = null, int? category = null, Guid[]? products = null) =>
        new(name, 3, 25m, range, category, products ?? []);

    private async Task<int> AddMixAsync(int? range = null, int? category = null, Guid[]? products = null) =>
        (await _promotions.AddMixAndMatchAsync(NewMix("Any 3", range, category, products))).Id!.Value;

    private async Task<int> AddRangeAsync(params Guid[] products) =>
        (await new ProductRangeStore(_db).CreateAsync("Suncare", products.ToHashSet())).Range!.Id;

    private async Task RestrictAsync(Guid product)
    {
        var group = new RestrictionGroup { Name = $"Group {product}", NormalizedName = $"GROUP {product}" };
        _db.RestrictionGroups.Add(group);
        await _db.SaveChangesAsync();
        await new ProductStore(_db, _clock).SetRestrictionGroupAsync(product, group.Id);
    }

    /// <summary>Which offers use how much of which line, SPF30 first.</summary>
    private async Task<(Guid, int, decimal)[]> ReadLineOffersAsync(int order) =>
    [
        .. (await ReadAsync(order)).Lines.OrderBy(line => line.ProductId != _spf30)
            .SelectMany(line => line.Offers.Select(offer => (line.ProductId, offer.PromotionId, offer.Quantity)))
    ];

    /// <summary>What the only stored mix uses, SPF30 first and Aftersun last.</summary>
    private async Task<(Guid, decimal)[]> ReadMatchesAsync()
    {
        List<Guid> inOrder = [_spf30, _spf50, _aftersun];
        return
        [
            .. (await _db.Set<OfferMatch>().AsNoTracking().ToListAsync())
                .OrderBy(match => inOrder.IndexOf(match.ProductId)).Select(match => (match.ProductId, match.Quantity))
        ];
    }

    /// <summary>One each of SPF30, SPF50 and Aftersun, which cost 30 together, for 24.</summary>
    private async Task<int> AddBundleAsync() => (await _promotions.AddBundleAsync("Summer Starter", 24m,
        [.. new[] { _spf30, _spf50, _aftersun }.Select(id => new NewBundleItem(id, 1m, UnitOfMeasure.Each))])).Id!.Value;

    private async Task<int> StartBundleAsync()
    {
        int order = await StartAsync(1m);
        await SetAsync(order, _spf50, 1m);
        await SetAsync(order, _aftersun, 1m);
        return order;
    }

    private async Task<(decimal, decimal)> ReadStoredOfferAsync()
    {
        LocationOrderOffer offer = await _db.LocationOrderOffers.AsNoTracking().SingleAsync();
        return (offer.Quantity, offer.Discount);
    }

    private NewPromotion New(string name, decimal price = 0m, int? range = null) => new(
        name, range is null ? _spf30 : null, range, 10m, UnitOfMeasure.Each, _aftersun, 2m, UnitOfMeasure.Each, price, null);

    private async Task<int> AddAsync(decimal price = 0m, int? range = null) =>
        (await _promotions.AddAsync(New("Summer", price, range))).Id!.Value;

    private Task MarkAsync(Guid product, ProductAvailability availability) => _db.CatalogItems
        .Where(item => item.Id == product)
        .ExecuteUpdateAsync(item => item.SetProperty(i => i.MarkedAs, availability));

    private async Task AcceptAsync()
    {
        _clock.SetUtcNow(Start.AddHours(9));
        await new OrderAcceptanceStore(_db, TestCutOff.At(17, _clock), _clock).AcceptDueAsync();
    }

    private async Task<int> StartAsync(decimal quantity) =>
        (await _store.StartAsync(_shop, Colm, Guid.NewGuid(), new OrderEntry(_spf30, quantity))).OrderId!.Value;

    private async Task SetAsync(
        int order, Guid product, decimal quantity, LocationOrderState state = LocationOrderState.Draft) =>
        Assert.Equal(DraftOrderStatus.Done, (await _store.SetLineAsync(
            new SetLineRequest(_shop, Colm, order, new OrderEntry(product, quantity), state))).Status);

    private async Task<DraftOrderStatus> OverrideAsync(
        int order, decimal price, LocationOrderState state = LocationOrderState.Draft) =>
        (await _store.OverridePriceAsync(
            new PriceOverrideRequest(_shop, Colm, order, _spf30, price, "Loyal customer", state))).Status;

    private async Task<DraftOrderStatus> SubmitAsync(
        int order, IReadOnlyCollection<ReviewedLine> lines, params ReviewedOffer[] offers) =>
        (await _store.SubmitAsync(_shop, Colm, order, lines, offers)).Status;

    /// <summary>Submits the order as it is.</summary>
    private async Task SubmitAsync(int order)
    {
        DraftOrder draft = await ReadAsync(order);
        Assert.Equal(DraftOrderStatus.Done, await SubmitAsync(
            order,
            [.. draft.Lines.Where(line => !line.IsReward)
                .Select(line => new ReviewedLine(line.ProductId, line.Quantity, line.UnitPrice!.Value))],
            [.. draft.Offers.Where(offer => offer.Quantity > 0m)
                .Select(offer => new ReviewedOffer(offer.PromotionId, offer.Quantity, offer.Discount))]));
    }

    private async Task<DraftOrder> ReadAsync(int order) => (await _store.ReadAsync(_shop, Colm, order)).Order!;

    private Task<LocationOrderState> ReadStateAsync(int order) =>
        _db.LocationOrders.Where(o => o.Id == order).Select(o => o.State).SingleAsync();

    private async Task<(Guid, decimal, bool)[]> ReadStoredAsync(int order) =>
    [
        .. (await _db.LocationOrderLines.AsNoTracking().Where(line => line.OrderId == order).ToListAsync())
            .OrderBy(line => line.IsReward).Select(line => (line.ProductId, line.Quantity, line.IsReward))
    ];

    /// <summary>Runs an action once, just before an order's lines are read, to stand in for another request.</summary>
    private sealed class BeforeLinesInterceptor(Func<Task> action) : DbCommandInterceptor
    {
        public bool HasRun { get; private set; }

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (!HasRun && command.CommandText.Contains("\"LocationOrderLines\"", StringComparison.Ordinal))
            {
                HasRun = true;
                await action();
            }

            return result;
        }
    }
}
