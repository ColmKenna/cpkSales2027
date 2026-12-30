using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Time.Testing;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Targets;
using Sales.Api.Features.Visits;

namespace Sales.Api.UnitTests;

public sealed class TeamPerformanceStoreTests : IAsyncLifetime
{
    private const string Colm = "rep-colm";
    private const string Aoife = "rep-aoife";
    private const string Manager = "manager-fiona";
    private static readonly DateTimeOffset Now = new(2026, 11, 26, 10, 0, 0, TimeSpan.Zero);
    private static readonly TargetPeriod Quarter = new(TargetPeriodKind.Quarter, 2026, 4);
    private static readonly DateOnly FirstDay = new(2026, 10, 1);

    private readonly BusinessCalendar _calendar = new(new FakeTimeProvider(Now));
    private readonly QueryLog _queries = new();
    private readonly List<CatalogItem> _products = [];
    private OrderingTestDatabase _database = null!;
    private OrderingDbContext _db = null!;
    private Town _town = null!, _elsewhere = null!;
    private Customer _customer = null!, _otherCustomer = null!;
    private Location _shop = null!;

    public async ValueTask InitializeAsync()
    {
        _database = await OrderingTestDatabase.CreateAsync();
        _db = _database.CreateContext();
        _db.Reps.AddRange(new Rep { Id = Colm, Name = "Colm" }, new Rep { Id = Aoife, Name = "Aoife" });
        _town = NewTown("Rathdrum");
        _elsewhere = NewTown("Tralee");
        _customer = new Customer { Name = "Murphy Group", NormalizedName = "MURPHY GROUP" };
        _otherCustomer = new Customer { Name = "Walsh Group", NormalizedName = "WALSH GROUP" };
        _shop = AddLocation("Shop");
        for (int i = 0; i < 4; i++)
            _products.Add(new CatalogItem
            {
                Id = Guid.NewGuid(), Sku = $"TEAM-{i}", Name = $"Item {i}", UnitPrice = 1m, Unit = UnitOfMeasure.Each
            });
        _db.AddRange(_customer, _otherCustomer, _elsewhere);
        _db.AddRange(_products);
        await _db.SaveChangesAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        await _database.DisposeAsync();
    }

    [Fact]
    public async Task Should_RoundEachLineAwayFromZeroInOneGroupedQuery_When_AddingUpReps()
    {
        // Adding first and rounding once would give 3.03 for the first order.
        LocationOrder halves = AddOrder(_shop, Colm, Colm, Now,
            Line(0, 1.005m, 1m), Line(1, 1.005m, 1m), Line(2, 1.005m, 1m));
        LocationOrder mixed = AddOrder(_shop, Aoife, Colm, Now,
            Line(0, 0.004m, 1m), Line(1, 2.675m, 1m), Line(1, 5m, 0m, isFree: true), Line(1, 2m, 0.55m, isReward: true),
            Line(2, 3m, null), Line(3, 99_999.999m, 12_345.67m));
        AddOrder(_shop, Colm, Aoife, Now, Line(0, 0.335m, 1m));
        AddOrder(_shop, Colm, null, Now, Line(0, 7m, 7m));
        await _db.SaveChangesAsync();

        TeamPerformance team = await ReadAsync(captured: true);

        Assert.Equal(
            [
                new TeamActual(Aoife, 0.34m, 0.335m),
                new TeamActual(Colm, CostOf(halves) + CostOf(mixed), UnitsOf(halves) + UnitsOf(mixed))
            ],
            team.Actuals.OrderBy(actual => actual.RepId, StringComparer.Ordinal));
        Assert.Equal((3.03m, 3.015m), TotalsOf(team, halves));
        Assert.Equal((CostOf(mixed), UnitsOf(mixed)), TotalsOf(team, mixed));
        (string sql, int rows) = Assert.Single(_queries.Reads, read => read.Sql.Contains("GROUP BY"));
        Assert.Contains("LocationOrderLines", sql);
        Assert.Equal(2, rows);
    }

