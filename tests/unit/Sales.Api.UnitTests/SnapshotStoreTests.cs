using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Pricing;
using Sales.Api.Features.Prospecting;
using Sales.Api.Features.Tablet;
using Sales.Api.Features.Visits;
using Sales.Platform.IntegrationTests;

namespace Sales.Api.UnitTests;

public sealed class SnapshotStoreTests : IAsyncLifetime
{
    private static readonly StaffMember Colm = new("rep-colm", "Colm", null);
    private static readonly DateTimeOffset Morning = new(2026, 7, 1, 9, 0, 0, TimeSpan.Zero);

    private readonly SqlCaptureInterceptor _sql = new();
    private readonly FakeTimeProvider _clock = new(Morning);
    private OrderingTestDatabase _database = null!;
    private OrderingDbContext _db = null!;
    private BusinessCalendar _calendar = null!;
    private GeographyStore _geography = null!;
    private RepStore _reps = null!;
    private CoverageStore _coverage = null!;
    private RepProductStore _repProducts = null!;
    private DraftOrderStore _orders = null!;

    public async ValueTask InitializeAsync()
    {
        _database = await OrderingTestDatabase.CreateAsync();
        _db = _database.CreateContext(_sql);
        _calendar = new BusinessCalendar(_clock);
        _geography = new GeographyStore(_db);
        _reps = new RepStore(_db);
        _coverage = new CoverageStore(_db, _geography, _reps, _clock);
        _repProducts = new RepProductStore(_db, _clock);
        _orders = new DraftOrderStore(_db, _coverage, _repProducts, TestCutOff.At(17, _clock), _clock);
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        await _database.DisposeAsync();
    }

