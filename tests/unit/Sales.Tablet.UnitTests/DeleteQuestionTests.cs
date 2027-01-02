using System.Globalization;
using Bunit;

namespace Sales.Tablet.UnitTests;

public sealed class DeleteQuestionTests : TabletTestBase
{
    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();
        await ClickAsync("Sign in");
    }

    [Theory]
    [InlineData("leads", "Add a Lead", "Save Lead")]
    [InlineData("leads", "New Prospect", "Save Prospect")]
    [InlineData("prospects/{0}", "Complete details", "Save changes")]
    [InlineData("locations/1", "Record a Call", "Save Call")]
    [InlineData("locations/1", "Take an Order", "Check Order")]
    public async Task Should_TakeTheFocusAndThePlaceOfTheButtons_When_TheRepDeletesUnfinishedWork(
        string page, string start, string finish)
    {
        await GoAsync(string.Format(CultureInfo.InvariantCulture, page, Days.BayVet));
        await ClickAsync(start);
        Assert.Contains(finish, Buttons());

        await ClickAsync("Delete");

        Assert.DoesNotContain(finish, Buttons());
        Assert.DoesNotContain("Delete", Buttons());
        AssertFocused(ReferenceTo("[role=alert]"));

        await ClickAsync("Keep it");
        Assert.Empty(_screen.FindAll("[role=alert]"));
        Assert.Contains(finish, Buttons());
    }

    private string[] Buttons() => [.. _screen.FindAll("main button").Select(button => button.TextContent.Trim())];
}
