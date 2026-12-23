using System.Net;
using Microsoft.Extensions.Logging;
using Sales.Api.Auth;

namespace Sales.Api.UnitTests;

public class StaffRoleClientTests
{
    [Theory]
    [InlineData("outage", LogLevel.Warning, "failed")]
    [InlineData("timeout", LogLevel.Warning, "failed")]
    [InlineData("unreadable", LogLevel.Warning, "failed")]
    [InlineData("status", LogLevel.Warning, "HTTP 500")]
    [InlineData("someone-else", LogLevel.Error, "without the roles of the user")]
    public async Task Should_LogWhyWithoutNamingAnyone_When_RolesCannotBeConfirmed(
        string failure, LogLevel level, string text)
    {
        var logger = new RecordingLogger<StaffRoleClient>();
        using var http = new HttpClient(new FailingHandler(failure)) { BaseAddress = new Uri("https://identity.test") };

        StaffRoleResult result = await new StaffRoleClient(http, logger).GetRolesAsync("alice", "token-1", default);

        Assert.False(result.IsConfirmed);
        (LogLevel Level, string Message, Exception? _) entry = Assert.Single(logger.Entries);
        Assert.Equal(level, entry.Level);
        Assert.Contains(text, entry.Message);
        Assert.DoesNotContain("alice", entry.Message);
        Assert.DoesNotContain("token-1", entry.Message);
    }

    private sealed class FailingHandler(string failure) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) => failure switch
            {
                "outage" => throw new HttpRequestException(),
                "timeout" => throw new TaskCanceledException(),
                "status" => Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)),
                "unreadable" => Task.FromResult(new HttpResponseMessage { Content = new StringContent("{") }),
                _ => Task.FromResult(new HttpResponseMessage
                {
                    Content = new StringContent("""{"sub":"bob","roles":["SysAdmin"]}""")
                })
            };
    }
}
