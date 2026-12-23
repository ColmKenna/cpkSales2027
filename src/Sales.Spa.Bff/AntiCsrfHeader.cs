namespace Sales.Spa.Bff;

internal static class AntiCsrfHeader
{
    /// <summary>
    ///     Refuses /api requests without the X-CSRF header. A page on another site can't add it without a CORS
    ///     check, so its requests can't use the visitor's session.
    /// </summary>
    public static void RequireAntiCsrfHeader(this WebApplication app) =>
        app.Use(async (context, next) =>
        {
            if (context.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase))
            {
                string? csrfHeader = context.Request.Headers["X-CSRF"].FirstOrDefault();
                if (!string.Equals(csrfHeader, "1", StringComparison.Ordinal))
                {
                    await Results.Problem(
                        title: "Missing anti-CSRF header.",
                        detail: "Requests to /api must include the 'X-CSRF: 1' header.",
                        statusCode: StatusCodes.Status400BadRequest)
                        .ExecuteAsync(context);
                    return;
                }
            }

            await next();
        });
}
