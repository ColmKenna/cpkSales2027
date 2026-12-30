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
