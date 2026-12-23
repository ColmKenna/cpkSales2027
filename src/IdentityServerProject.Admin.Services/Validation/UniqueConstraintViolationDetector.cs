using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace IdentityServerProject.Services.Validation;

internal static class UniqueConstraintViolationDetector
{
    public static bool IsUniqueConstraintViolation(DbUpdateException exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
            if (current is SqlException sqlException && sqlException.Number is 2601 or 2627)
                return true;

        string message = exception.InnerException?.Message ?? exception.Message;
        return message.Contains("UNIQUE constraint failed", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Whether the save broke one of these unique indexes in particular.</summary>
    /// <param name="exception">The failure from saving.</param>
    /// <param name="indexNames">
    ///     How each index appears in the database's message: SQL Server gives its name, and SQLite its columns.
    /// </param>
    public static bool IsViolationOf(DbUpdateException exception, params ReadOnlySpan<string> indexNames)
    {
        string message = exception.InnerException?.Message ?? exception.Message;
        foreach (string indexName in indexNames)
            if (message.Contains(indexName, StringComparison.OrdinalIgnoreCase))
                return IsUniqueConstraintViolation(exception);

        return false;
    }
}
