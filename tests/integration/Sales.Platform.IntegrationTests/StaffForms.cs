using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;

namespace Sales.Platform.IntegrationTests;

/// <summary>Reads staff pages and sends their forms the way a browser does.</summary>
internal static partial class StaffForms
{
    [GeneratedRegex(@"name=""__RequestVerificationToken""[^>]*value=""([^""]+)""")]
    private static partial Regex AntiforgeryToken();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhiteSpace();

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex HtmlTag();

    [GeneratedRegex(@"<input type=""hidden"" name=""([^""]+)"" value=""([^""]*)""")]
    private static partial Regex HiddenField();

    [GeneratedRegex(@"name=""SubmissionId"" value=""([^""]+)""")]
    private static partial Regex SubmissionIdField();

    [GeneratedRegex(@"href=""([^""]+)"">Next page</a>")]
    private static partial Regex NextPage();

    /// <summary>A day as the pages write it, such as "Tue 13 Oct 2026".</summary>
    public static string Short(DateOnly day) => day.ToString("ddd d MMM yyyy", CultureInfo.InvariantCulture);

    /// <summary>A day as forms send it.</summary>
    public static string Iso(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>Checks a page for a multi-branch order that was sent without any branch, for a rep or a buyer.</summary>
    /// <param name="branch">One that could be ticked.</param>
    public static void AssertAsksForABranch(string html, int branch)
    {
        Assert.Matches("<fieldset[^>]*aria-describedby=\"branches-error\"", html);
        Assert.Matches($"name=\"BranchIds\" value=\"{branch}\"[^>]*aria-invalid=\"true\"", html);
        Assert.Matches("id=\"branches-error\"[^>]*autofocus[^>]*>Choose at least one branch.</span>", html);
    }

    public static string Flat(string html) => WhiteSpace().Replace(html, " ");

    public static string VisibleText(string html, bool decode = false)
    {
        string text = HtmlTag().Replace(html, " ");
        return Flat(decode ? WebUtility.HtmlDecode(text) : text);
    }

    public static async Task<string> RedirectAsync(Task<HttpResponseMessage> request)
    {
        using HttpResponseMessage response = await request;
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return response.Headers.Location!.OriginalString;
    }

    /// <summary>The hidden fields of the form that confirms what the page describes under "impact", which comes last.</summary>
    public static (string, string)[] Hidden(string html) =>
    [
        .. HiddenField().Matches(html[html.IndexOf(@"id=""impact""", StringComparison.Ordinal)..])
            .Where(field => !field.Groups[1].Value.StartsWith("__", StringComparison.Ordinal))
            .Select(field => (field.Groups[1].Value, field.Groups[2].Value))
    ];

    /// <summary>What makes sending the form of this page twice safe.</summary>
    public static string SubmissionId(string html) => SubmissionIdField().Match(html).Groups[1].Value;

    /// <summary>Where "Next page" goes. Empty when the page has no such link.</summary>
    public static string NextPageLink(string html) => NextPage().Match(html).Groups[1].Value;

    // Apostrophes are encoded in the page, so compare what the reader sees.
    public static async Task<string> ReadAsync(HttpClient browser, string path) =>
        WebUtility.HtmlDecode(await browser.GetStringAsync(path));

    /// <param name="html">The page that the form is on, which holds the token that the site expects back.</param>
    public static async Task<HttpResponseMessage> PostAsync(
        HttpClient browser, string action, string html, params (string Name, string Value)[] fields)
    {
        string token = AntiforgeryToken().Match(html).Groups[1].Value;
        Assert.NotEmpty(token);
        using var form = new FormUrlEncodedContent(fields
            .Append(("__RequestVerificationToken", token))
            .Select(field => KeyValuePair.Create(field.Item1, field.Item2)));
        return await browser.PostAsync(action, form);
    }

    /// <summary>Sends a form that the site answers with a page instead of moving on.</summary>
    public static async Task<string> PostPageAsync(
        HttpClient browser, string action, string html, params (string, string)[] fields)
    {
        using HttpResponseMessage response = await PostAsync(browser, action, html, fields);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
    }

    /// <summary>A screen reader says that a field is invalid when the rep or manager reaches it.</summary>
    public static void AssertInvalid(string name, string html) =>
        Assert.Matches($@"<input[^>]* name=""{Regex.Escape(name)}""[^>]* aria-invalid=""true""", html);

    public static async Task AssertStatusAsync(HttpStatusCode expected, Task<HttpResponseMessage> request)
    {
        using HttpResponseMessage response = await request;
        Assert.Equal(expected, response.StatusCode);
    }
}
