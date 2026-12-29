namespace Sales.Tablet.Core.Work;

internal static class FormProblems
{
    /// <summary>
    ///     What a form still has to say after a change. Once the rep tried to save it, a problem goes as soon as they solve
    ///     it. A new one can wait.
    /// </summary>
    /// <param name="shown">The problems that it shows, by field.</param>
    /// <param name="find">Finds those that there are now.</param>
    public static Dictionary<string, string> Left(
        Dictionary<string, string> shown, Func<Dictionary<string, string>> find)
    {
        if (shown.Count == 0)
            return shown;

        Dictionary<string, string> now = find();
        return shown.Where(problem => now.ContainsKey(problem.Key))
            .ToDictionary(problem => problem.Key, problem => now[problem.Key]);
    }
}