    [Fact]
    public async Task Should_PersistSnapshotWithLocationsHistoryLowStockProfilesChainsAndReplacements_When_TakingSnapshot()
    {
        int town = await _geography.AddTownAsync("Arklow");
        var customers = new CustomerStore(_db);
        int customer = (await customers.AddAsync("Murphy Group"))!.Id;
        int master = (await customers.AddLocationAsync(customer, "Master HQ", town)).Location!.Id;
        int branchOne = (await customers.AddLocationAsync(customer, "Branch 1", town)).Location!.Id;
        int branchTwo = (await customers.AddLocationAsync(customer, "Branch 2", town)).Location!.Id;
        int shopA = (await customers.AddLocationAsync(customer, "Shop A", town)).Location!.Id;
        int shopB = (await customers.AddLocationAsync(customer, "Shop B", town)).Location!.Id;
        int shopC = (await customers.AddLocationAsync(customer, "Shop C", town)).Location!.Id;

        await _db.Locations.Where(l => l.Id == branchOne || l.Id == branchTwo)
            .ExecuteUpdateAsync(l => l.SetProperty(row => row.MasterLocationId, master));
        Assert.Equal(AssignStatus.Assigned, await _coverage.AssignAsync(
            new PlaceKey(CoverageLevel.Town, town), Colm, "manager", [new ExpectedMove(null, 6)]));

        var catalog = new CatalogStore(_db, _clock);
        var productStore = new ProductStore(_db, _clock);
        Guid leaving = (await catalog.TryAddAsync("OLD-1", "Old Balm", 10m)).Item!.Id;
        Guid replacement = (await catalog.TryAddAsync("NEW-1", "New Balm", 10m)).Item!.Id;
        Guid restricted = (await catalog.TryAddAsync("RES-1", "Restricted Balm", 10m)).Item!.Id;
        await _db.CatalogItems.Where(item => item.Id == leaving)
            .ExecuteUpdateAsync(item => item.SetProperty(i => i.MarkedAs, ProductAvailability.Discontinuing));
        var group = new RestrictionGroup { Name = "Private", NormalizedName = "PRIVATE" };
        _db.RestrictionGroups.Add(group);
        await _db.SaveChangesAsync();
        await productStore.SetRestrictionGroupAsync(restricted, group.Id);

        _db.ProductReplacements.AddRange(
            new ProductReplacement { ProductId = leaving, ReplacementId = replacement },
            new ProductReplacement { ProductId = leaving, ReplacementId = restricted });

        int rangeId = (await new ProductRangeStore(_db)
            .CreateAsync("Core Range", new HashSet<Guid> { replacement, restricted })).Range!.Id;
        _db.AgreedRanges.Add(new AgreedRange { MasterLocationId = master, RangeId = rangeId, AgreedAtUtc = Morning });
        _db.MultiBranchOrders.Add(new MultiBranchOrder
        {
            MasterLocationId = master, RepId = Colm.Id, StartedAtUtc = Morning
        });

        var profiles = new LocationProfileStore(_db);
        int sharedProfile = (await profiles.AddAsync("Standard"))!.Id;
        int otherProfile = (await profiles.AddAsync("Express"))!.Id;
        _db.LocationProfileLinks.AddRange(
            new LocationProfileLink { LocationId = shopA, ProfileId = sharedProfile },
            new LocationProfileLink { LocationId = shopB, ProfileId = sharedProfile },
            new LocationProfileLink { LocationId = shopC, ProfileId = sharedProfile },
            new LocationProfileLink { LocationId = shopC, ProfileId = otherProfile });
        _db.LocationProfileThresholds.AddRange(
            new LocationProfileThreshold { ProfileId = sharedProfile, ProductId = replacement, Threshold = 3 },
            new LocationProfileThreshold { ProfileId = otherProfile, ProductId = replacement, Threshold = 7 },
            new LocationProfileThreshold
            {
                ProfileId = otherProfile, ProductId = leaving, Threshold = 9, Unit = UnitOfMeasure.Litre
            });

        DateOnly today = _calendar.Today;
        _db.VisitDues.Add(new VisitDue
        {
            LocationId = shopA, StartsOn = today.AddDays(-1), EndsOn = today.AddDays(5),
            State = VisitDueState.Open, InheritedFromId = Colm.Id
        });

        for (int i = 0; i < 4; i++)
            _db.Calls.Add(new Call
            {
                SubmissionId = Guid.NewGuid(), LocationId = shopA, RepId = Colm.Id,
                Channel = CallChannel.InPerson, CapturedAtUtc = Morning.AddMinutes(i)
            });

        for (int i = 0; i < 6; i++)
            _db.LocationOrders.Add(new LocationOrder
            {
                LocationId = shopA, RepId = Colm.Id, State = LocationOrderState.Pending,
                CapturedAtUtc = Morning.AddMinutes(i), SubmittedAtUtc = Morning.AddMinutes(i),
                Lines = [new LocationOrderLine { ProductId = replacement, Quantity = 1m, UnitPrice = 10m }]
            });

        await _db.SaveChangesAsync();

        _sql.Commands.Clear();
        SnapshotContent content = await CreateSnapshotStore().TakeAsync(Colm);

        int oneChain = _sql.Commands.Count;
        Assert.Single(_sql.Commands, sql => sql.Contains("LocationProfileThresholds"));
        string replacements = Assert.Single(_sql.Commands, sql => sql.Contains("ProductReplacements"));
        Assert.Contains("ProductId", replacements.Split("WHERE").Last());
        Assert.Contains("WHERE", replacements);
        RepSnapshot persisted = await _db.RepSnapshots.AsNoTracking().SingleAsync(s => s.Id == content.Id);
        Assert.Equal(Colm.Id, persisted.RepId);
        Assert.NotNull(persisted.Prices);
        Assert.Equal(content.Locations.Select(location => location.Match.Id), persisted.LocationIds);

        Dictionary<int, SnapshotLocation> byId = content.Locations.ToDictionary(location => location.Match.Id);
        SnapshotLocation locA = byId[shopA];
        Assert.Equal(SnapshotStore.RecentCalls, locA.RecentCalls.Count);
        Assert.Equal(SnapshotStore.RecentOrders, locA.RecentOrders.Count);
        Assert.Single(locA.VisitsDue);

        Assert.NotNull(locA.LowStock);
        Assert.Equal(locA.LowStock, byId[shopB].LowStock);
        Assert.NotEqual(locA.LowStock, byId[shopC].LowStock);

        Assert.Equal(3m, Assert.Single(content.LowStockLevels[locA.LowStock.Value]).Level);
        Assert.Equal(7m, Assert.Single(content.LowStockLevels[byId[shopC].LowStock!.Value]).Level);

        SnapshotChain chain = byId[master].Chain!;
        Assert.Equal(2, chain.Branches.Count);
        Assert.True(chain.IsOrderStarted);
        SnapshotRange range = Assert.Single(chain.AgreedRanges);
        Assert.Equal([replacement], range.ProductIds);
        Assert.Equal([rangeId], byId[branchOne].AgreedRangeIds);
        Assert.Equal([rangeId], byId[branchTwo].AgreedRangeIds);
        Assert.Empty(byId[master].AgreedRangeIds);
        Assert.Empty(byId[shopA].AgreedRangeIds);
        Assert.Equal(range, Assert.Single(content.AgreedRanges));

        ReplacedProduct keptReplacement = Assert.Single(content.Replacements);
        Assert.Equal((leaving, replacement), (keptReplacement.ProductId, keptReplacement.ReplacementId));

        await _db.Locations.Where(l => l.Id == shopB)
            .ExecuteUpdateAsync(l => l.SetProperty(row => row.MasterLocationId, shopA));
        _db.AgreedRanges.Add(new AgreedRange { MasterLocationId = shopA, RangeId = rangeId, AgreedAtUtc = Morning });
        await _db.SaveChangesAsync();
        _sql.Commands.Clear();
        SnapshotContent expanded = await CreateSnapshotStore().TakeAsync(Colm);
        Assert.Equal(oneChain, _sql.Commands.Count);
        SnapshotChain second = expanded.Locations.Single(l => l.Match.Id == shopA).Chain!;
        Assert.Equal(shopB, Assert.Single(second.Branches).Id);
        Assert.False(second.IsOrderStarted);
        Assert.Equal([replacement], Assert.Single(second.AgreedRanges).ProductIds);
        Assert.Equal(2, expanded.Locations.Single(l => l.Match.Id == master).Chain!.Branches.Count);
    }

