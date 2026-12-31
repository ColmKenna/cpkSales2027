using Microsoft.EntityFrameworkCore;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Tablet;
using Sales.Api.Features.Visits;

namespace Sales.Api.UnitTests;

public sealed class CallStoreTests : OrderingTestBase
{
    private const string Colm = "rep-colm";
    private const string Aoife = "rep-aoife";

    private CoverageStore _coverage = null!;
    private CallStore _store = null!;
    private PlaceKey _shop;
    private PlaceKey _otherShop;
    private Guid _plasters;
    private Guid _codeine;
    private int _group;

    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();
        var geography = new GeographyStore(_db);
        int town = await geography.AddTownAsync("Rathdrum");
        var customers = new CustomerStore(_db);
        int customer = (await customers.AddAsync("Murphy Group"))!.Id;
        _shop = await AddLocationAsync("Murphy's Pharmacy");
        _otherShop = await AddLocationAsync("Murphy's Annex");

        _coverage = new CoverageStore(_db, geography, new RepStore(_db), TimeProvider.System);
        _store = new CallStore(_db, _coverage, new RepProductStore(_db, TimeProvider.System), TimeProvider.System);
        await AssignAsync(_shop, Colm);
        await AssignAsync(_otherShop, Colm);

        var catalog = new CatalogStore(_db, TimeProvider.System);
        _plasters = (await catalog.TryAddAsync("PLA-1", "Fabric Plasters", 2m)).Item!.Id;
        _codeine = (await catalog.TryAddAsync("COD-1", "Codeine Tablets", 5m)).Item!.Id;
        var group = new RestrictionGroup { Name = "Pharmacy", NormalizedName = "PHARMACY" };
        _db.RestrictionGroups.Add(group);
        await _db.SaveChangesAsync();
        _group = group.Id;
        await new ProductStore(_db, TimeProvider.System).SetRestrictionGroupAsync(_codeine, _group);
        _db.ChangeTracker.Clear();

