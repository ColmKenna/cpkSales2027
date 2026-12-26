using Sales.Api.Data;
using Sales.Api.Features.Visits;

namespace Sales.Api.UnitTests;

/// <summary>Every database starts with four types, of which "Order deadline" is 1.</summary>
public sealed class DueReasonTypeStoreTests : IAsyncLifetime
{
    private OrderingTestDatabase _database = null!;
    private OrderingDbContext _db = null!;
    private DueReasonTypeStore _store = null!;

    public async ValueTask InitializeAsync()
    {
        _database = await OrderingTestDatabase.CreateAsync();
        _db = _database.CreateContext();
        _store = new DueReasonTypeStore(_db);
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        await _database.DisposeAsync();
    }

    [Fact]
    public async Task Should_RefuseATakenName_When_AddingOrChanging()
    {
        MaintainedReasonType added = (await _store.AddAsync("Stock take", DueReasonIcon.Box, DueReasonColour.Blue))!;
        await _store.SetArchivedAsync(1, true);

        Assert.Null(await _store.AddAsync("ORDER deadline", DueReasonIcon.Box, DueReasonColour.Blue));
        Assert.Equal(ChangeReasonTypeStatus.DuplicateName, (await ChangeAsync(added.Type.Id, "order deadline")).Status);
        Assert.Equal(ChangeReasonTypeStatus.NotFound, (await ChangeAsync(999, "Other")).Status);

        // Its own name in another letter case is no duplicate.
        Assert.Equal(ChangeReasonTypeStatus.Saved, (await ChangeAsync(added.Type.Id, "STOCK TAKE")).Status);
        Assert.Equal(
            ["Order deadline", "Problem to solve", "Promotion", "Range launch", "STOCK TAKE"],
            (await _store.ListAsync()).Select(item => item.Type.Name));
    }

    [Fact]
    public async Task Should_KeepACampaignsType_When_ItIsArchivedAndChanged()
    {
        _db.VisitCampaigns.Add(new VisitCampaign
        {
            Key = Guid.NewGuid(), Name = "Autumn", StartsOn = new DateOnly(2026, 10, 5), EndsOn = new DateOnly(2026, 10, 9),
            Reason = null, ReasonTypeId = 1, CreatedById = "fiona", CreatedAtUtc = DateTimeOffset.UnixEpoch,
            Outcomes = [], Visits = []
        });
        await _db.SaveChangesAsync();

        MaintainedReasonType? archived = await _store.SetArchivedAsync(1, true);

        Assert.Equal((true, 1, 0), (archived!.IsArchived, archived.Campaigns, archived.OneOffs));
        Assert.DoesNotContain(_db.DueReasonTypeChoices(), type => type.Id == 1);
        MaintainedReasonType? changed = (await ChangeAsync(1, "Last orders")).Type;
        Assert.True(changed!.IsArchived);
        Assert.Equal(
            new DueReasonTypeSummary(1, "Last orders", DueReasonIcon.Flag, DueReasonColour.Grey),
            Assert.Single(_db.CampaignSummaries()).ReasonType);
        Assert.False((await _store.SetArchivedAsync(1, false))!.IsArchived);
        Assert.Contains(_db.DueReasonTypeChoices(), type => type.Id == 1);
        Assert.Null(await _store.SetArchivedAsync(999, true));
    }

    private Task<ChangeReasonTypeResult> ChangeAsync(int id, string name) =>
        _store.ChangeAsync(id, name, DueReasonIcon.Flag, DueReasonColour.Grey);
}