    [Fact]
    public async Task Should_SayWhatBecameOfEachRecord_When_TheLocationHasRecentOnes()
    {
        int town = await _geography.AddTownAsync("Arklow");
        var customers = new CustomerStore(_db);
        int customer = (await customers.AddAsync("Murphy Group"))!.Id;
        int shop = (await customers.AddLocationAsync(customer, "Shop", town)).Location!.Id;
        Assert.Equal(AssignStatus.Assigned, await _coverage.AssignAsync(
            new PlaceKey(CoverageLevel.Town, town), Colm, "manager", [new ExpectedMove(null, 1)]));
        var catalog = new CatalogStore(_db, _clock);
        Guid balm = (await catalog.TryAddAsync("BAL-1", "Balm", 10m)).Item!.Id;
        Guid secret = (await catalog.TryAddAsync("SEC-1", "Secret", 10m)).Item!.Id;
        var group = new RestrictionGroup { Name = "Private", NormalizedName = "PRIVATE" };
        _db.RestrictionGroups.Add(group);
        await _db.SaveChangesAsync();
        await new ProductStore(_db, _clock).SetRestrictionGroupAsync(secret, group.Id);
        LocationOrder first = Order(1, 6m), second = Order(2, 4m);
        first.NotSuppliedLines.Add(new NotSuppliedLine
        {
            ProductId = secret, IsReward = true, Quantity = 2m, Unit = UnitOfMeasure.Each, UnitPrice = 0m,
            Reason = NotSuppliedReason.Retired, RemovedAtUtc = Morning
        });
        first.Offers.Add(Offer(new SpendThresholdPromotion
        {
            Name = "Spend 50", NormalizedName = "SPEND 50", MinimumSpend = 50m, OrderDiscount = 5m, CreatedAtUtc = Morning
        }, 5m));
        first.Offers.Add(Offer(new SpendThresholdPromotion
        {
            Name = "Spend 500", NormalizedName = "SPEND 500", MinimumSpend = 500m, OrderDiscount = 3m, CreatedAtUtc = Morning
        }, 3m));
        first.Offers.Add(Offer(new BuyXGetYPromotion
        {
            Name = "Secret treat", NormalizedName = "SECRET TREAT", CreatedAtUtc = Morning,
            TriggerProductId = balm, TriggerQuantity = 5m, TriggerUnit = UnitOfMeasure.Each,
            RewardProductId = secret, RewardQuantity = 1m, RewardUnit = UnitOfMeasure.Each, RewardPrice = 0m
        }, 0m));
        var visit = new VisitDue
        {
            LocationId = shop, IsOneOff = true, StartsOn = _calendar.Today, EndsOn = _calendar.Today, State = VisitDueState.Open
        };
        _db.VisitRequests.Add(new VisitRequest
        {
            Visit = visit, Key = Guid.NewGuid(), Reason = null, ReasonTypeId = null, SuggestedOn = null, Minutes = null,
            CreatedById = "manager", CreatedAtUtc = Morning
        });
        await _db.SaveChangesAsync();
        _db.Calls.Add(new Call
        {
            SubmissionId = Guid.NewGuid(), LocationId = shop, RepId = Colm.Id, Channel = CallChannel.InPerson,
            CapturedAtUtc = Morning, OneOffVisitId = visit.Id
        });
        await _db.SaveChangesAsync();
        var despatches = new DespatchStore(_db, _calendar, _clock);
        await SendAsync(first, 0, 2m);
        await SendAsync(first, 1, 1m);
        await SendAsync(second, 0, 4m);

        SnapshotLocation location = Assert.Single((await CreateSnapshotStore().TakeAsync(Colm)).Locations);

        // Each Order has only its own despatches, and the free piece is sent after those that the Customer pays for.
        Assert.Equal([second.Id, first.Id], location.RecentOrders.Select(order => order.Id));
        Assert.Equal([DespatchProgress.Part, DespatchProgress.Part], location.RecentOrders.Select(order => order.Despatched));
        SnapshotOrder order = location.RecentOrders[1];
        Assert.Equal([(6m, 3m), (1m, 0m), (1m, 0m)], order.Lines.Select(line => (line.Quantity, line.Despatches.Sum(sent => sent.Quantity))));
        Assert.Equal([4m, 0m, 0m], location.RecentOrders[0].Lines.Select(line => line.Despatches.Sum(sent => sent.Quantity)));
        Assert.Equal([false, true, false], order.Lines.Select(line => line.IsReward));
        Assert.Equal(Morning, order.AcceptedAt);

        // The price counts for the total, but the reason can give away a product that the rep may not see.
        Assert.Equal(
            [new SavedOverride(10m, "Matched a rival"), null, new SavedOverride(10m, null)], order.Lines.Select(line => line.Override));
        RepNotSuppliedLine missing = Assert.Single(order.NotSupplied);
        Assert.Equal((secret, null, 2m, true), (missing.ProductId, missing.Product, missing.Quantity, missing.IsReward));
        Assert.Empty(location.RecentOrders[0].NotSupplied);

        // The name of an offer can give such a product away too. One that the Order no longer earns in full says so.
        Assert.Equal(
            [("Spend 50", 5m, false), ("Spend 500", 3m, true), (null, 0m, false)],
            order.Offers.OrderByDescending(offer => offer.Discount == 5m).ThenByDescending(offer => offer.Discount)
                .Select(offer => (offer.Terms?.Name, offer.Discount, offer.IsPartial)));
        Assert.Equal((8m, 6m * 9m + 9m - 8m), (order.OfferDiscount, order.Total));
        Assert.Empty(location.RecentOrders[0].Offers);
        OneOffSummary oneOff = Assert.Single(location.RecentCalls).OneOff!;
        Assert.Equal((visit.Id, null), (oneOff.Id, oneOff.Reason));

        LocationOrder Order(int minute, decimal quantity)
        {
            var added = new LocationOrder
            {
                LocationId = shop, RepId = Colm.Id, State = LocationOrderState.Accepted,
                CapturedAtUtc = Morning.AddMinutes(minute), SubmittedAtUtc = Morning.AddMinutes(minute), AcceptedAtUtc = Morning,
                Lines =
                [
                    Line(balm, quantity, "Matched a rival"),
                    new LocationOrderLine { ProductId = balm, IsReward = true, Quantity = 1m, UnitPrice = 0m },
                    Line(secret, 1m, "Secret was cheaper elsewhere")
                ]
            };
            _db.LocationOrders.Add(added);
            return added;
        }

        static LocationOrderOffer Offer(Promotion promotion, decimal discount) => new()
        {
            PromotionId = 0, Promotion = promotion, Quantity = 1m, Discount = discount
        };

        static LocationOrderLine Line(Guid product, decimal quantity, string reason) => new()
        {
            ProductId = product, Quantity = quantity, UnitPrice = 9m, PriceBeforeOverride = 10m, OverrideReason = reason
        };

        async Task SendAsync(LocationOrder sent, int revision, decimal quantity) => Assert.Equal(
            RecordDespatchStatus.Done,
            (await despatches.RecordAsync(sent.Id, "office", new NewDespatch(
                Guid.NewGuid(), revision, _calendar.Today, [new DespatchEntry(balm, quantity)]))).Status);
    }

