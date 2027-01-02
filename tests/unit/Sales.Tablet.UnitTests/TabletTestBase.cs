using System.Globalization;
using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Sales.Tablet.Core.Day;
using App = Sales.Tablet.Core.App;

namespace Sales.Tablet.UnitTests;

/// <summary>
///     Runs the whole app on a <see cref="TestTablet" /> of its own for each test, and does what a rep does on its screen.
///     A class that needs more before each test overrides <see cref="InitializeAsync" /> and calls the base.
/// </summary>
public abstract class TabletTestBase : IAsyncLifetime
{
    private protected readonly TestTablet _tablet = new();
    protected BunitContext _app = null!;
    private protected IRenderedComponent<App> _screen = null!;

    // Moving the clock by hours draws Home again for each minute, which takes longer than bUnit's one second on a busy computer.
    static TabletTestBase() => BunitContext.DefaultWaitTimeout = TimeSpan.FromSeconds(15);

    // As the app does when it starts on a real tablet.
    protected TabletTestBase() => CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-IE");

    private protected TabletDay Day => _app.Services.GetRequiredService<TabletDay>();

    /// <summary>Starts the app. Nobody is signed in.</summary>
    public virtual ValueTask InitializeAsync()
    {
        Start();
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        await _app.DisposeAsync();
        _tablet.Dispose();
        GC.SuppressFinalize(this);
    }

    /// <summary>Closes the app and opens it again on the same tablet.</summary>
    /// <param name="expected">What is on the screen when it is ready.</param>
    protected async Task RestartAsync(string expected = "header button")
    {
        await _app.DisposeAsync();
        Start();
        _screen.WaitForElement(expected);
    }

    protected Task GoAsync(string address) =>
        _screen.InvokeAsync(() => _app.Services.GetRequiredService<NavigationManager>().NavigateTo(address));

    /// <summary>The text of an element, with single spaces.</summary>
    protected string Text(string selector) => string.Join(' ', _screen.Find(selector.Escape()).TextContent
        .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>The only button with this text, and with this label when several have the text.</summary>
    protected IElement Button(string text, string? label = null) => _screen.FindAll("button").Single(button =>
        button.TextContent.Trim() == text && (label is null || button.GetAttribute("aria-label") == label));

    /// <summary>Checks that the app moved the focus last to this element.</summary>
    protected void AssertFocused(string selector)
    {
        object? focused = _app.JSInterop.Invocations
            .Last(call => call.Identifier.EndsWith("focus", StringComparison.Ordinal)).Arguments[0];
        Assert.Equal(
            _screen.Find(selector).GetAttribute("blazor:elementReference"), Assert.IsType<ElementReference>(focused).Id);
    }

    protected Task ClickAsync(string text, string? label = null)
    {
        _screen.WaitForState(() => _screen.FindAll("button").Any(button => button.TextContent.Trim() == text));
        return Button(text, label).ClickAsync();
    }

    private void Start()
    {
        _app = _tablet.Start();
        _screen = _app.Render<App>();
        _screen.WaitForState(() => Day.State != DayState.Starting);
    }
}

internal static class Selectors
{
    /// <summary>An id that starts with a digit needs an escape in a selector.</summary>
    public static string Escape(this string selector) =>
        selector is ['#', >= '0' and <= '9', ..] ? $"[id='{selector[1..]}']" : selector;
}
