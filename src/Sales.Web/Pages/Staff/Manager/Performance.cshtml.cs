using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Manager;

public sealed class PerformanceModel(ManagerClient api) : StaffDataPageModel
{
    public sealed record Row(string Name, decimal Actual, decimal Target, decimal Pace)
    {
        public decimal Attainment => Actual / Target;
        public decimal Gap => Target * Pace - Actual;
        public decimal Points => (Pace - Attainment) * 100;
    }

    internal TeamPerformanceDto Team { get; private set; } = null!;
    public bool Captured { get; private set; }
    public bool ByValue { get; private set; }
    public Row[] Values { get; private set; } = [];
    public Row[] Units { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync(string? period, string? sort, CancellationToken cancellationToken,
        bool everywhere = false, bool captured = false)
    {
        if (!string.IsNullOrWhiteSpace(period) && !TargetPeriod.TryParse(period, out _))
            return NotFound();

        Captured = captured;
        var result = await ReadAccessAsync(api.GetTeamPerformanceAsync(period, everywhere, captured, cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Team = result.Value;
        ByValue = sort == "value";
        var actuals = Team.Actuals.ToDictionary(a => a.RepId);
        List<Row> values = [];
        List<Row> units = [];
        foreach (var rep in Team.Sheet.Reps)
        {
            var actual = actuals.GetValueOrDefault(rep.RepId);
            if (rep.ValueTarget is > 0)
                values.Add(new Row(rep.Name, actual?.Value ?? 0, rep.ValueTarget.Value, Team.Pace));
            if (rep.UnitsTarget is > 0)
                units.Add(new Row(rep.Name, actual?.Units ?? 0, rep.UnitsTarget.Value, Team.Pace));
        }

        Values = [.. values.OrderByDescending(row => ByValue ? row.Gap : row.Points)];
        Units = [.. units.OrderByDescending(row => row.Points)];
        return Page();
    }
}