    [Fact]
    public async Task Should_SayWhatAFollowUpAddsTo_When_TheFirstCallIsNotAmongTheRecentOnes()
    {
        StaffMember aoife = new("rep-aoife", "Aoife", null);
        await _reps.SaveAsync(aoife);
        int shop = await AddShopAsync();
        var catalog = new CatalogStore(_db, _clock);
        Guid balm = (await catalog.TryAddAsync("BAL-1", "Balm", 10m)).Item!.Id;
        Guid soap = (await catalog.TryAddAsync("SOA-1", "Soap", 10m)).Item!.Id;
        Call first = Add(0, aoife, null, Line(balm, null), Line(soap, null));
        await _db.SaveChangesAsync();
        Call counted = Add(1, Colm, first.Id, Line(soap, 2m));
        Call alone = Add(2, Colm, null, Line(balm, null), Line(soap, null));
        Call later = Add(3, aoife, first.Id);
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        SnapshotLocation location = Assert.Single((await CreateSnapshotStore().TakeAsync(Colm)).Locations);

        Assert.Equal([later.Id, alone.Id, counted.Id], location.RecentCalls.Select(call => call.Id));
        Assert.Equal([true, false, true], location.RecentCalls.Select(call => call.IsFollowUp));
        Assert.Equal([first.Id, alone.Id, first.Id], location.RecentCalls.Select(call => call.FollowUp!.Original.Id));
        Assert.Equal(["Aoife", null, "Aoife"], location.RecentCalls.Select(call => call.FollowUp!.Original.RepName));

        // The soap was counted on a follow-up. What another Call found says nothing about this one.
        Assert.Equal([balm], location.RecentCalls[0].FollowUp!.NotChecked);
        Assert.Equal(new[] { balm, soap }.Order(), location.RecentCalls[1].FollowUp!.NotChecked.Order());

        // The website starts a follow-up from the same.
        FollowUpStart page = (await new StockSuggestionStore(_db, _coverage, _repProducts)
            .ReadFollowUpAsync(shop, Colm.Id, later.Id))!;
        Assert.Equal(location.RecentCalls[0].FollowUp!.Original, page.Original);
        Assert.Equal([balm], page.NotChecked.Select(product => product.Id));

        Call Add(int minute, StaffMember rep, int? followUpOf, params CallStockLine[] lines)
        {
            var call = new Call
            {
                SubmissionId = Guid.NewGuid(), LocationId = shop, RepId = rep.Id, Channel = CallChannel.InPerson,
                CapturedAtUtc = Morning.AddMinutes(minute), FollowUpOfId = followUpOf, StockLines = [.. lines]
            };
            _db.Calls.Add(call);
            return call;
        }

        static CallStockLine Line(Guid product, decimal? count) => new()
        {
            ProductId = product, Count = count, IsLow = false
        };
    }

    [Fact]
    public async Task Should_SayWhatNotesAreLinkedTo_When_TheRepMaySeeThat()
    {
        int shop = await AddShopAsync();
        int town = await _db.Towns.Select(row => row.Id).SingleAsync();
        var skin = new Category { Name = "Skin", NormalizedName = "SKIN" };
        var balms = new Category { Name = "Balms", NormalizedName = "BALMS", Parent = skin };
        var controlled = new Category { Name = "Controlled", NormalizedName = "CONTROLLED" };
        _db.Categories.AddRange(skin, balms, controlled);
        var group = new RestrictionGroup { Name = "Private", NormalizedName = "PRIVATE" };
        _db.RestrictionGroups.Add(group);
        await _db.SaveChangesAsync();
        var catalog = new CatalogStore(_db, _clock);
        Guid balm = (await catalog.TryAddAsync("BAL-1", "Balm", 10m)).Item!.Id;
        Guid secret = (await catalog.TryAddAsync("SEC-1", "Secret", 10m)).Item!.Id;
        await _db.CatalogItems.Where(item => item.Id == balm)
            .ExecuteUpdateAsync(item => item.SetProperty(row => row.CategoryId, balms.Id));
        await _db.CatalogItems.Where(item => item.Id == secret)
            .ExecuteUpdateAsync(item => item.SetProperty(row => row.CategoryId, controlled.Id));
        await new ProductStore(_db, _clock).SetRestrictionGroupAsync(secret, group.Id);
        int summer = (await new ProductRangeStore(_db).CreateAsync("Summer", new HashSet<Guid> { balm })).Range!.Id;
        await _db.ProductRanges.Where(range => range.Id == summer)
            .ExecuteUpdateAsync(range => range.SetProperty(row => row.IsArchived, true));
        _db.Calls.AddRange(
            new Call
            {
                SubmissionId = Guid.NewGuid(), LocationId = shop, RepId = Colm.Id, Channel = CallChannel.Phone,
                CapturedAtUtc = Morning.AddMinutes(1),
                CompetitorNotes =
                [
                    Note(2, CompetitorNoteLink.Category, category: balms.Id),
                    Note(1, CompetitorNoteLink.Products, [balm, secret]),
                    Note(3, CompetitorNoteLink.Category, category: controlled.Id)
                ]
            },
            new Call
            {
                SubmissionId = Guid.NewGuid(), LocationId = shop, RepId = Colm.Id, Channel = CallChannel.Phone,
                CapturedAtUtc = Morning, CompetitorNotes = [Note(1, CompetitorNoteLink.Range, range: summer)]
            });
        for (int i = 0; i < 2; i++)
            _db.Prospects.Add(new Prospect
            {
                SubmissionId = Guid.NewGuid(), RepId = Colm.Id, LeadId = null, Name = $"Prospect {i}", TownId = town,
                Notes = null, CreatedAtUtc = Morning.AddMinutes(-i),
                SellingNotes =
                [
                    new SellingNote
                    {
                        Number = 1, Text = $"Sells {i}", Link = CompetitorNoteLink.Products,
                        Products = [new SellingNoteProduct { ProductId = i == 0 ? balm : secret }]
                    }
                ]
            });
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        SnapshotContent content = await CreateSnapshotStore().TakeAsync(Colm);

        IReadOnlyList<SnapshotCall> calls = Assert.Single(content.Locations).RecentCalls;
        Assert.Equal(["Note 1", "Note 2", "Note 3"], calls[0].CompetitorNotes);
        Assert.Equal(["Note 1", "Note 2", "Note 3"], calls[0].Notes.Select(note => note.Text));
        Assert.Equal(["Balm", null], calls[0].Notes[0].Products.Select(product => product?.Name));
        Assert.Equal(["Skin", "Balms"], calls[0].Notes[1].CategoryPath);
        Assert.Equal((CompetitorNoteLink.Category, null), (calls[0].Notes[2].Link, calls[0].Notes[2].CategoryPath));
        Assert.Equal(new SavedNoteRange("Summer", true), Assert.Single(calls[1].Notes).Range);
        Assert.Equal(
            [("Sells 0", "Balm"), ("Sells 1", null)],
            content.Prospects.Select(prospect => Assert.Single(prospect.SellingNotes))
                .Select(note => (note.Text, Assert.Single(note.Products)?.Name)));

        static CompetitorNote Note(
            int number, CompetitorNoteLink link, Guid[]? products = null, int? category = null, int? range = null) => new()
        {
            Number = number, Text = $"Note {number}", Link = link, CategoryId = category, RangeId = range,
            Products = [.. (products ?? []).Select(id => new CompetitorNoteProduct { ProductId = id })]
        };
    }

