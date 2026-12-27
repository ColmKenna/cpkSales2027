using Sales.Api.Features.SelfService;

namespace Sales.Api.UnitTests;

public sealed class CustomerAuthenticationTests
{
    [Theory]
    [InlineData(11, false)]
    [InlineData(12, true)]
    [InlineData(128, true)]
    [InlineData(129, false)]
    public void EnforcesPasswordBounds(int length, bool valid)
    {
        Assert.Equal(valid, CustomerAuthentication.ValidPassword(new string('x', length)));
        Assert.False(CustomerAuthentication.ValidPassword(new string(' ', length)));
        Assert.False(CustomerAuthentication.ValidPassword(null));
    }
}
