using Sales.Api.Features.Directory;

namespace Sales.Api.UnitTests;

public sealed class OrderingInvitationTests
{
    [Theory]
    [InlineData("buyer@example.org", true)]
    [InlineData("buyer", false)]
    [InlineData("Buyer <buyer@example.org>", false)]
    [InlineData("buyer@example.org,other@example.org", false)]
    public void RequiresOneAddress(string address, bool valid) =>
        Assert.Equal(valid, CustomerAccessEndpoints.ValidEmail(address));

    [Fact]
    public void PreparingAgainReplacesTheSecret()
    {
        var account = new CustomerAccess { ContactId = 5, LocationId = 7, RequestedBy = "manager", Email = "a@b.test" };
        var now = DateTimeOffset.UtcNow;
        string link = OrderingInvitations.Prepare(account, now);
        string code = link.Split("#code=")[1];
        Assert.Equal(OrderingInvitations.Hash(code), account.InvitationHash);
        Assert.Equal(now.AddDays(7), account.ExpiresAtUtc);
        Assert.NotEqual(link, OrderingInvitations.Prepare(account, now));
        Assert.NotEqual(OrderingInvitations.Hash(code), account.InvitationHash);
    }
}
