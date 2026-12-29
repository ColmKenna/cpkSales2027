using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Targets;
using Sales.Api.Features.Visits;

namespace Sales.Api.UnitTests;

public sealed class RepRangeTargetStoreTests : IAsyncLifetime
{
    private const string Fiona = "manager-fiona";
    private static readonly StaffMember[] SixReps =
    [
        new("rep-1", "Aoife", "aoife@example.com"),
        new("rep-2", "Brian", "brian@example.com"),
        new("rep-3", "Colm", "colm@example.com"),
        new("rep-4", "Deirdre", "deirdre@example.com"),
        new("rep-5", "Eoin", "eoin@example.com"),
        new("rep-6", "Niamh", "niamh@example.com")
    ];

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2027, 4, 8, 9, 0, 0, TimeSpan.Zero));
    private OrderingTestDatabase _database = null!;
    private OrderingDbContext _db = null!;
    private RepTargetStore _repStore = null!;
    private RepRangeTargetStore _rangeStore = null!;
    private int _summer2027, _winter2027, _archivedRange;

    public async ValueTask InitializeAsync()
    {
        _database = await OrderingTestDatabase.CreateAsync();
        _db = _database.CreateContext();
        var geography = new GeographyStore(_db);
        var reps = new RepStore(_db);
        var areas = new ManagedAreaStore(_db);
        var coverage = new CoverageStore(_db, geography, reps, _clock);
        var filter = new TargetRepFilter(_db, areas);
        var calendar = new BusinessCalendar(_clock);
        _repStore = new RepTargetStore(_db, filter, reps, calendar, _clock);
        _rangeStore = new RepRangeTargetStore(_db, filter, reps, calendar, _clock);

        var summer = new ProductRange { Name = "Summer 2027", NormalizedName = "SUMMER 2027" };
        var winter = new ProductRange { Name = "Winter 2027", NormalizedName = "WINTER 2027" };
        var old = new ProductRange { Name = "Spring 2025", NormalizedName = "SPRING 2025", IsArchived = true };
        _db.ProductRanges.AddRange(summer, winter, old);
        await _db.SaveChangesAsync();
        _summer2027 = summer.Id;
        _winter2027 = winter.Id;
        _archivedRange = old.Id;

        int leinster = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int dublin = (await geography.AddAsync("Dublin", leinster, null)).Place!.Id;
        int town = (await geography.AddAsync("Swords", leinster, dublin)).Place!.Id;
        var customers = new CustomerStore(_db);
        int customer = (await customers.AddAsync("Pharmacy Group"))!.Id;
        for (int i = 0; i < SixReps.Length; i++)
        {
            int loc = (await customers.AddLocationAsync(customer, $"Shop {i + 1}", town)).Location!.Id;
            await coverage.AssignAsync(new PlaceKey(CoverageLevel.Location, loc), SixReps[i], Fiona, [new ExpectedMove(null, 1)]);
        }

        Assert.True(await areas.SetAsync(Fiona, [new PlaceKey(CoverageLevel.Region, leinster)]));
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        await _database.DisposeAsync();
    }

    [Fact]
    public async Task Should_StoreOnlyTargetedReps_When_FourOfSixSetAndTwoLeftBlank()
    {
        TargetPeriod q2 = new(TargetPeriodKind.Quarter, 2027, 2);

        SaveRepRangeResult saved = await _rangeStore.SaveAsync(Fiona, SixReps, _summer2027, q2,
        [
            new RepTargetEntry(SixReps[0].Id, 12000m, null),
            new RepTargetEntry(SixReps[1].Id, 8500m, 100m),
            new RepTargetEntry(SixReps[2].Id, null, 200m),
            new RepTargetEntry(SixReps[3].Id, 5000m, null),
            new RepTargetEntry(SixReps[4].Id, null, null),
            new RepTargetEntry(SixReps[5].Id, null, null)
        ]);

        Assert.Equal(SaveRepRangeStatus.Saved, saved.Status);
        Assert.Equal(new SavedRepRangeTargets(_summer2027, "Summer 2027", "2027-Q2", 4, 0), saved.Saved);
        Assert.Equal(4, await _db.RepRangeTargets.CountAsync(t => t.RangeId == _summer2027));

        RepRangeTargetSheet sheet = (await _rangeStore.ReadSheetAsync(Fiona, SixReps, _summer2027, q2, everywhere: false))!;
        Assert.Equal(4, sheet.SelectedRange!.TargetedRepCount);
        Assert.Equal(2, sheet.Reps.Count(r => r.ValueTarget is null && r.UnitsTarget is null));

        // Clearing one rep removes its row leaving 3.
        await _rangeStore.SaveAsync(Fiona, SixReps, _summer2027, q2, [new RepTargetEntry(SixReps[3].Id, null, null)]);
        Assert.Equal(3, await _db.RepRangeTargets.CountAsync(t => t.RangeId == _summer2027));
    }

    [Fact]
    public async Task Should_IsolateRangeTargetsFromOtherRangesAndOverallRepTargets()
    {
        TargetPeriod q2 = new(TargetPeriodKind.Quarter, 2027, 2);
        await _repStore.SaveAsync(Fiona, SixReps, q2, [new RepTargetEntry(SixReps[0].Id, 50000m, null)]);
        await _rangeStore.SaveAsync(Fiona, SixReps, _summer2027, q2, [new RepTargetEntry(SixReps[0].Id, 12000m, null)]);
        await _rangeStore.SaveAsync(Fiona, SixReps, _winter2027, q2, [new RepTargetEntry(SixReps[0].Id, 8000m, 50m)]);

        Assert.Equal(50000m, (await _db.RepTargets.SingleAsync()).ValueTarget);
        Assert.Equal(12000m, (await _db.RepRangeTargets.SingleAsync(t => t.RangeId == _summer2027)).ValueTarget);
        Assert.Equal(8000m, (await _db.RepRangeTargets.SingleAsync(t => t.RangeId == _winter2027)).ValueTarget);
    }

    [Fact]
    public async Task Should_CarryForwardForThatRangeOnlyAndKeepBlanksBlank()
    {
        TargetPeriod q2 = new(TargetPeriodKind.Quarter, 2027, 2);
        TargetPeriod q3 = new(TargetPeriodKind.Quarter, 2027, 3);

        await _rangeStore.SaveAsync(Fiona, SixReps, _summer2027, q2,
        [
            new RepTargetEntry(SixReps[0].Id, 10000m, 100m),
            new RepTargetEntry(SixReps[1].Id, 9000m, null)
        ]);
        await _rangeStore.SaveAsync(Fiona, SixReps, _summer2027, q3,
        [
            new RepTargetEntry(SixReps[2].Id, 4000m, null)
        ]);

        CarryForwardRangeResult copied = await _rangeStore.CarryForwardAsync(
            Fiona, SixReps, _summer2027, q3, [.. SixReps.Select(r => r.Id)], everywhere: false);
        Assert.Equal(CarryForwardRangeStatus.Copied, copied.Status);
        Assert.Equal(2, copied.CopiedCount);
        Assert.Equal(2, await _db.RepRangeTargets.CountAsync(t => t.RangeId == _summer2027 && t.PeriodNumber == 3));
        Assert.False(await _db.RepRangeTargets.AnyAsync(t => t.RepId == SixReps[2].Id && t.PeriodNumber == 3));
        Assert.Equal(0, await _db.RepRangeTargets.CountAsync(t => t.RangeId == _winter2027));
    }

    [Fact]
    public async Task Should_AllowReadingArchivedRangeButRefuseEditsAndUnknownIds()
    {
        TargetPeriod q2 = new(TargetPeriodKind.Quarter, 2027, 2);
        Assert.Null(await _rangeStore.ReadSheetAsync(Fiona, SixReps, 99999, q2, everywhere: false));
        Assert.Equal(SaveRepRangeStatus.UnknownRange,
            (await _rangeStore.SaveAsync(Fiona, SixReps, 99999, q2, [])).Status);
        Assert.Equal(SaveRepRangeStatus.ArchivedRange,
            (await _rangeStore.SaveAsync(Fiona, SixReps, _archivedRange, q2, [new RepTargetEntry(SixReps[0].Id, 1000m, null)])).Status);
        Assert.Equal(CarryForwardRangeStatus.ArchivedRange,
            (await _rangeStore.CarryForwardAsync(Fiona, SixReps, _archivedRange, q2, null, everywhere: false)).Status);

        RepRangeTargetSheet? archivedSheet = await _rangeStore.ReadSheetAsync(Fiona, SixReps, _archivedRange, q2, everywhere: false);
        Assert.NotNull(archivedSheet);
        Assert.True(archivedSheet.SelectedRange!.IsArchived);
        Assert.False(archivedSheet.CanCarryForward);
    }

    [Fact]
    public async Task Should_SelectDefaultActiveRangeAndIncludeArchivedRangeWithTargets_When_ReadingSheet()
    {
        TargetPeriod q2 = new(TargetPeriodKind.Quarter, 2027, 2);
        RepRangeTargetSheet defaultSheet = (await _rangeStore.ReadSheetAsync(Fiona, SixReps, null, q2, everywhere: false))!;
        Assert.Equal(_summer2027, defaultSheet.SelectedRange!.Id);
        Assert.DoesNotContain(defaultSheet.Ranges, r => r.Id == _archivedRange);

        _db.RepRangeTargets.Add(new RepRangeTarget
        {
            RepId = SixReps[0].Id, RangeId = _archivedRange,
            PeriodKind = q2.Kind, Year = q2.Year, PeriodNumber = q2.Number,
            ValueTarget = 2500m, UpdatedById = Fiona, UpdatedAtUtc = _clock.GetUtcNow()
        });
        await _db.SaveChangesAsync();

        RepRangeTargetSheet withArchived = (await _rangeStore.ReadSheetAsync(Fiona, SixReps, null, q2, everywhere: false))!;
        TargetRangeOption archivedOption = withArchived.Ranges.Single(r => r.Id == _archivedRange);
        Assert.True(archivedOption.IsArchived);
        Assert.Equal(1, archivedOption.TargetedRepCount);
    }
}
