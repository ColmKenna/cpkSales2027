using DotNet.Testcontainers.Containers;
using Testcontainers.MsSql;

namespace IdentityServerProject.Admin.IntegrationTests.Infrastructure;

/// <summary>Starts SQL Server for the tests.</summary>
internal static class SqlServerContainer
{
    private const string Image = "mcr.microsoft.com/mssql/server:2025-latest";
    private const int MaxAttempts = 3;

    /// <summary>
    ///     Starts a new server. SQL Server now and then crashes while it starts, before any test has used it, so a
    ///     container that stopped is replaced. Any other failure is reported at once.
    /// </summary>
    public static async Task<MsSqlContainer> StartAsync()
    {
        for (int attempt = 1; ; attempt++)
        {
            MsSqlContainer container = new MsSqlBuilder(Image).Build();
            try
            {
                await container.StartAsync();
                return container;
            }
            catch (ContainerNotRunningException) when (attempt < MaxAttempts)
            {
                await container.DisposeAsync();
            }
        }
    }
}
