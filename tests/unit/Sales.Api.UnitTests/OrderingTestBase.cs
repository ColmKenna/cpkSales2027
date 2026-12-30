using Sales.Api.Data;
using Sales.Api.Features.Directory;

namespace Sales.Api.UnitTests;

/// <summary>
///     Tests that each have an <see cref="OrderingTestDatabase" /> of their own and a context on it. A class that needs
///     more overrides <see cref="InitializeAsync" /> and calls the base first.
/// </summary>
public abstract class OrderingTestBase : IAsyncLifetime
{
    private protected OrderingTestDatabase _database = null!;
    private protected OrderingDbContext _db = null!;

    public virtual async ValueTask InitializeAsync()
    {
        _database = await OrderingTestDatabase.CreateAsync();
        _db = _database.CreateContext();
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        await _database.DisposeAsync();
        GC.SuppressFinalize(this);
    }
}

internal static class GeographySetup
{
    /// <summary>Adds a town with a county and a region of its own, for a test that only needs somewhere to be.</summary>
    public static async Task<int> AddTownAsync(this GeographyStore geography, string name, string county = "Wicklow")
    {
        int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int countyId = (await geography.AddAsync(county, region, null)).Place!.Id;
        return (await geography.AddAsync(name, region, countyId)).Place!.Id;
    }
}