    [Fact]
    public async Task Should_SayWhetherTheCustomerKnows_When_OrdersLostProductsAtTheirCutOff()
    {
        StaffMember aoife = new("rep-aoife", "Aoife", null);
        await _reps.SaveAsync(aoife);
        int shop = await AddShopAsync();
        int customer = await _db.Customers.Select(row => row.Id).SingleAsync();
        Guid balm = (await new CatalogStore(_db, _clock).TryAddAsync("BAL-1", "Balm", 10m)).Item!.Id;
        var mary = new Contact { CustomerId = customer, Name = "Mary", NormalizedName = "MARY" };
        Call before = Call(-180), after = Call(-60);
        _db.AddRange(mary, before, after);
        await _db.SaveChangesAsync();
        LocationOrder told = Order(1, Colm.Id, LocationOrderState.Accepted, Lost(-120, toldAt: -90));
        LocationOrder settled = Order(2, aoife.Id, LocationOrderState.Accepted, Lost(-120));
        LocationOrder online = Order(3, null, LocationOrderState.Cancelled, Lost(-30));
        LocationOrder pending = Order(4, Colm.Id, LocationOrderState.Pending);
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        Dictionary<int, SnapshotOrder> orders = Assert.Single((await CreateSnapshotStore().TakeAsync(Colm)).Locations)
            .RecentOrders.ToDictionary(order => order.Id);

        // The first Call after the cut-off settles it, and not the one before.
        Assert.Equal(new SnapshotTelling(At(-120), At(-90), At(-60), true, false), orders[told.Id].Telling);
        Assert.Equal(new SnapshotTelling(At(-120), null, At(-60), false, false), orders[settled.Id].Telling);
        Assert.Equal(new SnapshotTelling(At(-30), null, null, true, true), orders[online.Id].Telling);
        Assert.Null(orders[pending.Id].Telling);
        Assert.Equal(new LinkedCall(before.Id, CallChannel.Phone, At(-180), "Aoife"), orders[pending.Id].Call);
        Assert.Null(orders[told.Id].Call);
        Assert.Equal((At(4), _orders.CutOffAfter(At(4))), (orders[pending.Id].SubmittedAt, orders[pending.Id].CutOffAt));
        Assert.Equal((At(1), null), (orders[told.Id].SubmittedAt, orders[told.Id].CutOffAt));

        Call Call(int minute) => new()
        {
            SubmissionId = Guid.NewGuid(), LocationId = shop, RepId = aoife.Id, Channel = CallChannel.Phone, CapturedAtUtc = At(minute)
        };

        LocationOrder Order(int minute, string? rep, LocationOrderState state, params NotSuppliedLine[] lost)
        {
            var order = new LocationOrder
            {
                LocationId = shop, RepId = rep, CustomerContactId = rep is null ? mary.Id : null, State = state,
                CallId = state == LocationOrderState.Pending ? before.Id : null,
                CapturedAtUtc = At(minute), SubmittedAtUtc = At(minute), NotSuppliedLines = [.. lost],
                Lines = [new LocationOrderLine { ProductId = balm, Quantity = 1m, UnitPrice = 10m }]
            };
            _db.LocationOrders.Add(order);
            return order;
        }

        NotSuppliedLine Lost(int minute, int? toldAt = null) => new()
        {
            ProductId = balm, Quantity = 2m, Unit = UnitOfMeasure.Each, UnitPrice = 10m, Reason = NotSuppliedReason.Retired,
            RemovedAtUtc = At(minute), ToldAtUtc = toldAt is { } at ? At(at) : null
        };

        static DateTimeOffset At(int minute) => Morning.AddMinutes(minute);
    }

