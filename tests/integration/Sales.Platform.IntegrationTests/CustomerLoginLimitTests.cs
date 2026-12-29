using System.Net;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed class CustomerLoginLimitTests(StaffSite site) : IClassFixture<StaffSite>
{
    [Fact]
    public async Task LoginAndInvitationPostsShareAClientLimitButPageLoadsRemainAvailable()
    {
        using HttpClient browser = site.Browser();
        const string login = "/customer/sign-in";
        const string invite = "/customer/invitation/1";
        string form = await ReadAsync(browser, login);
        string invitation = await ReadAsync(browser, invite);
        for (int i = 0; i < 24; i++)
            await AssertStatusAsync(HttpStatusCode.OK, PostAsync(browser, invite, invitation, ("Code", "invalid")));

        await AssertStatusAsync(HttpStatusCode.TooManyRequests, PostAsync(browser, login, form, ("contactId", "1")));
        await AssertStatusAsync(HttpStatusCode.TooManyRequests, PostAsync(browser, invite, invitation, ("Code", "invalid")));
        await AssertStatusAsync(HttpStatusCode.OK, browser.GetAsync(login));
    }
}