    [Fact]
    public async Task Should_KeepCapturedOrdersWithoutLinesNewestFirst_When_ReadingCaptures()
    {
        LocationOrder older = AddOrder(_shop, Colm, Colm, Now.AddDays(-1), Line(0, 1m, 1m));
        LocationOrder empty = AddOrder(_shop, Colm, Colm, Now);
        LocationOrder tied = AddOrder(_shop, Aoife, Colm, Now, Line(0, 2m, 1m));
        AddOrder(_shop, Colm, Colm, BusinessCalendar.StartOf(FirstDay).AddSeconds(-1), Line(0, 9m, 1m));
        await _db.SaveChangesAsync();

        TeamPerformance team = await ReadAsync(captured: true);

        Assert.Equal([tied.Id, empty.Id, older.Id], team.Captures.Select(order => order.Id));
        Assert.Equal((0m, 0m), TotalsOf(team, empty));
        Assert.Equal(3, Assert.Single(_queries.Reads, read => read.Sql.Contains("CapturedAtUtc\" DESC")).Rows);
    }

    [Fact]
    public async Task Should_ReadOnlyCoverThatReachesThePeriod_When_CoverHistoryGrows()
    {
        DateOnly dayBefore = FirstDay.AddDays(-1);
        for (int i = 0; i < 5; i++)
            await AddCoverAsync(AddLocation($"Expired {i}"), visitEnds: dayBefore.AddDays(-i), absenceEnds: dayBefore);
        Location byVisit = AddLocation("Visit reaches it"), byAbsence = AddLocation("Absence reaches it");
        await AddCoverAsync(byVisit, visitEnds: FirstDay, absenceEnds: dayBefore);
        await AddCoverAsync(byAbsence, visitEnds: dayBefore, absenceEnds: FirstDay);
        Location expired = await _db.Locations.SingleAsync(l => l.Name == "Expired 0");
        DateTimeOffset onFirstDay = BusinessCalendar.StartOf(FirstDay);
        LocationOrder visit = AddOrder(byVisit, Colm, Aoife, onFirstDay);
        LocationOrder absence = AddOrder(byAbsence, Colm, Aoife, onFirstDay.AddDays(1).AddSeconds(-1));
        LocationOrder dayAfter = AddOrder(byAbsence, Colm, Aoife, onFirstDay.AddDays(1));
        LocationOrder late = AddOrder(expired, Colm, Aoife, onFirstDay);
        await _db.SaveChangesAsync();

        TeamPerformance team = await ReadAsync(captured: true);

        Assert.Equal("Covering", RoleOf(team, visit));
        Assert.Equal("Covering", RoleOf(team, absence));
        Assert.Equal("Other", RoleOf(team, dayAfter));
        Assert.Equal("Other", RoleOf(team, late));
        Assert.Equal(2, Assert.Single(_queries.Reads, read => read.Sql.Contains("AbsenceVisits")).Rows);
    }

    [Theory]
    [InlineData("customer", true)]
    [InlineData("other customer", false)]
    [InlineData("town", true)]
    [InlineData("other town", false)]
    [InlineData("county", true)]
    [InlineData("other county", false)]
    [InlineData("region", true)]
    [InlineData("other region", false)]
    [InlineData("customer in town", true)]
    [InlineData("customer in other town", false)]
    public async Task Should_MatchEveryPlaceCondition_When_ClassifyingSpecialists(string scope, bool matches)
    {
        AddAssignment(Now.AddDays(-1), null, scope switch
        {
            "customer" => new SpecialistScopeGroup { CustomerId = _customer.Id },
            "other customer" => new SpecialistScopeGroup { CustomerId = _otherCustomer.Id },
            "town" => new SpecialistScopeGroup { TownId = _town.Id },
            "other town" => new SpecialistScopeGroup { TownId = _elsewhere.Id },
            "county" => new SpecialistScopeGroup { CountyId = _town.CountyId },
            "other county" => new SpecialistScopeGroup { CountyId = _elsewhere.CountyId },
            "region" => new SpecialistScopeGroup { RegionId = _town.County.RegionId },
            "other region" => new SpecialistScopeGroup { RegionId = _elsewhere.County.RegionId },
            "customer in town" => new SpecialistScopeGroup { CustomerId = _customer.Id, TownId = _town.Id },
            _ => new SpecialistScopeGroup { CustomerId = _customer.Id, TownId = _elsewhere.Id }
        });
        LocationOrder order = AddOrder(_shop, Colm, Aoife, Now);
        LocationOrder colleague = AddOrder(_shop, Aoife, Colm, Now);
        await _db.SaveChangesAsync();

        TeamPerformance team = await ReadAsync(captured: true);

        Assert.Equal(matches ? "Specialist" : "Other", RoleOf(team, order));
        Assert.Equal("Other", RoleOf(team, colleague));
    }

