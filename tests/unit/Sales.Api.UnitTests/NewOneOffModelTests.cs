using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Logging.Abstractions;
using Sales.Web.Pages.Staff.Manager;
using Sales.Web.Services;

namespace Sales.Api.UnitTests;

public sealed class NewOneOffModelTests
{
    private const int LocationId = 25;
    private static readonly DateOnly Today = new(2026, 10, 5);
    private static readonly CustomerDto Customer = new(3, "Murphy Group");
    private static readonly LocationDto Shop = new(LocationId, "Murphy's", new TownDto(1, "Arklow", "Wicklow", "Leinster"));

    [Fact]
    public async Task Should_InitialiseFormAndPropagateFailure_When_GettingNewOneOff()
    {
        OneOffFormDto form = CreateForm(ownerId: "rep-1");
        NewOneOffModel model = CreateModel(_ => JsonResponse(form));

        Assert.IsType<PageResult>(await model.OnGetAsync(CancellationToken.None));
        Assert.NotEqual(Guid.Empty, model.Key);
        Assert.Equal(Today, model.StartsOn);
        Assert.Equal(Today.AddDays(VisitPlanRules.DueSoonDays), model.EndsOn);
        Assert.Equal("rep-1", model.SeenOwnerId);
        Assert.Equal("rep-1", model.RepId);

        NewOneOffModel invalidModel = CreateModel(_ => JsonResponse(form));
        invalidModel.ModelState.AddModelError(nameof(NewOneOffModel.Id), "Invalid");
        Assert.IsType<BadRequestResult>(await invalidModel.OnGetAsync(CancellationToken.None));

        NewOneOffModel notFound = CreateModel(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        Assert.IsType<NotFoundResult>(await notFound.OnGetAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Should_ReturnBadRequest_When_KeyIsEmptyOrUnexpectedFieldHasBindingError()
    {
        int requests = 0;
        NewOneOffModel emptyKey = CreateModel(_ =>
        {
            requests++;
            return JsonResponse(CreateForm());
        });
        emptyKey.Key = Guid.Empty;
        Assert.IsType<BadRequestResult>(await emptyKey.OnPostAsync(CancellationToken.None));

        NewOneOffModel unexpectedError = CreateModel(_ =>
        {
            requests++;
            return JsonResponse(CreateForm());
        });
        unexpectedError.Key = Guid.NewGuid();
        unexpectedError.ModelState.AddModelError(nameof(NewOneOffModel.Id), "Bad ID");
        Assert.IsType<BadRequestResult>(await unexpectedError.OnPostAsync(CancellationToken.None));
        Assert.Equal(0, requests);
    }

    [Fact]
    public async Task Should_ReturnPageWithValidationErrors_When_UserEnteredFieldsAreInvalid()
    {
        int postCalls = 0;
        NewOneOffModel model = CreateModel(req =>
        {
            if (req.Method == HttpMethod.Post)
                postCalls++;
            return JsonResponse(CreateForm());
        });
        model.Key = Guid.NewGuid();
        model.RepId = "missing";
        model.StartsOn = Today.AddDays(-1);
        model.EndsOn = Today.AddDays(5);
        model.Minutes = "soon";
        model.ReasonTypeId = 999;
        model.ModelState.AddModelError(nameof(NewOneOffModel.SuggestedOn), "Invalid date");

        Assert.IsType<PageResult>(await model.OnPostAsync(CancellationToken.None));
        Assert.Equal(0, postCalls);
        Assert.Equal("true", model.InvalidField(nameof(NewOneOffModel.RepId)));
        Assert.Equal("true", model.InvalidField(nameof(NewOneOffModel.EndsOn)));
        Assert.Equal("true", model.InvalidField(nameof(NewOneOffModel.Minutes)));
        Assert.Equal("true", model.InvalidField(nameof(NewOneOffModel.ReasonTypeId)));
    }

    [Fact]
    public async Task Should_CreateOneOffAndRedirectWithStatusMessage_When_Valid()
    {
        string? capturedBody = null;
        NewOneOffModel model = CreateModel(req =>
        {
            if (req.Method == HttpMethod.Post)
            {
                capturedBody = req.Content?.ReadAsStringAsync().GetAwaiter().GetResult();
                return JsonResponse(new SavedOneOffDto(88));
            }
            return JsonResponse(CreateForm());
        });
        model.Key = Guid.NewGuid();
        model.RepId = "rep-1";
        model.SeenOwnerId = "";
        model.StartsOn = Today;
        model.EndsOn = Today.AddDays(5);
        model.Reason = "Autumn range order";
        model.ReasonTypeId = 1;
        model.Minutes = "30";

        RedirectToPageResult redirect = Assert.IsType<RedirectToPageResult>(
            await model.OnPostAsync(CancellationToken.None));
        Assert.Equal("./LocationCoverage", redirect.PageName);
        Assert.Equal(LocationId, redirect.RouteValues!["Id"]);
        Assert.Equal("The one-off visit is added. Aoife can see it now.", model.StatusMessage);
        Assert.NotNull(capturedBody);
        Assert.Contains("\"seenOwnerId\":null", capturedBody);
        Assert.Contains("\"minutes\":30", capturedBody);
    }

    [Fact]
    public async Task Should_ReloadAndResetOwner_When_ApiReturnsConflict()
    {
        int gets = 0;
        OneOffFormDto initial = CreateForm(ownerId: "rep-1");
        OneOffFormDto updated = CreateForm(ownerId: "rep-2");
        NewOneOffModel model = CreateModel(req =>
        {
            if (req.Method == HttpMethod.Post)
                return new HttpResponseMessage(HttpStatusCode.Conflict);
            gets++;
            return JsonResponse(gets == 1 ? initial : updated);
        });
        model.Key = Guid.NewGuid();
        model.RepId = "rep-1";
        model.SeenOwnerId = "rep-1";
        model.StartsOn = Today;
        model.EndsOn = Today.AddDays(5);

        Assert.IsType<PageResult>(await model.OnPostAsync(CancellationToken.None));
        Assert.Equal(2, gets);
        Assert.Equal("rep-2", model.SeenOwnerId);
        Assert.Equal("rep-2", model.RepId);
        Assert.Equal(
            "Nothing was saved, because this Location has changed. Check who makes the visit and save it again.",
            model.ErrorMessage);
    }

    [Fact]
    public async Task Should_ReloadWithoutResettingOwner_When_ApiReturnsBadRequest()
    {
        int gets = 0;
        OneOffFormDto initial = CreateForm(ownerId: "rep-1");
        OneOffFormDto updated = CreateForm(ownerId: "rep-2");
        NewOneOffModel model = CreateModel(req =>
        {
            if (req.Method == HttpMethod.Post)
                return new HttpResponseMessage(HttpStatusCode.BadRequest);
            gets++;
            return JsonResponse(gets == 1 ? initial : updated);
        });
        model.Key = Guid.NewGuid();
        model.RepId = "rep-1";
        model.SeenOwnerId = "rep-1";
        model.StartsOn = Today;
        model.EndsOn = Today.AddDays(5);

        Assert.IsType<PageResult>(await model.OnPostAsync(CancellationToken.None));
        Assert.Equal(2, gets);
        Assert.Equal("rep-1", model.SeenOwnerId);
        Assert.Equal("rep-1", model.RepId);
        Assert.Equal(
            "Nothing was saved, because this Location has changed. Check who makes the visit and save it again.",
            model.ErrorMessage);
    }

    [Fact]
    public async Task Should_PropagateStaffAccessFailure_When_PostOrReloadFails()
    {
        NewOneOffModel forbiddenPost = CreateModel(req =>
            req.Method == HttpMethod.Post
                ? new HttpResponseMessage(HttpStatusCode.Forbidden)
                : JsonResponse(CreateForm()));
        forbiddenPost.Key = Guid.NewGuid();
        forbiddenPost.RepId = "rep-1";
        forbiddenPost.StartsOn = Today;
        forbiddenPost.EndsOn = Today.AddDays(5);
        ViewResult denied = Assert.IsType<ViewResult>(await forbiddenPost.OnPostAsync(CancellationToken.None));
        Assert.Equal(StatusCodes.Status403Forbidden, denied.StatusCode);

        int gets = 0;
        NewOneOffModel goneOnReload = CreateModel(req =>
        {
            if (req.Method == HttpMethod.Post)
                return new HttpResponseMessage(HttpStatusCode.Conflict);
            gets++;
            return gets == 1 ? JsonResponse(CreateForm()) : new HttpResponseMessage(HttpStatusCode.NotFound);
        });
        goneOnReload.Key = Guid.NewGuid();
        goneOnReload.RepId = "rep-1";
        goneOnReload.StartsOn = Today;
        goneOnReload.EndsOn = Today.AddDays(5);
        Assert.IsType<NotFoundResult>(await goneOnReload.OnPostAsync(CancellationToken.None));
    }

    private static OneOffFormDto CreateForm(string? ownerId = "rep-1") =>
        new(
            [new RepDto("rep-1", "Aoife", "aoife@test"), new RepDto("rep-2", "Brian", "brian@test")],
            new OneOffDetailsDto(
                Today,
                Customer,
                Shop,
                ownerId,
                ownerId == "rep-2" ? "Brian" : "Aoife",
                Closure: null,
                Minutes: 30,
                VisitsDue: [],
                ReasonTypes: [new DueReasonTypeDto(1, "Order deadline", "Clock", "#000000")]));

    private static NewOneOffModel CreateModel(Func<HttpRequestMessage, HttpResponseMessage> send)
    {
        var http = new HttpClient(new StubHandler(send)) { BaseAddress = new Uri("https://sales.test") };
        var client = new ManagerClient(http, NullLogger<ManagerClient>.Instance);
        return new NewOneOffModel(client)
        {
            Id = LocationId,
            PageContext = new PageContext
            {
                HttpContext = new DefaultHttpContext(),
                ActionDescriptor = new CompiledPageActionDescriptor
                {
                    ViewEnginePath = "/Pages/Staff/Manager/NewOneOff"
                }
            }
        };
    }

    private static HttpResponseMessage JsonResponse<T>(T value) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json")
        };

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(send(request));
    }
}