        async Task<PlaceKey> AddLocationAsync(string name) => new(
            CoverageLevel.Location, (await customers.AddLocationAsync(customer, name, town)).Location!.Id);
    }

    [Fact]
    public async Task Should_KeepWhatWasRecorded_When_TheCallIsSaved()
    {
        DateTimeOffset before = DateTimeOffset.UtcNow;

        SaveCallResult result = await SaveAsync(PhoneCall());

        Assert.Equal(SaveCallStatus.Saved, result.Status);
        Call call = await _db.Calls.AsNoTracking().Include(c => c.StockLines).SingleAsync();
        Assert.Equal((result.CallId, _shop.Id, Colm), (call.Id, call.LocationId, call.RepId));
        Assert.Equal((CallChannel.Phone, "New range"), (call.Channel, call.PitchNotes));
        Assert.InRange(call.CapturedAtUtc, before, DateTimeOffset.UtcNow);
        CallStockLine line = Assert.Single(call.StockLines);
        Assert.Equal((_plasters, 0, true), (line.ProductId, line.Count, line.IsLow));
    }

    [Fact]
    public async Task Should_StartOneDraftOrder_When_ProductsAreOrderedOnTheCall()
    {
        CallSubmission call = PhoneCall() with { Order = [new OrderEntry(_plasters, 6)] };

        SaveCallResult result = await SaveAsync(call);

        Assert.Equal(result, await SaveAsync(call));
        Call saved = await _db.Calls.AsNoTracking().Include(c => c.Orders).ThenInclude(o => o.Lines).SingleAsync();
        LocationOrder order = Assert.Single(saved.Orders);
        Assert.Equal((_shop.Id, Colm, LocationOrderState.Draft), (order.LocationId, order.RepId, order.State));
        Assert.Equal(saved.CapturedAtUtc, order.CapturedAtUtc);
        LocationOrderLine line = Assert.Single(order.Lines);
        Assert.Equal((_plasters, 6), (line.ProductId, line.Quantity));

        await SaveAsync(PhoneCall());
        Assert.Equal(1, await _db.LocationOrders.CountAsync());
    }

    [Fact]
    public async Task Should_ReturnTheFirstCall_When_ItIsSubmittedAgainAfterTheLocationMoved()
    {
        CallSubmission call = PhoneCall();
        SaveCallResult first = await SaveAsync(call);
        await AssignAsync(_shop, Aoife);

        Assert.Equal(first, await SaveAsync(call));
        Assert.Equal(1, await _db.Calls.CountAsync());
        Assert.Equal(SaveCallStatus.NotAssigned, (await SaveAsync(PhoneCall())).Status);
    }

    [Fact]
    public async Task Should_RefuseToLoseAChange_When_TheSubmissionIdWasUsedForSomethingElse()
    {
        var note = new CompetitorNoteEntry("Cheaper", CompetitorNoteLink.Products, [_plasters], null);
        var other = new CompetitorNoteEntry("New stand", CompetitorNoteLink.None, [], null);
        CallSubmission call = PhoneCall() with { CompetitorNotes = [note, other] };
        SaveCallResult first = await SaveAsync(call);
        Assert.Equal(first, await SaveAsync(call));

        CallSubmission[] changed =
        [
            call with { PitchNotes = "Something else" },
            call with { Channel = CallChannel.InPerson },
            call with { Stock = [] },
            call with { Stock = [new StockEntry(_plasters, 1, true)] },
            call with { Order = [new OrderEntry(_plasters, 1)] },
            call with { CompetitorNotes = [] },
            call with { CompetitorNotes = [note with { Text = "Changed" }, other] },
            call with { CompetitorNotes = [note with { ProductIds = [_codeine] }, other] },
            call with { CompetitorNotes = [other, note] }
        ];
        foreach (CallSubmission submission in changed)
            Assert.Equal(SaveCallStatus.SavedDifferently, (await SaveAsync(submission)).Status);
        Assert.Equal(SaveCallStatus.SavedDifferently, (await _store.SaveAsync(_otherShop.Id, Colm, call)).Status);
        Assert.Equal(1, await _db.Calls.CountAsync());

        // Ids are each rep's own, so another rep who sends the same one is not affected.
        await AssignAsync(_shop, Aoife);
        Assert.Equal(SaveCallStatus.Saved, (await _store.SaveAsync(_shop.Id, Aoife, call)).Status);
    }

    [Fact]
    public async Task Should_LinkToTheFirstCall_When_AFollowUpIsSaved()
    {
        int original = (await SaveAsync(PhoneCall())).CallId!.Value;
        await AssignAsync(_shop, Aoife);
        CallSubmission first = PhoneCall() with { Channel = CallChannel.InPerson, FollowUpOf = original };
        SaveCallResult saved = await _store.SaveAsync(_shop.Id, Aoife, first);
        SaveCallResult second = await _store.SaveAsync(
            _shop.Id, Aoife, PhoneCall() with { FollowUpOf = saved.CallId });

        Assert.Equal((SaveCallStatus.Saved, SaveCallStatus.Saved), (saved.Status, second.Status));
        Call[] calls = await _db.Calls.AsNoTracking().OrderBy(call => call.Id).ToArrayAsync();
        Assert.Equal([null, original, original], calls.Select(call => call.FollowUpOfId));
        Assert.Equal((CallChannel.InPerson, Aoife), (calls[1].Channel, calls[1].RepId));
        Assert.True(calls[1].CapturedAtUtc > calls[0].CapturedAtUtc);

        // Sending it again finds it, but the same call without the link is another one.
        Assert.Equal(saved, await _store.SaveAsync(_shop.Id, Aoife, first));
        Assert.Equal(
            SaveCallStatus.SavedDifferently,
            (await _store.SaveAsync(_shop.Id, Aoife, first with { FollowUpOf = null })).Status);
        Assert.Equal(3, await _db.Calls.CountAsync());
    }

    [Fact]
    public async Task Should_RefuseTheFollowUp_When_TheCallWasMadeElsewhere()
    {
        int elsewhere = (await _store.SaveAsync(_otherShop.Id, Colm, PhoneCall())).CallId!.Value;

        Assert.Equal(
            SaveCallStatus.OriginalNotFound, (await SaveAsync(PhoneCall() with { FollowUpOf = elsewhere })).Status);
        Assert.Equal(SaveCallStatus.OriginalNotFound, (await SaveAsync(PhoneCall() with { FollowUpOf = -1 })).Status);
        Assert.Equal(1, await _db.Calls.CountAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Should_FindTheOtherCopy_When_ItIsSavedFirst(bool isChanged)
    {
        CallSubmission call = PhoneCall();
        CallSubmission winner = isChanged ? call with { PitchNotes = "Something else" } : call;
        await using OrderingDbContext late = _database.CreateContext(
            new BeforeTransactionInterceptor(() => SaveAsync(winner)));
        var store = new CallStore(
            late,
            new CoverageStore(late, new GeographyStore(late), new RepStore(late), TimeProvider.System),
            new RepProductStore(late, TimeProvider.System),
            TimeProvider.System);

        SaveCallResult result = await store.SaveAsync(_shop.Id, Colm, call);

        int saved = (await _db.Calls.AsNoTracking().SingleAsync()).Id;
        Assert.Equal(
            isChanged ? new SaveCallResult(SaveCallStatus.SavedDifferently) : new(SaveCallStatus.Saved, saved), result);
    }

    [Fact]
    public async Task Should_CountButNotOrderAProduct_When_ItIsUnavailable()
    {
        await _db.CatalogItems.Where(item => item.Id == _plasters)
            .ExecuteUpdateAsync(item => item.SetProperty(i => i.HasLeftRange, true));
        CallSubmission ordering = PhoneCall(_plasters) with { Order = [new OrderEntry(_plasters, 1)] };

        Assert.Equal(SaveCallStatus.ProductUnavailable, (await SaveAsync(ordering)).Status);
        Assert.Equal(SaveCallStatus.Saved, (await SaveAsync(PhoneCall(_plasters))).Status);
    }

    [Fact]
    public async Task Should_RefuseTheCall_When_AProductIsRestrictedOrUnknown()
    {
        Assert.Equal(SaveCallStatus.ProductUnavailable, (await SaveAsync(PhoneCall(_codeine))).Status);
        Assert.Equal(SaveCallStatus.ProductUnavailable, (await SaveAsync(PhoneCall(Guid.NewGuid()))).Status);
        CallSubmission ordering = PhoneCall() with { Order = [new OrderEntry(_codeine, 1)] };
        Assert.Equal(SaveCallStatus.ProductUnavailable, (await SaveAsync(ordering)).Status);
        CallSubmission noted = PhoneCall() with
        {
            CompetitorNotes = [new CompetitorNoteEntry("Cheaper", CompetitorNoteLink.Products, [_codeine], null)]
        };
        Assert.Equal(SaveCallStatus.ProductUnavailable, (await SaveAsync(noted)).Status);
        Assert.Equal(0, await _db.Calls.CountAsync());

        await new RestrictionPermissionStore(_db).GrantAsync(Colm, _group);
        Assert.Equal(SaveCallStatus.Saved, (await SaveAsync(PhoneCall(_codeine))).Status);
    }

    [Fact]
    public async Task Should_FindARestrictedProduct_When_ThePermissionIsActiveAndTheGroupIsNotArchived()
    {
        var products = new RepProductStore(_db, TimeProvider.System);
        Assert.Empty((await products.SearchAsync(Colm, "codeine")).Items);
        await new RestrictionPermissionStore(_db).GrantAsync(Colm, _group);

        Assert.Equal("Codeine Tablets", Assert.Single((await products.SearchAsync(Colm, "codeine")).Items).Name);
        Assert.Single(await products.ReadAsync(Colm, [_codeine]));
        Assert.Empty((await products.SearchAsync(Aoife, "codeine")).Items);

        await _db.RestrictionPermissions.ExecuteUpdateAsync(p => p.SetProperty(r => r.IsActive, false));
        Assert.Empty((await products.SearchAsync(Colm, "codeine")).Items);
        await _db.RestrictionPermissions.ExecuteUpdateAsync(p => p.SetProperty(r => r.IsActive, true));
        await _db.RestrictionGroups.ExecuteUpdateAsync(g => g.SetProperty(r => r.IsArchived, true));
        Assert.Empty((await products.SearchAsync(Colm, "codeine")).Items);
        Assert.Empty(await products.ReadAsync(Colm, [_codeine]));
    }

    [Theory]
    [InlineData("plasters", 1)]
    [InlineData("  PLAST fabric ", 1)]
    [InlineData("pla-1", 1)]
    [InlineData("fabric pla-1", 1)]
    [InlineData("plasters blue", 0)]
    [InlineData("%", 0)]
    public async Task Should_FindTheProduct_When_EveryWordIsInItsNameOrCode(string search, int expected) =>
        Assert.Equal(expected, (await new RepProductStore(_db, TimeProvider.System).SearchAsync(Colm, search)).Items.Count);

    [Fact]
    public async Task Should_ReturnFixedCursorPages_When_TheSearchIsTooBroad()
    {
        for (int i = 0; i <= RepProductStore.PageLimit; i++)
            _db.CatalogItems.Add(CatalogItem.Create(Guid.NewGuid(), $"BAN-{i:D2}", $"Bandage {i:D2}", 1m));
        await _db.SaveChangesAsync();
        var products = new RepProductStore(_db, TimeProvider.System);

        RepProductMatches first = await products.SearchAsync(Colm, "bandage");

        Assert.NotNull(first.Next);
        Assert.Equal(
            Enumerable.Range(0, RepProductStore.PageLimit).Select(i => $"Bandage {i:D2}"),
            first.Items.Select(item => item.Name));
        Assert.Null((await products.SearchAsync(Colm, "bandage 07")).Next);

        RepProductMatches second = await products.SearchAsync(Colm, "bandage", cursor: first.Next);
        Assert.Equal("Bandage 20", Assert.Single(second.Items).Name);
        Assert.Null(second.Next);
    }

    [Fact]
    public async Task Should_TraverseAllPagesWithoutDuplicatesOrSkips_When_NamesRepeatAndItemsAreRestricted()
    {
        List<string> expectedSkus = [];
        for (int i = 0; i < 45; i++)
        {
            // Repeat names across page boundaries (groups of 5 share the same Name) to exercise (Name, Sku) tie-breaking.
            string name = i % 10 == 0 ? $"Crème Gauze {i / 5:D2}" : $"Gauze Pack {i / 5:D2}";
            string sku = $"GAZ-{i:D3}";
            CatalogItem item = CatalogItem.Create(Guid.NewGuid(), sku, name, 1m);
            bool restricted = i is 19 or 20 or 21 or 39 or 40;
            if (restricted)
            {
                _db.CatalogItems.Add(item);
                await _db.SaveChangesAsync();
                await _db.CatalogItems.Where(existing => existing.Id == item.Id)
                    .ExecuteUpdateAsync(existing => existing.SetProperty(c => c.RestrictionGroupId, _group));
            }
            else
            {
                _db.CatalogItems.Add(item);
                expectedSkus.Add(sku);
            }
        }

        await _db.SaveChangesAsync();
        expectedSkus = await _db.CatalogItems.AsNoTracking()
            .Where(item => expectedSkus.Contains(item.Sku))
            .OrderBy(item => item.Name)
            .ThenBy(item => item.Sku)
            .Select(item => item.Sku)
            .ToListAsync();

        var products = new RepProductStore(_db, TimeProvider.System);
        List<string> seenSkus = [];
        string? cursor = null;
        int pageCount = 0;
        do
        {
            RepProductMatches page = await products.SearchAsync(Colm, "gauze", cursor: cursor);
            pageCount++;
            Assert.InRange(page.Items.Count, 1, RepProductStore.PageLimit);
            seenSkus.AddRange(page.Items.Select(item => item.Sku));
            cursor = page.Next;
        }
        while (cursor is not null);

        Assert.Equal(2, pageCount);
        Assert.Equal(expectedSkus, seenSkus);
    }

    [Fact]
    public async Task Should_RejectMalformedCursors_When_SearchingRepProducts()
    {
        var products = new RepProductStore(_db, TimeProvider.System);
        string wrongVersion = System.Buffers.Text.Base64Url.EncodeToString([2, 1, 0, (byte)'A', (byte)'B']);
        string zeroNameLen = System.Buffers.Text.Base64Url.EncodeToString([1, 0, 0, (byte)'A', (byte)'B']);
        string emptySku = System.Buffers.Text.Base64Url.EncodeToString([1, 2, 0, (byte)'A', (byte)'B']);
        string invalidUtf8 = System.Buffers.Text.Base64Url.EncodeToString([1, 2, 0, 0xFF, 0xFE, (byte)'A']);
        string blankName = System.Buffers.Text.Base64Url.EncodeToString([1, 1, 0, (byte)' ', (byte)'A']);
        string oversized = System.Buffers.Text.Base64Url.EncodeToString(new byte[600]);

        foreach (string bad in new[] { "", "not-base64!", "AAAA", wrongVersion, zeroNameLen, emptySku, invalidUtf8, blankName, oversized })
        {
            Assert.False(RepProductStore.TryParseCursor(bad, out _));
            await Assert.ThrowsAsync<ArgumentException>(() => products.SearchAsync(Colm, "plasters", cursor: bad));
        }
    }

    [Fact]
    public async Task Should_BrowseEverythingBeneathACategory_When_TheRepMaySeeIt()
    {
        var categories = new CategoryStore(_db);
        int health = (await categories.AddAsync("Health", null)).Category!.Id;
        int firstAid = (await categories.AddAsync("First aid", health)).Category!.Id;
        int controlled = (await categories.AddAsync("Controlled", health)).Category!.Id;
        await categories.AddAsync("Empty", null);
        await SetCategoryAsync(_plasters, firstAid);
        await SetCategoryAsync(_codeine, controlled);
        var products = new RepProductStore(_db, TimeProvider.System);

        // The category that holds only a restricted product is not offered, and does not give it away.
        Assert.Equal(["Health", "Health > First aid"], await ReadPathsAsync());
        Assert.Equal([_plasters], await BrowseAsync(health));
        Assert.Empty(await BrowseAsync(controlled));
        Assert.Empty(await BrowseAsync(-1));
        Assert.Empty((await products.SearchAsync(Colm, "tablets", health)).Items);

        await new RestrictionPermissionStore(_db).GrantAsync(Colm, _group);
        Assert.Equal(["Health", "Health > Controlled", "Health > First aid"], await ReadPathsAsync());
        Assert.Equal([_codeine, _plasters], await BrowseAsync(health));

        Task SetCategoryAsync(Guid product, int category) => _db.CatalogItems.Where(item => item.Id == product)
            .ExecuteUpdateAsync(item => item.SetProperty(i => i.CategoryId, category));
        async Task<IEnumerable<string>> ReadPathsAsync() =>
            (await products.ReadCategoriesAsync(Colm)).Select(category => string.Join(" > ", category.Path));
        async Task<IEnumerable<Guid>> BrowseAsync(int category) =>
            (await products.SearchAsync(Colm, null, category)).Items.Select(item => item.Id);
    }

    [Fact]
    public async Task Should_KeepTheCategoryOnRecords_When_ItIsArchivedButNotWhenItIsRestricted()
    {
        var categories = new CategoryStore(_db);
        int health = (await categories.AddAsync("Health", null)).Category!.Id;
        int controlled = (await categories.AddAsync("Controlled", health)).Category!.Id;
        int empty = (await categories.AddAsync("Empty", controlled)).Category!.Id;
        int old = (await categories.AddAsync("Old", health)).Category!.Id;
        await _db.Categories.Where(category => category.Id == old)
            .ExecuteUpdateAsync(category => category.SetProperty(c => c.IsArchived, true));
        await _db.CatalogItems.Where(item => item.Id == _plasters)
            .ExecuteUpdateAsync(item => item.SetProperty(i => i.CategoryId, health));
        await _db.CatalogItems.Where(item => item.Id == _codeine)
            .ExecuteUpdateAsync(item => item.SetProperty(i => i.CategoryId, controlled));
        var products = new RepProductStore(_db, TimeProvider.System);

        // An empty category beneath a restricted one would give its name away in the path.
        IReadOnlyDictionary<int, IReadOnlyList<string>> paths =
            await products.ReadCategoryPathsAsync(Colm, [health, controlled, empty, old]);
        Assert.Equal([health, old], paths.Keys.Order());
        Assert.Equal(["Health", "Old"], paths[old]);
        CallSubmission archived = PhoneCall() with
        {
            CompetitorNotes = [new CompetitorNoteEntry("New stand", CompetitorNoteLink.Category, [], old)]
        };
        Assert.Equal(SaveCallStatus.ProductUnavailable, (await SaveAsync(archived)).Status);

        await new RestrictionPermissionStore(_db).GrantAsync(Colm, _group);
        Assert.Equal(4, (await products.ReadCategoryPathsAsync(Colm, [health, controlled, empty, old])).Count);
    }

    [Fact]
    public async Task Should_KeepTheRangeOnANote_When_ItIsArchivedButNotWhenItIsRestricted()
    {
        int summer = await AddRangeAsync("Summer 2026", _plasters);
        int winter = await AddRangeAsync("Winter 2026", _plasters);
        int medicines = await AddRangeAsync("Medicines", _codeine);
        int empty = await AddRangeAsync("Empty");
        var products = new RepProductStore(_db, TimeProvider.System);

        // Only active ranges with something that the rep may see can be chosen.
        Assert.Equal(["Summer 2026", "Winter 2026"], (await products.ReadRangesAsync(Colm)).Select(range => range.Name));
        foreach (int unusable in new[] { medicines, empty, 999 })
            Assert.Equal(SaveCallStatus.ProductUnavailable, (await SaveAsync(About(unusable))).Status);
        Assert.Equal(SaveCallStatus.ProductUnavailable, (await SaveAsync(About(summer, medicines))).Status);

        await new RestrictionPermissionStore(_db).GrantAsync(Colm, _group);
        CallSubmission call = About(summer, medicines, summer);
        SaveCallResult saved = await SaveAsync(call);
        Assert.Equal(SaveCallStatus.Saved, saved.Status);
        await ArchiveRangeAsync(summer);
        await _db.RestrictionPermissions.ExecuteUpdateAsync(p => p.SetProperty(r => r.IsActive, false));

        // Sending it again finds it, and another range makes it another call.
        Assert.Equal(saved, await SaveAsync(call));
        Assert.Equal(
            SaveCallStatus.SavedDifferently,
            (await SaveAsync(call with { CompetitorNotes = About(winter, medicines, summer).CompetitorNotes })).Status);
        Assert.Equal(SaveCallStatus.ProductUnavailable, (await SaveAsync(About(summer))).Status);

        LinkedNote[] notes = await _db.CompetitorNotes.AsNoTracking().OrderBy(note => note.Number)
            .Select(note => new LinkedNote(note.Number, note.Text, note.Link, new List<Guid>(), note.CategoryId, note.RangeId))
            .ToArrayAsync();
        var archived = new SavedNoteRange("Summer 2026", true);
        Assert.Equal([archived, null, archived], (await products.DescribeNotesAsync(Colm, notes)).Select(note => note.Range));
        Assert.Equal(
            [archived, new SavedNoteRange("Medicines", false), archived],
            (await products.DescribeNotesAsync(null, notes)).Select(note => note.Range));
    }

    [Fact]
    public async Task Should_SaveANoteFromATablet_When_ItsRangeWasArchivedSince()
    {
        int summer = await AddRangeAsync("Summer 2026", _plasters);
        CallSubmission call = await CapturedAsync(DateTimeOffset.UtcNow.AddDays(-1), [_plasters]);
        await ArchiveRangeAsync(summer);

        Assert.Equal(
            SaveCallStatus.ProductUnavailable,
            (await SaveAsync(call with { CompetitorNotes = About(999).CompetitorNotes })).Status);
        Assert.Equal(
            SaveCallStatus.Saved, (await SaveAsync(call with { CompetitorNotes = About(summer).CompetitorNotes })).Status);
        Assert.Equal(summer, (await _db.CompetitorNotes.AsNoTracking().SingleAsync()).RangeId);
    }

    [Fact]
    public async Task Should_SaveACallFromATablet_When_EverythingChangedSinceTheRepRecordedIt()
    {
        DateTimeOffset at = DateTimeOffset.UtcNow.AddDays(-2);
        CallSubmission call = await CapturedAsync(at, [_codeine]) with
        {
            CompetitorNotes = [new CompetitorNoteEntry("Cheaper", CompetitorNoteLink.Products, [_plasters], null)]
        };
        await AssignAsync(_shop, Aoife);
        _db.PermanentClosures.Add(new PermanentClosure
        {
            LocationId = _shop.Id, ClosedById = "head-office", ClosedAtUtc = DateTimeOffset.UtcNow
        });
        await _db.SaveChangesAsync();
        Assert.Equal(SaveCallStatus.NotAssigned, (await SaveAsync(call with { Captured = null })).Status);

        SaveCallResult result = await SaveAsync(call);

        Assert.Equal(SaveCallStatus.Saved, result.Status);
        Assert.Equal(result, await SaveAsync(call));
        Call saved = await _db.Calls.AsNoTracking().SingleAsync();
        Assert.Equal((Colm, at, call.Captured!.SnapshotId), (saved.RepId, saved.CapturedAtUtc, saved.SnapshotId));
        Assert.Equal(
            [CaptureChange.LocationReassigned, CaptureChange.LocationClosed],
            await _store.ReadChangesAsync(result.CallId!.Value, Colm));
    }

    [Theory]
    [InlineData(-10, -3)] // Before the snapshot.
    [InlineData(5, 0)]
    public async Task Should_KeepTheTimePossible_When_TheTabletsClockIsWrong(int saidDays, int expectedDays)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        CallSubmission call = await CapturedAsync(now.AddDays(saidDays), [_plasters], now.AddDays(-3));

        await SaveAsync(call);

        DateTimeOffset at = (await _db.Calls.AsNoTracking().SingleAsync()).CapturedAtUtc;
        Assert.InRange(at, now.AddDays(expectedDays).AddSeconds(-1), now.AddDays(expectedDays).AddMinutes(1));
    }

    [Fact]
    public async Task Should_RefuseACallFromATablet_When_ItsSnapshotDoesNotAllowIt()
    {
        CallSubmission call = await CapturedAsync(DateTimeOffset.UtcNow, [_plasters]);
        await AssignAsync(_shop, Aoife);

        CallSubmission unknown = call with { Captured = new OfflineCapture(Guid.NewGuid(), DateTimeOffset.UtcNow) };
        Assert.Equal(SaveCallStatus.NotInSnapshot, (await SaveAsync(unknown)).Status);
        Assert.Equal(SaveCallStatus.NotInSnapshot, (await _store.SaveAsync(_shop.Id, Aoife, call)).Status);
        Assert.Equal(SaveCallStatus.NotInSnapshot, (await _store.SaveAsync(_otherShop.Id, Colm, call)).Status);
        CallSubmission noProduct = call with { Stock = [new StockEntry(Guid.NewGuid(), 0, true)] };
        Assert.Equal(SaveCallStatus.ProductUnavailable, (await SaveAsync(noProduct)).Status);
        Assert.Equal(0, await _db.Calls.CountAsync());
    }

    [Fact]
    public async Task Should_KeepBothCorrectionAndCall_When_ATabletSendsItAgainAfterTheWebsiteChangedIt()
    {
        CallSubmission call = await CapturedAsync(DateTimeOffset.UtcNow, [_plasters]);
        SaveCallResult first = await SaveAsync(call);
        await _db.Calls.ExecuteUpdateAsync(set => set
            .SetProperty(c => c.PitchNotes, "Corrected").SetProperty(c => c.Revision, 1));
        _db.ChangeTracker.Clear();

        Assert.Equal(first, await SaveAsync(call));
        Assert.Equal("Corrected", (await _db.Calls.AsNoTracking().SingleAsync()).PitchNotes);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Should_CompleteTheOneOffOnlyWhileItWaits_When_ACallComesFromATablet(bool isWaiting)
    {
        DateOnly today = new BusinessCalendar(TimeProvider.System).Today;
        var visit = new VisitDue
        {
            LocationId = _shop.Id, IsOneOff = true, StartsOn = today.AddDays(-5), EndsOn = today.AddDays(5),
            State = isWaiting ? VisitDueState.Open : VisitDueState.Cancelled
        };
        _db.VisitDues.Add(visit);
        await _db.SaveChangesAsync();
        CallSubmission call = await CapturedAsync(DateTimeOffset.UtcNow.AddDays(-1), [_plasters]) with
        {
            Channel = CallChannel.InPerson, OneOffVisitId = visit.Id
        };

        SaveCallResult result = await SaveAsync(call);

        Assert.Equal(SaveCallStatus.Saved, result.Status);
        VisitDue after = await _db.VisitDues.AsNoTracking().SingleAsync();
        Assert.Equal(isWaiting ? VisitDueState.Done : VisitDueState.Cancelled, after.State);
        Assert.Equal(isWaiting ? result.CallId : null, after.CallId);
        CaptureChange[] changes = isWaiting ? [] : [CaptureChange.VisitSettled];
        Assert.Equal(changes, await _store.ReadChangesAsync(result.CallId!.Value, Colm));
    }

    [Fact]
    public async Task Should_KeepOnlyVisibleReplacements_When_SavingCallWithReplacedProducts()
    {
        Guid replacement = (await new CatalogStore(_db, TimeProvider.System).TryAddAsync("REP-1", "Replacement", 2m)).Item!.Id;
        CallSubmission submission = PhoneCall() with
        {
            Order = [new OrderEntry(_plasters, 2)],
            Replaced =
            [
                new ReplacedProduct(_plasters, replacement),
                new ReplacedProduct(_plasters, replacement),
                new ReplacedProduct(_codeine, replacement)
            ]
        };

        SaveCallResult result = await SaveAsync(submission);

        Assert.Equal(SaveCallStatus.Saved, result.Status);
        OrderReplacement kept = Assert.Single(await _db.OrderReplacements.AsNoTracking().ToListAsync());
        Assert.Equal((_plasters, replacement), (kept.ProductId, kept.ReplacementId));
    }

    /// <summary>A phone Call that Colm recorded on a tablet, whose snapshot has only his shop.</summary>
    private async Task<CallSubmission> CapturedAsync(DateTimeOffset at, Guid[] stock, DateTimeOffset? takenAt = null)
    {
        var snapshot = new RepSnapshot
        {
            Id = Guid.NewGuid(), RepId = Colm, TakenAtUtc = takenAt ?? DateTimeOffset.UtcNow.AddDays(-3),
            LocationIds = [_shop.Id]
        };
        _db.RepSnapshots.Add(snapshot);
        await _db.SaveChangesAsync();
        return PhoneCall() with
        {
            Stock = [.. stock.Select(id => new StockEntry(id, 0, true))], Captured = new OfflineCapture(snapshot.Id, at)
        };
    }

    /// <summary>A call with a competitor note about each range.</summary>
    private CallSubmission About(params int[] ranges) => PhoneCall() with
    {
        CompetitorNotes =
            [.. ranges.Select(range => new CompetitorNoteEntry("Cheaper", CompetitorNoteLink.Range, [], null, range))]
    };

    private async Task<int> AddRangeAsync(string name, params Guid[] products) =>
        (await new ProductRangeStore(_db).CreateAsync(name, products.ToHashSet())).Range!.Id;

    private Task ArchiveRangeAsync(int range) => _db.ProductRanges.Where(r => r.Id == range)
        .ExecuteUpdateAsync(r => r.SetProperty(row => row.IsArchived, true));

    private CallSubmission PhoneCall(Guid? product = null) =>
        new(Guid.NewGuid(), CallChannel.Phone, "New range", [new StockEntry(product ?? _plasters, 0, true)], []);

    private Task<SaveCallResult> SaveAsync(CallSubmission call) => _store.SaveAsync(_shop.Id, Colm, call);

    private async Task AssignAsync(PlaceKey place, string repId)
    {
        await _coverage.AssignFromPreviewAsync(place, new StaffMember(repId, repId, null));
    }
}
