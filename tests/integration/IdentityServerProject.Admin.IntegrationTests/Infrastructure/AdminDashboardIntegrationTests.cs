using static IdentityServerProject.Admin.IntegrationTests.Infrastructure.HtmlTestHelpers;
using System.Net;
using AngleSharp;
using AngleSharp.Dom;
using IdentityServerProject.Services.Diagnostics;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace IdentityServerProject.Admin.IntegrationTests.Infrastructure;

public class AdminDashboardIntegrationTests(AdminWebFactory fixture) : IClassFixture<AdminWebFactory>, IDisposable
{
    private readonly List<IDisposable> _disposables = new();

    public void Dispose()
    {
        foreach (IDisposable disposable in _disposables) disposable.Dispose();
    }

    private HttpClient CreateClientWithDiagnostics(DiagnosticsModel diagnostics)
    {
        var baseFactory = fixture;

        var mock = new Mock<IDiagnosticsService>();
        mock.Setup(s => s.GetDashboardDiagnosticsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(diagnostics);

        WebApplicationFactory<Program> factory = baseFactory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureTestServices(services => { services.AddSingleton(mock.Object); });
        });
        _disposables.Add(factory);

        return factory.CreateClient();
    }

    [Fact]
    public async Task Should_RenderWarningIconAndSingularIssueLabel_When_GetWithSingleDiagnosticIssue()
    {
        var diagnostics = new DiagnosticsModel
        {
            SigningKeyId = null,
            StoreHealth = [new StoreHealthStatus { Name = "Configuration", IsHealthy = true }]
        };

        using HttpClient client = CreateClientWithDiagnostics(diagnostics);
        using HttpResponseMessage response = await client.GetAsync("/Admin");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        IDocument document = await GetDocumentAsync(response);
        IElement? card = document.QuerySelector("#dashboard-card-diagnostics");
        Assert.NotNull(card);
        Assert.Contains("dashboard-card--warning", card!.ClassList);

        IElement? badge = card.QuerySelector(".card-badge");
        Assert.NotNull(badge);
        Assert.NotNull(badge!.QuerySelector("svg.card-badge-icon[aria-hidden='true']"));
        Assert.Contains("Warning:", badge.QuerySelector(".visually-hidden")?.TextContent);
        Assert.Contains("1 issue", badge.TextContent);
        Assert.DoesNotContain("1 issues", badge.TextContent);
    }

    [Fact]
    public async Task Should_ReportFailedChecksAsIssues_When_KeysOrReservedClaimsCouldNotBeRead()
    {
        var diagnostics = new DiagnosticsModel
        {
            SigningKeyId = "(error)",
            SigningKeyCheckFailed = true,
            ReservedClaimCheckFailed = true,
            StoreHealth = [new StoreHealthStatus { Name = "Identity Store", IsHealthy = true }]
        };

        using HttpClient client = CreateClientWithDiagnostics(diagnostics);
        using HttpResponseMessage response = await client.GetAsync("/Admin");

        IDocument document = await GetDocumentAsync(response);
        Assert.Contains("2 issues", document.QuerySelector("#dashboard-card-diagnostics .card-badge")?.TextContent);
        Assert.Contains("The active signing key could not be loaded.", document.Body!.TextContent);
        Assert.Contains("Reserved user claims could not be checked.", document.Body!.TextContent);
    }

    [Fact]
    public async Task Should_RenderPluralIssuesLabel_When_GetWithMultipleDiagnosticIssues()
    {
        var diagnostics = new DiagnosticsModel
        {
            SigningKeyId = null,
            StoreHealth =
            [
                new StoreHealthStatus { Name = "Configuration", IsHealthy = false, Detail = "offline" }
            ]
        };

        using HttpClient client = CreateClientWithDiagnostics(diagnostics);
        using HttpResponseMessage response = await client.GetAsync("/Admin");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        IDocument document = await GetDocumentAsync(response);
        IElement? badge = document.QuerySelector("#dashboard-card-diagnostics .card-badge");
        Assert.NotNull(badge);
        Assert.Contains("2 issues", badge!.TextContent);
    }
}
