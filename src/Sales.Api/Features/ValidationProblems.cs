namespace Sales.Api.Features;

/// <summary>Helpers for HTTP 400 validation problem responses.</summary>
internal static class ValidationProblems
{
    public static IResult SingleField(string field, string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });
}
