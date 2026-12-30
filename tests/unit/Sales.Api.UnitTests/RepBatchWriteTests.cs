using System.Data.Common;
using System.Diagnostics;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Time.Testing;
using Sales.Api.Auth;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Targets;
using Sales.Api.Features.Visits;

namespace Sales.Api.UnitTests;

public sealed class RepBatchWriteTests(ITestOutputHelper output)
{
    [Fact]
    public async Task Should_SyncTwentyExistingRepsTogether_When_WritingTargetsAndCampaigns()
    {
        await using var database = await OrderingTestDatabase.CreateAsync();
        var commands = new RepCommands();
        await using var db = database.CreateContext(commands);
        var clock = new FakeTimeProvider(new DateTimeOffset(2027, 4, 8, 9, 0, 0, TimeSpan.Zero));
        var calendar = new BusinessCalendar(clock);
        var reps = new RepStore(db);
        var areas = new ManagedAreaStore(db);
        var filter = new TargetRepFilter(db, areas);
        var team = new RepTargetStore(db, filter, reps, calendar, clock);
        var ranges = new RepRangeTargetStore(db, filter, reps, calendar, clock);
        var campaigns = new CampaignStore(db, areas, reps, clock);
        var range = new ProductRange { Name = "Summer", NormalizedName = "SUMMER" };
        StaffMember[] members = [.. Enumerable.Range(1, 20).Select(i => new StaffMember($"id-{i}", $"Rep {i}", null))];
        db.ProductRanges.Add(range);
        db.Reps.AddRange(members.Select(m => new Rep { Id = m.Id, Name = m.Name }));
        await db.SaveChangesAsync();
        var geography = new GeographyStore(db);
        int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int county = (await geography.AddAsync("Dublin", region, null)).Place!.Id;
        int town = (await geography.AddAsync("Swords", region, county)).Place!.Id;
        var customers = new CustomerStore(db);
        int customer = (await customers.AddAsync("Group"))!.Id;
        List<CampaignVisitEntry> visits = [];
        foreach (StaffMember member in members)
        {
            int shop = (await customers.AddLocationAsync(customer, member.Name, town)).Location!.Id;
            visits.Add(new CampaignVisitEntry(shop, member, true));
        }
        CampaignEntry campaign = new(Guid.NewGuid(), "Launch", calendar.Today, calendar.Today.AddDays(7),
            "Summer", 2, [("Accepted", true), ("Closed", false)], null, [.. visits]);
        TargetPeriod period = TargetPeriod.CurrentMonth(calendar.Today);
        TargetPeriod next = period.Next()!.Value;
        string[] ids = [.. members.Select(m => m.Id)];
        RepTargetEntry[] entries = [.. ids.Select(id => new RepTargetEntry(id, 100, null))];
        commands.Reset();
        Assert.Equal(20, (await team.SaveAsync("manager", members, period, entries))!.SavedCount);
        Report("Team save", insideTransaction: false);
        Assert.Equal(CarryForwardStatus.Copied,
            (await team.CarryForwardAsync("manager", members, next, ids, true)).Status);
        Report("Team copy", insideTransaction: true);
        Assert.Equal(SaveRepRangeStatus.Saved,
            (await ranges.SaveAsync("manager", members, range.Id, period, entries)).Status);
        Report("Range save", insideTransaction: false);
        Assert.Equal(CarryForwardRangeStatus.Copied,
            (await ranges.CarryForwardAsync("manager", members, range.Id, next, ids, true)).Status);
        Report("Range copy", insideTransaction: true);
        Assert.Equal(CreateCampaignStatus.Created, (await campaigns.CreateAsync(campaign, ids.ToHashSet(), "manager")).Status);
        // Campaign eligibility also reads reps when it checks owners and specialists.
        Report("Campaign", insideTransaction: true, expected: 3);

        void Report(string operation, bool insideTransaction, int expected = 1)
        {
            output.WriteLine($"{operation}: {commands.Reps} rep commands, {commands.Total} total, {commands.Elapsed.TotalMilliseconds:F2} ms");
            Assert.Equal(expected, commands.Reps);
            Assert.Equal(insideTransaction, commands.InTransaction);
            commands.Reset();
        }
    }

    private sealed class RepCommands : DbCommandInterceptor
    {
        private readonly Stopwatch _watch = new();
        public TimeSpan Elapsed => _watch.Elapsed;
        public int Total { get; private set; }
        public int Reps { get; private set; }
        public bool InTransaction { get; private set; }

        public void Reset()
        {
            Total = Reps = 0;
            InTransaction = false;
            _watch.Restart();
        }

        private void Record(DbCommand command)
        {
            Total++;
            if (command.CommandText.Contains("\"Reps\""))
            {
                Reps++;
                InTransaction |= command.Transaction is not null;
            }
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            Record(command);
            return ValueTask.FromResult(result);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            Record(command);
            return ValueTask.FromResult(result);
        }
    }
}