    [Fact]
    public async Task Should_UseTheScopesOfTheMoment_When_AssignmentsStartOrEndInThePeriod()
    {
        DateTimeOffset start = BusinessCalendar.StartOf(FirstDay);
        AddAssignment(start.AddDays(-9), start, new SpecialistScopeGroup { CustomerId = _customer.Id });
        AddAssignment(Now.AddHours(-2), Now, new SpecialistScopeGroup { CustomerId = _customer.Id });
        LocationOrder afterFirst = AddOrder(_shop, Colm, Aoife, start);
        LocationOrder before = AddOrder(_shop, Colm, Aoife, Now.AddHours(-2).AddSeconds(-1));
        LocationOrder atStart = AddOrder(_shop, Colm, Aoife, Now.AddHours(-2));
        LocationOrder lastMoment = AddOrder(_shop, Colm, Aoife, Now.AddSeconds(-1));
        LocationOrder atEnd = AddOrder(_shop, Colm, Aoife, Now);
        await _db.SaveChangesAsync();

        TeamPerformance team = await ReadAsync(captured: true);

        Assert.Equal(["Other", "Other", "Specialist", "Specialist", "Other"],
            new[] { afterFirst, before, atStart, lastMoment, atEnd }.Select(order => RoleOf(team, order)));
        Assert.Equal(1, Assert.Single(_queries.Reads, read => read.Sql.Contains("SpecialistScopeGroups")).Rows);
    }

    [Fact]
    public async Task Should_AskForEveryProfile_When_AScopeNamesSeveral()
    {
        var large = new LocationProfile { Name = "Large", NormalizedName = "LARGE" };
        var pharmacy = new LocationProfile { Name = "Pharmacy", NormalizedName = "PHARMACY" };
        Location both = AddLocation("Both"), one = AddLocation("One"), own = AddLocation("Own");
        _db.AddRange(large, pharmacy);
        await _db.SaveChangesAsync();
        _db.LocationProfileLinks.AddRange(
            new LocationProfileLink { LocationId = both.Id, ProfileId = large.Id },
            new LocationProfileLink { LocationId = both.Id, ProfileId = pharmacy.Id },
            new LocationProfileLink { LocationId = one.Id, ProfileId = large.Id },
            new LocationProfileLink { LocationId = own.Id, ProfileId = large.Id });
        AddAssignment(Now.AddDays(-1), null, new SpecialistScopeGroup
        {
            CustomerId = _customer.Id,
            Profiles =
            [
                new SpecialistScopeProfile { ProfileId = large.Id }, new SpecialistScopeProfile { ProfileId = pharmacy.Id }
            ]
        });
        LocationOrder all = AddOrder(both, Colm, Aoife, Now);
        LocationOrder some = AddOrder(one, Colm, Aoife, Now);
        LocationOrder none = AddOrder(_shop, Colm, Aoife, Now);
        LocationOrder owned = AddOrder(own, Colm, Colm, Now);
        await _db.SaveChangesAsync();

        TeamPerformance team = await ReadAsync(captured: true);

        Assert.Equal(["Specialist", "Other", "Other", "Own location"],
            new[] { all, some, none, owned }.Select(order => RoleOf(team, order)));
        Assert.Equal(3, Assert.Single(_queries.Reads, read => read.Sql.Contains("LocationProfileLinks")).Rows);
    }

    [Fact]
    public async Task Should_NotReadScopes_When_EveryOrderIsOwnOrCovered()
    {
        await AddCoverAsync(_shop, visitEnds: _calendar.Today, absenceEnds: _calendar.Today);
        AddAssignment(Now.AddDays(-1), null, new SpecialistScopeGroup { CustomerId = _customer.Id });
        LocationOrder own = AddOrder(AddLocation("Own"), Colm, Colm, Now);
        LocationOrder covered = AddOrder(_shop, Colm, Aoife, Now);
        await _db.SaveChangesAsync();

        TeamPerformance team = await ReadAsync(captured: true);

        Assert.Equal("Own location", RoleOf(team, own));
        Assert.Equal("Covering", RoleOf(team, covered));
        Assert.DoesNotContain(_queries.Reads, read => read.Sql.Contains("Specialist"));
        Assert.DoesNotContain(_queries.Reads, read => read.Sql.Contains("LocationProfileLinks"));
    }