    [Fact]
    public async Task Should_GiveALocationItsOwnLevels_When_ItHasAThresholdOfItsOwn()
    {
        int town = await _geography.AddTownAsync("Arklow");
        var customers = new CustomerStore(_db);
        int customer = (await customers.AddAsync("Murphy Group"))!.Id, other = (await customers.AddAsync("Byrne Ltd"))!.Id;
        int[] shops = new int[4];
        for (int i = 0; i < shops.Length; i++)
            shops[i] = (await customers.AddLocationAsync(customer, $"Shop {i}", town)).Location!.Id;
        Assert.Equal(AssignStatus.Assigned, await _coverage.AssignAsync(
            new PlaceKey(CoverageLevel.Town, town), Colm, "manager", [new ExpectedMove(null, shops.Length)]));
        var catalog = new CatalogStore(_db, _clock);
        Guid balm = (await catalog.TryAddAsync("LOW-1", "Balm", 1m)).Item!.Id;
        Guid soap = (await catalog.TryAddAsync("LOW-2", "Soap", 1m)).Item!.Id;
        int profile = (await new LocationProfileStore(_db).AddAsync("Standard"))!.Id;
        _db.LocationProfileThresholds.AddRange(
            new LocationProfileThreshold { ProfileId = profile, ProductId = balm, Threshold = 6 },
            new LocationProfileThreshold { ProfileId = profile, ProductId = soap, Threshold = 3 });

        // The first two only follow the profile, the third has it too, and the last has no profile at all.
        _db.LocationProfileLinks.AddRange(
            shops[..3].Select(shop => new LocationProfileLink { LocationId = shop, ProfileId = profile }));
        _db.LocationThresholds.AddRange(
            new LocationThreshold { LocationId = shops[2], ProductId = balm, Threshold = 2 },
            new LocationThreshold { LocationId = shops[2], ProductId = soap, Threshold = 9, Unit = UnitOfMeasure.Litre },
            new LocationThreshold { LocationId = shops[3], ProductId = soap, Threshold = 4 });
        await _db.SaveChangesAsync();

        SnapshotContent content = await CreateSnapshotStore().TakeAsync(Colm);

        Dictionary<int, int?> groups = content.Locations.ToDictionary(shop => shop.Match.Id, shop => shop.LowStock);
        Assert.Equal(groups[shops[0]], groups[shops[1]]);
        Assert.Equal((6m, 3m), LevelsAt(shops[0]));
        Assert.Equal((2m, 3m), LevelsAt(shops[2]));
        Assert.Equal((null, 4m), LevelsAt(shops[3]));

        (decimal? Balm, decimal? Soap) LevelsAt(int shop)
        {
            IReadOnlyList<LowStockLevel> levels = content.LowStockLevels[groups[shop]!.Value];
            return (levels.SingleOrDefault(level => level.ProductId == balm)?.Level,
                levels.SingleOrDefault(level => level.ProductId == soap)?.Level);
        }
    }

    [Fact]
    public async Task Should_SayWhatTheOrderPadCanBeNarrowedTo_When_TheRepIsASpecialist()
    {
        int arklow = await _geography.AddTownAsync("Arklow");
        County wicklow = await _db.Counties.AsNoTracking().SingleAsync();
        int bray = (await _geography.AddAsync("Bray", wicklow.RegionId, wicklow.Id)).Place!.Id;
        var customers = new CustomerStore(_db);
        int customer = (await customers.AddAsync("Murphy Group"))!.Id;
        int here = (await customers.AddLocationAsync(customer, "Shop here", arklow)).Location!.Id;
        int there = (await customers.AddLocationAsync(customer, "Shop there", bray)).Location!.Id;
        foreach (int town in new[] { arklow, bray })
            Assert.Equal(AssignStatus.Assigned, await _coverage.AssignAsync(
                new PlaceKey(CoverageLevel.Town, town), Colm, "manager", [new ExpectedMove(null, 1)]));

        Brand first = new() { Name = "Aveda", NormalizedName = "AVEDA" };
        Brand second = new() { Name = "Zest", NormalizedName = "ZEST" };
        Brand hidden = new() { Name = "Hidden", NormalizedName = "HIDDEN" };
        Brand ended = new() { Name = "Ended", NormalizedName = "ENDED" };
        _db.Brands.AddRange(first, second, hidden, ended);
        var group = new RestrictionGroup { Name = "Private", NormalizedName = "PRIVATE" };
        _db.RestrictionGroups.Add(group);
        await _db.SaveChangesAsync();

        var catalog = new CatalogStore(_db, _clock);
        Guid balm = (await catalog.TryAddAsync("PAD-1", "Balm", 1m)).Item!.Id;
        Guid soap = (await catalog.TryAddAsync("PAD-2", "Soap", 1m)).Item!.Id;
        Guid secret = (await catalog.TryAddAsync("PAD-3", "Secret", 1m)).Item!.Id;
        await _db.CatalogItems.Where(item => item.Id == balm)
            .ExecuteUpdateAsync(item => item.SetProperty(row => row.PrimaryBrandId, first.Id));
        await _db.CatalogItems.Where(item => item.Id == soap)
            .ExecuteUpdateAsync(item => item.SetProperty(row => row.PrimaryBrandId, ended.Id));
        await _db.CatalogItems.Where(item => item.Id == secret)
            .ExecuteUpdateAsync(item => item.SetProperty(row => row.PrimaryBrandId, hidden.Id));
        await new ProductStore(_db, _clock).SetRestrictionGroupAsync(secret, group.Id);
        _db.AlternativeBrands.Add(new AlternativeBrand { ProductId = balm, BrandId = second.Id });
        var ranges = new ProductRangeStore(_db);
        int everyday = (await ranges.CreateAsync("Everyday", new HashSet<Guid> { balm, soap })).Range!.Id;
        int old = (await ranges.CreateAsync("Old", new HashSet<Guid> { balm })).Range!.Id;
        await _db.ProductRanges.Where(range => range.Id == old)
            .ExecuteUpdateAsync(range => range.SetProperty(row => row.IsArchived, true));

        // Two groups match the same shop for one brand, and one brand is for the other town only.
        _db.SpecialistAssignments.AddRange(
            new SpecialistAssignment
            {
                RepId = Colm.Id, AssignedAtUtc = Morning, AssignedById = "manager",
                Groups =
                [
                    new SpecialistScopeGroup { BrandId = second.Id, TownId = arklow },
                    new SpecialistScopeGroup { BrandId = second.Id, CustomerId = customer },
                    new SpecialistScopeGroup { BrandId = first.Id, TownId = arklow },
                    new SpecialistScopeGroup { BrandId = hidden.Id, TownId = arklow }
                ]
            },
            new SpecialistAssignment
            {
                RepId = Colm.Id, AssignedAtUtc = Morning.AddDays(-2), AssignedById = "manager",
                EndedAtUtc = Morning.AddDays(-1), Groups = [new SpecialistScopeGroup { BrandId = ended.Id, TownId = arklow }]
            });
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        SnapshotContent content = await CreateSnapshotStore().TakeAsync(Colm);

        Dictionary<Guid, CountableProduct> products = content.Products.ToDictionary(product => product.Id);
        Assert.Equal([everyday], products[balm].RangeIds);
        Assert.Equal([everyday], products[soap].RangeIds);
        Assert.Equal([first.Id, second.Id], products[balm].SpecialistBrandIds.Order());
        Assert.Empty(products[soap].SpecialistBrandIds);
        Assert.Equal(["Aveda", "Zest"], content.SpecialistBrands.Select(brand => brand.Name).Order());
        Assert.Equal([first.Id, second.Id], content.Locations.Single(shop => shop.Match.Id == here).SpecialistBrandIds);
        Assert.Equal([second.Id], content.Locations.Single(shop => shop.Match.Id == there).SpecialistBrandIds);
        SpecialistRole role = content.Locations.Single(shop => shop.Match.Id == here).Specialist!;
        Assert.Equal(["Aveda", "Zest"], role.Brands.Select(brand => brand.Name));
        Assert.Equal(("Colm", true), (role.PrimaryRep, role.IsPrimaryRep));
    }

