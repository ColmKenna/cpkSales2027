using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Sales.Api.Data;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Prospecting;

namespace Sales.Api.UnitTests;

/// <summary>It is half past midnight on Friday 9 October in Ireland, and still Thursday in UTC.</summary>
public sealed class ProspectStoreTests : IAsyncLifetime
{
    private const string Colm = "rep-colm";

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 10, 8, 23, 30, 0, TimeSpan.Zero));
    private OrderingTestDatabase _database = null!;
    private OrderingDbContext _db = null!;
    private GeographyStore _geography = null!;
    private LeadStore _leads = null!;
    private ProspectStore _store = null!;
    private int _region;
    private int _wicklow;
    private int _arklow;

    public async ValueTask InitializeAsync()
    {
        _database = await OrderingTestDatabase.CreateAsync();
        _db = _database.CreateContext();
        _geography = new GeographyStore(_db);
        _leads = Leads(_db);
        _store = Prospects(_db);
        _region = (await _geography.AddAsync("Leinster", null, null)).Place!.Id;
        _wicklow = (await _geography.AddAsync("Wicklow", _region, null)).Place!.Id;
        _arklow = await AddTownAsync("Arklow", _wicklow);
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        await _database.DisposeAsync();
    }

    [Fact]
    public async Task Should_ConvertTheLead_When_ItsProspectIsSaved()
    {
        LeadSummary lead = await CaptureAsync();
        ProspectEntry entry = Entry(lead.Id);

        CreateProspectResult created = await _store.CreateAsync(Colm, entry);

        Assert.Equal(CreateProspectStatus.Created, created.Status);
        Assert.Equal(new TownSummary(_arklow, "Arklow", "Wicklow", "Leinster"), created.Prospect!.Town);
        LeadSummary converted = Assert.Single((await _leads.ListAsync(Colm)).Leads);
        Assert.Equal(
            lead with { State = LeadState.Converted, ConvertedOn = new DateOnly(2026, 10, 9), Prospect = created.Prospect },
            converted);
        Prospect saved = await _db.Prospects.AsNoTracking().SingleAsync();
        Assert.Equal((Colm, "Main Street Pharmacy", "Ask for Mary"), (saved.RepId, saved.Name, saved.Notes));

        // It stays converted, however long ago that was, and can't be worked any more.
        _clock.Advance(TimeSpan.FromDays(100));
        Assert.Equal(new LeadChange(converted, false), await _leads.FollowUpAsync(Colm, lead.Id));
        Assert.Equal(new LeadChange(converted, false), await _leads.CloseAsync(Colm, lead.Id, "Unit never opened"));
        Assert.Equal(LeadState.Converted, (await _store.StartAsync(Colm, lead.Id))!.Lead.State);
    }

    [Fact]
    public async Task Should_SaveOneProspect_When_TheSameOneIsSentAgain()
    {
        ProspectEntry entry = Entry((await CaptureAsync()).Id);
        CreateProspectResult created = await _store.CreateAsync(Colm, entry);

        Assert.Equal(created, await _store.CreateAsync(Colm, entry));
        var refused = new CreateProspectResult(CreateProspectStatus.Refused);
        Assert.Equal(refused, await _store.CreateAsync(Colm, entry with { Name = "Another" }));
        Assert.Equal(refused, await _store.CreateAsync(Colm, entry with { SubmissionId = Guid.NewGuid() }));
        Assert.Equal(refused, await _store.CreateAsync(Colm, entry with { LeadId = (await CaptureAsync()).Id }));
        Assert.Equal(1, await _db.Prospects.CountAsync());
    }

    [Fact]
    public async Task Should_RefuseAndSaveNothing_When_TheLeadOrTownCantBeUsed()
    {
        LeadSummary scheduled = await CaptureAsync(actionableFrom: new DateOnly(2026, 10, 10));
        LeadSummary dead = await CaptureAsync();
        await _leads.CloseAsync(Colm, dead.Id, "Unit never opened");
        LeadSummary active = await CaptureAsync();
        int archived = await AddTownAsync("Aughrim", _wicklow);
        await _geography.SetTownArchivedAsync(archived, true);

        Assert.Equal(CreateProspectStatus.Refused, await CreateAsync(Entry(scheduled.Id)));
        Assert.Equal(CreateProspectStatus.Refused, await CreateAsync(Entry(dead.Id)));
        Assert.Equal(CreateProspectStatus.TownNotFound, await CreateAsync(Entry(active.Id) with { TownId = archived }));
        Assert.Equal(CreateProspectStatus.TownNotFound, await CreateAsync(Entry(active.Id) with { TownId = 0 }));
        Assert.Equal(CreateProspectStatus.LeadNotFound, await CreateAsync(Entry(active.Id), "rep-aoife"));
        Assert.Null(await _store.StartAsync("rep-aoife", active.Id));

        Assert.False(await _db.Prospects.AnyAsync());
        Assert.Equal([active, dead with { State = LeadState.Dead, ClosedOn = new DateOnly(2026, 10, 9), ClosedReason = "Unit never opened" }, scheduled],
            (await _leads.ListAsync(Colm)).Leads);

        // A stale lead can be visited, and a scheduled one once its day comes.
        _clock.Advance(TimeSpan.FromDays(60));
        Assert.Equal(CreateProspectStatus.Created, await CreateAsync(Entry(active.Id)));
        Assert.Equal(CreateProspectStatus.Created, await CreateAsync(Entry(scheduled.Id)));

        async Task<CreateProspectStatus> CreateAsync(ProspectEntry entry, string repId = Colm) =>
            (await _store.CreateAsync(repId, entry)).Status;
    }

    [Fact]
    public async Task Should_LeaveTheLeadOpen_When_SavingTheProspectFails()
    {
        LeadSummary lead = await CaptureAsync();
        await using OrderingDbContext db = _database.CreateContext(
            new BeforeSaveInterceptor(() => throw new InvalidOperationException("The database is gone.")));

        await Assert.ThrowsAsync<InvalidOperationException>(() => Prospects(db).CreateAsync(Colm, Entry(lead.Id)));

        Assert.Equal([lead], (await _leads.ListAsync(Colm)).Leads);
    }

    [Theory]
    [InlineData("New chemist, Main Street Arklow", "Arklow")]
    [InlineData("New chemist in ARKLOW. ", "Arklow")]
    [InlineData("New vet, Newtown", "Newtown, Newtown")]
    [InlineData("New chemist, Arklow, beside the bank", "")]
    [InlineData("The old Barklow", "")]
    [InlineData("New chemist, Aughrim", "")]
    public async Task Should_OfferTheTownThatTheLeadEndsWith_When_ItIsVisited(string description, string expected)
    {
        await AddTownAsync("Newtown", _wicklow);
        await AddTownAsync("Newtown", (await _geography.AddAsync("Kildare", _region, null)).Place!.Id);
        await _geography.SetTownArchivedAsync(await AddTownAsync("Aughrim", _wicklow), true);

        ProspectStart start = (await _store.StartAsync(Colm, (await CaptureAsync(description)).Id))!;

        Assert.Equal(expected, string.Join(", ", start.Towns.Items.Select(town => town.Name)));
    }

    [Fact]
    public async Task Should_KeepTheTown_When_AProspectIsInIt()
    {
        await _store.CreateAsync(Colm, Entry((await CaptureAsync()).Id));

        Assert.False((await _geography.FindTownAsync(_arklow))!.CanDelete);
        Assert.Equal(DeleteTownStatus.InUse, (await _geography.DeleteTownAsync(_arklow)).Status);
    }

    private async Task<int> AddTownAsync(string name, int county) =>
        (await _geography.AddAsync(name, _region, county)).Place!.Id;

    private async Task<LeadSummary> CaptureAsync(
        string description = "New chemist, Main Street Arklow", DateOnly? actionableFrom = null) =>
        (await _leads.CaptureAsync(
            Colm, new LeadEntry(Guid.NewGuid(), description, "Mentioned by Murphy's Rathdrum", actionableFrom)))!;

    private ProspectEntry Entry(int leadId) =>
        new(Guid.NewGuid(), leadId, "Main Street Pharmacy", _arklow, "Ask for Mary");

    private LeadStore Leads(OrderingDbContext db) => new(db, _clock, Options.Create(new LeadOptions()));

    private ProspectStore Prospects(OrderingDbContext db) => new(db, _clock, Leads(db), new GeographyStore(db));
}