    private async Task<TeamPerformance> ReadAsync(bool captured)
    {
        await using OrderingDbContext db = _database.CreateContext(_queries);
        RepTargetRow[] reps =
        [
            new(Colm, "Colm", null, null, null, null, null), new(Aoife, "Aoife", null, null, null, null, null)
        ];
        var sheet = new RepTargetSheet(TargetPeriodInfo.From(Quarter, _calendar.Today), [], true, reps, false, 0, 0);
        return await new TeamPerformanceStore(db, _calendar).ReadAsync(sheet, captured: captured);
    }

    private static decimal CostOf(LocationOrder order) =>
        order.Lines.Sum(line => Quantities.Cost(line.Quantity, line.UnitPrice ?? 0m));

    private static decimal UnitsOf(LocationOrder order) =>
        order.Lines.Where(line => !line.IsFree && !line.IsReward).Sum(line => line.Quantity);

    private static (decimal Value, decimal Units) TotalsOf(TeamPerformance team, LocationOrder order)
    {
        CapturedOrder captured = team.Captures.Single(capture => capture.Id == order.Id);
        return (captured.Value, captured.Units);
    }

    private static string RoleOf(TeamPerformance team, LocationOrder order) =>
        team.Captures.Single(capture => capture.Id == order.Id).Role;

    private LocationOrderLine Line(
        int product, decimal quantity, decimal? price, bool isFree = false, bool isReward = false) => new()
    {
        ProductId = _products[product].Id, Quantity = quantity, UnitPrice = price, IsFree = isFree, IsReward = isReward
    };

    private LocationOrder AddOrder(
        Location location, string capturedBy, string? attributedTo, DateTimeOffset at, params LocationOrderLine[] lines)
    {
        var order = new LocationOrder
        {
            LocationId = location.Id, Location = location, RepId = capturedBy, AttributedRepId = attributedTo,
            State = LocationOrderState.Accepted, CapturedAtUtc = at, SubmittedAtUtc = at, AcceptedAtUtc = at,
            Revision = 1, Lines = lines
        };
        _db.LocationOrders.Add(order);
        return order;
    }

    private async Task AddCoverAsync(Location location, DateOnly visitEnds, DateOnly absenceEnds)
    {
        // Gives a new location its id.
        await _db.SaveChangesAsync();
        var due = new VisitDue
        {
            LocationId = location.Id, StartsOn = visitEnds.AddDays(-7), EndsOn = visitEnds, State = VisitDueState.Open
        };
        _db.VisitDues.Add(due);
        await _db.SaveChangesAsync();
        _db.AbsenceVisits.Add(new AbsenceVisit
        {
            Absence = new PlannedAbsence
            {
                RepId = Aoife, StartsOn = absenceEnds.AddDays(-7), EndsOn = absenceEnds,
                ChangedById = Manager, ChangedAtUtc = Now.AddDays(-90)
            },
            VisitDueId = due.Id, Decision = AbsenceDecision.Cover, CoveringRepId = Colm,
            DecidedById = Manager, DecidedAtUtc = Now.AddDays(-90)
        });
        await _db.SaveChangesAsync();
    }

    private void AddAssignment(DateTimeOffset from, DateTimeOffset? to, SpecialistScopeGroup group) =>
        _db.SpecialistAssignments.Add(new SpecialistAssignment
        {
            RepId = Colm, AssignedById = Manager, AssignedAtUtc = from, EndedAtUtc = to, Groups = [group]
        });

    private Location AddLocation(string name)
    {
        var location = new Location
        {
            CustomerId = 0, Customer = _customer, TownId = 0, Town = _town, Name = name, NormalizedName = name.ToUpperInvariant()
        };
        _db.Locations.Add(location);
        return location;
    }

    private static Town NewTown(string name) => new()
    {
        Name = name, NormalizedName = name.ToUpperInvariant(), CountyId = 0,
        County = new County
        {
            Name = $"{name} county", NormalizedName = $"{name} county".ToUpperInvariant(), RegionId = 0,
            Region = new Region { Name = $"{name} region", NormalizedName = $"{name} region".ToUpperInvariant() }
        }
    };

    /// <summary>Keeps the SQL of each query and how many rows it returned.</summary>
    private sealed class QueryLog : DbCommandInterceptor
    {
        public List<(string Sql, int Rows)> Reads { get; } = [];

        public override InterceptionResult DataReaderDisposing(
            DbCommand command, DataReaderDisposingEventData eventData, InterceptionResult result)
        {
            // The last read only finds the end.
            Reads.Add((command.CommandText, eventData.ReadCount - 1));
            return result;
        }
    }
}