    [Fact]
    public async Task Should_SayWhyTheRepHasALocation_When_TheyDontSimplyOwnIt()
    {
        StaffMember aoife = new("rep-aoife", "Aoife", null);
        int arklow = await _geography.AddTownAsync("Arklow");
        var customers = new CustomerStore(_db);
        int customer = (await customers.AddAsync("Murphy Group"))!.Id, other = (await customers.AddAsync("Byrne Ltd"))!.Id;
        int[] shops = new int[5];
        for (int i = 0; i < shops.Length; i++)
            shops[i] = (await customers.AddLocationAsync(i == 4 ? other : customer, $"Shop {i}", arklow)).Location!.Id;
        (int closed, int covered, int left, int made, int special) = (shops[0], shops[1], shops[2], shops[3], shops[4]);
        Assert.Equal(AssignStatus.Assigned, await _coverage.AssignAsync(
            new PlaceKey(CoverageLevel.Town, arklow), aoife, "manager", [new ExpectedMove(null, 5)]));
        Assert.Equal(AssignStatus.Assigned, await _coverage.AssignAsync(
            new PlaceKey(CoverageLevel.Location, closed), Colm, "manager", [new ExpectedMove(aoife.Id, 1)]));

        DateOnly today = _calendar.Today;
        _db.PermanentClosures.Add(new PermanentClosure { LocationId = closed, ClosedById = "office", ClosedAtUtc = Morning.AddDays(-3) });
        VisitDue[] visits = [.. new[] { covered, left, made }.Select(shop => new VisitDue
        {
            LocationId = shop, StartsOn = today.AddDays(-5), EndsOn = today.AddDays(2), State = VisitDueState.Open,
            LeftWithId = shop == covered ? null : Colm.Id
        })];
        _db.VisitDues.AddRange(visits);
        var absence = new PlannedAbsence
        {
            RepId = aoife.Id, StartsOn = today, EndsOn = today.AddDays(1), ChangedById = "manager", ChangedAtUtc = Morning
        };
        _db.PlannedAbsences.Add(absence);
        Brand brand = new() { Name = "Aveda", NormalizedName = "AVEDA" };
        _db.Brands.Add(brand);
        await _db.SaveChangesAsync();
        _db.AbsenceVisits.Add(new AbsenceVisit
        {
            AbsenceId = absence.Id, VisitDueId = visits[0].Id, Decision = AbsenceDecision.Cover, CoveringRepId = Colm.Id
        });
        _db.SpecialistAssignments.Add(new SpecialistAssignment
        {
            RepId = Colm.Id, AssignedAtUtc = Morning, AssignedById = "manager",
            Groups = [new SpecialistScopeGroup { BrandId = brand.Id, CustomerId = other }]
        });
        await _db.SaveChangesAsync();
        await new CallStore(_db, _coverage, _repProducts, _clock).SaveAsync(
            made, Colm.Id, new CallSubmission(Guid.NewGuid(), CallChannel.InPerson, "Made the visit", [], []));
        _db.ChangeTracker.Clear();

        Dictionary<int, SnapshotLocation> found =
            (await CreateSnapshotStore().TakeAsync(Colm)).Locations.ToDictionary(shop => shop.Match.Id);

        Assert.Equal(Morning.AddDays(-3), found[closed].ClosedAt);
        Assert.Equal(new RepCover("Aoife", today.AddDays(2)), found[covered].Cover);
        Assert.Equal(new RepHandover("Aoife", true), found[left].Handover);
        Assert.Equal(new RepHandover("Aoife", false), found[made].Handover);

        // No product of the brand is the rep's to see, so it is not named.
        Assert.Equal(("Aoife", false, 0), (
            found[special].Specialist!.PrimaryRep, found[special].Specialist!.IsPrimaryRep, found[special].Specialist!.Brands.Count));

        // The website's Location page says the same.
        RepLocationStore locations = CreateLocationStore();
        foreach (int shop in shops)
        {
            RepLocation page = (await locations.FindAsync(shop, Colm.Id))!;
            Assert.Equal(
                (page.Cover, page.Handover, page.ClosedAt, page.Specialist?.PrimaryRep),
                (found[shop].Cover, found[shop].Handover, found[shop].ClosedAt, found[shop].Specialist?.PrimaryRep));
        }
    }

