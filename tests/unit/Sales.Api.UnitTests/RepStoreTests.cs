using Microsoft.EntityFrameworkCore;
using Sales.Api.Auth;
using Sales.Api.Features.Coverage;

namespace Sales.Api.UnitTests;

public sealed class RepStoreTests
{
    [Fact]
    public async Task Should_ReadOnceAndSaveOnceForNewReps_ThenSkipUnchangedNames()
    {
        await using var database = await OrderingTestDatabase.CreateAsync();
        int saves = 0;
        var commands = new CommandCounter();
        await using var db = database.CreateContext(commands, new BeforeSaveInterceptor(() =>
        {
            saves++;
            return Task.CompletedTask;
        }));
        var store = new RepStore(db);
        await store.SaveRangeAsync([]);
        Assert.Equal(0, commands.Count);
        string longName = new('x', Rep.MaxNameLength + 1);
        StaffMember[] team =
        [
            new("rep-a", longName, null), new("REP-A", "Brian", null), new("rep-a", "Duplicate", null),
            .. Enumerable.Range(1, 20).Select(i => new StaffMember($"rep-{i}", $"Name {i}", null))
        ];
        await store.SaveRangeAsync(team);
        Assert.Equal(1, saves);
        int before = commands.Count;
        await store.SaveRangeAsync(team);
        Assert.Equal(before + 1, commands.Count);
        Assert.Equal(1, saves);
        var names = await db.Reps.AsNoTracking().ToDictionaryAsync(rep => rep.Id, rep => rep.Name);
        Assert.Equal(22, names.Count);
        Assert.Equal(longName[..Rep.MaxNameLength], names["rep-a"]);
        Assert.Equal("Brian", names["REP-A"]);
    }

    [Fact]
    public async Task Should_ChangeOnlyTheName_When_AllowancesAndWorkingDaysAreSet()
    {
        await using var database = await OrderingTestDatabase.CreateAsync();
        var commands = new CommandCounter();
        await using var db = database.CreateContext(commands);
        db.Reps.AddRange(new Rep
        {
            Id = "a", Name = "aoife", DiscountPercent = 7.5m, FreePerMonth = 6, FreeRevision = 42,
            WorkingDayMinutes = 420, TravelMinutes = 25
        }, new Rep { Id = "b", Name = "Brian" });
        await db.SaveChangesAsync();
        int before = commands.Count;
        await new RepStore(db).SaveRangeAsync([new("a", "Aoife", null), new("b", "Brian", null)]);
        Assert.Equal(before + 2, commands.Count);
        Rep saved = await db.Reps.AsNoTracking().SingleAsync(rep => rep.Id == "a");
        Assert.Equal(("Aoife", 7.5m, 6, 42, 420, 25), (saved.Name, saved.DiscountPercent, saved.FreePerMonth,
            saved.FreeRevision, saved.WorkingDayMinutes, saved.TravelMinutes));
    }

    [Fact]
    public async Task Should_RecoverTheWholeBatch_When_AnotherRequestInsertsOneRepFirst()
    {
        await using var database = await OrderingTestDatabase.CreateAsync();
        await using var other = database.CreateContext();
        bool raced = false;
        await using var db = database.CreateContext(new BeforeSaveInterceptor(async () =>
        {
            if (raced)
                return;
            raced = true;
            await new RepStore(other).SaveAsync(new StaffMember("b", "Earlier", null));
        }));
        await new RepStore(db).SaveRangeAsync([new("a", "Aoife", null), new("b", "Brian", null)]);
        Assert.Equal(["Aoife", "Brian"], await db.Reps.AsNoTracking().OrderBy(r => r.Id).Select(r => r.Name).ToListAsync());
    }
}
