using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.Data.SqlClient;

namespace IdentityServerProject.Admin.IntegrationTests.Infrastructure;

/// <summary>Runs a query on SQL Server and reports what it cost and how it was executed.</summary>
internal static partial class SqlServerQueryDiagnostics
{
    public static readonly XNamespace ShowPlanNs = "http://schemas.microsoft.com/sqlserver/2004/07/showplan";

    /// <summary>Adds up the pages read from <paramref name="tables" />, or from every table when none are named.</summary>
    public static async Task<long> MeasureLogicalReadsAsync(
        string connectionString,
        string sql,
        IReadOnlyList<(string Name, object? Value)> parameters,
        params string[] tables)
    {
        long logicalReads = 0;
        await using SqlConnection connection = await OpenAsync(connectionString);
        connection.InfoMessage += (_, args) =>
        {
            foreach (Match match in TableReads().Matches(args.Message))
            {
                if (tables.Length == 0 || tables.Contains(match.Groups["table"].Value, StringComparer.OrdinalIgnoreCase))
                    logicalReads += long.Parse(match.Groups["reads"].Value);
            }
        };

        await ExecuteAsync(connection, "SET STATISTICS IO ON;");
        await ReadAllAsync(connection, sql, parameters, _ => { });
        return logicalReads;
    }

    /// <summary>Returns the plan SQL Server used for the last statement in <paramref name="sql" />.</summary>
    public static async Task<XDocument> CapturePlanAsync(
        string connectionString,
        string sql,
        IReadOnlyList<(string Name, object? Value)> parameters)
    {
        string? plan = null;
        await using SqlConnection connection = await OpenAsync(connectionString);
        await ExecuteAsync(connection, "SET STATISTICS XML ON;");
        await ReadAllAsync(connection, sql, parameters, reader =>
        {
            if (reader.FieldCount == 1 && reader.GetValue(0) is string value &&
                value.Contains("<ShowPlanXML", StringComparison.Ordinal))
                plan = value;
        });

        Assert.False(string.IsNullOrWhiteSpace(plan), $"Expected an execution plan for SQL:\n{sql}");
        return XDocument.Parse(plan);
    }

    public static bool SeeksIndex(this XDocument plan, string index) =>
        plan.Descendants(ShowPlanNs + "IndexScan").Any(access =>
            access.Element(ShowPlanNs + "SeekPredicates") is not null &&
            access.Element(ShowPlanNs + "Object")?.Attribute("Index")?.Value == $"[{index}]");

    // STATISTICS settings last as long as the connection, which each caller disposes.
    private static async Task<SqlConnection> OpenAsync(string connectionString)
    {
        var builder = new SqlConnectionStringBuilder(connectionString) { MultipleActiveResultSets = false };
        var connection = new SqlConnection(builder.ConnectionString);
        await connection.OpenAsync();
        return connection;
    }

    private static async Task ExecuteAsync(SqlConnection connection, string sql)
    {
        await using var command = new SqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task ReadAllAsync(
        SqlConnection connection,
        string sql,
        IReadOnlyList<(string Name, object? Value)> parameters,
        Action<SqlDataReader> onRow)
    {
        await using var command = new SqlCommand(sql, connection);
        foreach ((string name, object? value) in parameters)
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);

        await using SqlDataReader reader = await command.ExecuteReaderAsync();
        do
        {
            while (await reader.ReadAsync()) onRow(reader);
        } while (await reader.NextResultAsync());
    }

    [GeneratedRegex(@"Table '(?<table>[^']+)'\..*?logical reads (?<reads>\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex TableReads();
}