    [Fact]
    public async Task Should_HaveTheLatestDeadAndConvertedLeads_When_TakingSnapshot()
    {
        await _reps.SaveAsync(Colm);
        int town = await _geography.AddTownAsync("Arklow");
        Lead converted = AddLead(0, convertedAt: 60);
        AddLead(1, closedAt: 30);
        AddLead(2);
        AddLead(3, closedAt: 90, rep: "rep-aoife");
        for (int i = 0; i < LeadStore.MaxSettled - 2; i++)
            AddLead(10 + i, closedAt: -i);
        await _db.SaveChangesAsync();
        Prospect prospect = new()
        {
            SubmissionId = Guid.NewGuid(), RepId = Colm.Id, LeadId = converted.Id, Name = "Main Street Pharmacy", TownId = town,
            Notes = null, CreatedAtUtc = At(60)
        };
        _db.Prospects.Add(prospect);
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        SnapshotContent content = await CreateSnapshotStore().TakeAsync(Colm);

        Assert.Equal("Lead 2", Assert.Single(content.Leads).Description);
        Assert.Equal((LeadStore.MaxSettled, false), (content.SettledLeads.Latest.Count, content.SettledLeads.HasEarlier));
        Assert.Equal(["Lead 0", "Lead 1", "Lead 10"], content.SettledLeads.Latest.Take(3).Select(settled => settled.Lead.Description));
        SettledLead first = content.SettledLeads.Latest[0], second = content.SettledLeads.Latest[1];
        Assert.Equal((prospect.SubmissionId, "Arklow", null), (first.Prospect!.SubmissionId, first.Prospect.Town.Name, first.ClosedReason));
        Assert.Equal((new DateOnly(2026, 7, 1), "Gone", null), (second.SettledOn, second.ClosedReason, second.Prospect));

        AddLead(99, closedAt: -9999);
        await _db.SaveChangesAsync();
        content = await CreateSnapshotStore().TakeAsync(Colm);
        Assert.Equal((LeadStore.MaxSettled, true), (content.SettledLeads.Latest.Count, content.SettledLeads.HasEarlier));
        Assert.DoesNotContain(content.SettledLeads.Latest, settled => settled.Lead.Description == "Lead 99");

        Lead AddLead(int number, int? closedAt = null, int? convertedAt = null, string? rep = null)
        {
            Lead lead = new()
            {
                SubmissionId = Guid.NewGuid(), RepId = rep ?? Colm.Id, Description = $"Lead {number}", Source = "Mary",
                ActionableFrom = null, CapturedAtUtc = Morning.AddDays(-9), ClosedAtUtc = closedAt is { } closed ? At(closed) : null,
                ClosedReason = closedAt is null ? null : "Gone", ConvertedAtUtc = convertedAt is { } then ? At(then) : null
            };
            _db.Leads.Add(lead);
            return lead;
        }

        static DateTimeOffset At(int minute) => Morning.AddMinutes(minute);
    }

    [Fact]
    public async Task Should_SkipReplacementRead_When_NoProductsAreLeaving()
    {
        await _db.CatalogItems.ExecuteUpdateAsync(items =>
            items.SetProperty(item => item.MarkedAs, ProductAvailability.Active));
        _sql.Commands.Clear();
        SnapshotContent snapshot = await CreateSnapshotStore().TakeAsync(Colm);
        Assert.Empty(snapshot.Replacements);
        Assert.DoesNotContain(_sql.Commands, sql => sql.Contains("ProductReplacements"));
    }

    /// <summary>Adds a location in a town that the rep has.</summary>
    private async Task<int> AddShopAsync()
    {
        int town = await _geography.AddTownAsync("Arklow");
        var customers = new CustomerStore(_db);
        int customer = (await customers.AddAsync("Murphy Group"))!.Id;
        int shop = (await customers.AddLocationAsync(customer, "Shop", town)).Location!.Id;
        Assert.Equal(AssignStatus.Assigned, await _coverage.AssignAsync(
            new PlaceKey(CoverageLevel.Town, town), Colm, "manager", [new ExpectedMove(null, 1)]));
        return shop;
    }

    private RepLocationStore CreateLocationStore() => new(
        _db, _coverage, new LocationPositionStore(_db, _coverage, _clock), new TemporaryClosureStore(_db, _coverage, _clock),
        _repProducts, new ChainStore(_db, _coverage, _repProducts, _calendar), _calendar);

    private SnapshotStore CreateSnapshotStore()
    {
        var setups = new LocationSetupStore(_db);
        var positions = new LocationPositionStore(_db, _coverage, _clock);
        var chains = new ChainStore(_db, _coverage, _repProducts, _calendar);
        RepLocationStore locations = CreateLocationStore();
        var calls = new CallStore(_db, _coverage, _repProducts, _clock);
        var pricing = new SnapshotPricingStore(_db, _orders, _calendar);
        var leads = new LeadStore(_db, _clock, Options.Create(new LeadOptions()));
        var planner = new PlannerStore(_db, setups, new RepWorkingDayStore(_db, _reps), _calendar);
        var conflicts = new ScheduleConflictStore(_db, new ManagedAreaStore(_db), _clock);
        var locationSnapshots = new SnapshotLocationStore(
            _db,
            locations,
            _repProducts,
            calls,
            new StockSuggestionStore(_db, _coverage, _repProducts),
            setups,
            pricing,
            _orders,
            positions,
            chains,
            _calendar);
        return new SnapshotStore(
            _db,
            _reps,
            new RepHomeStore(_db, _calendar),
            _repProducts,
            pricing,
            locationSnapshots,
            leads,
            new ProspectStore(_db, _clock, leads, _geography, _repProducts),
            _geography,
            planner,
            conflicts,
            new NotSuppliedStore(_db, _repProducts, _calendar, _clock),
            new CycleEndStore(_db, _clock),
            Options.Create(new SyncReminderOptions()),
            _calendar);
    }
}
