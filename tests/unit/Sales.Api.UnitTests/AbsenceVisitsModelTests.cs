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

public sealed class AbsenceVisitsModelTests
{
    private const int AbsenceId = 14;
    private static readonly DateOnly Today = new(2026, 10, 5);
    private static readonly DateOnly SeenStart = new(2026, 10, 12);
    private static readonly DateOnly SeenEnd = new(2026, 10, 14);
    private static readonly LocationDto Shop = new(10, "Murphy's", new TownDto(1, "Arklow", "Wicklow", "Leinster"));

    [Fact]
    public async Task Should_LoadPageAndPropagateAccessFailure_When_GettingAbsenceVisits()
    {
        AbsenceVisitPageDto page = CreatePage();
        AbsenceVisitsModel model = CreateModel(_ => JsonResponse(page));

        Assert.IsType<PageResult>(await model.OnGetAsync(CancellationToken.None));
        Assert.Equal(page.Absence.Id, model.Data.Absence.Id);

        AbsenceVisitsModel notFound = CreateModel(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        Assert.IsType<NotFoundResult>(await notFound.OnGetAsync(CancellationToken.None));

        AbsenceVisitsModel forbidden = CreateModel(_ => new HttpResponseMessage(HttpStatusCode.Forbidden));
        ViewResult denied = Assert.IsType<ViewResult>(await forbidden.OnGetAsync(CancellationToken.None));
        Assert.Equal(StatusCodes.Status403Forbidden, denied.StatusCode);

        AbsenceVisitsModel failed = CreateModel(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError));
        ViewResult unavailable = Assert.IsType<ViewResult>(await failed.OnGetAsync(CancellationToken.None));
        Assert.Equal(StatusCodes.Status503ServiceUnavailable, unavailable.StatusCode);
    }

    [Fact]
    public async Task Should_ReturnBadRequest_When_RequiredPostParametersAreMissing()
    {
        int requests = 0;
        AbsenceVisitsModel model = CreateModel(_ =>
        {
            requests++;
            return JsonResponse(CreatePage());
        });

        // OnPostAsync requires exactly one visit ID.
        model.VisitIds = [];
        Assert.IsType<BadRequestResult>(await model.OnPostAsync(SeenStart, SeenEnd, CancellationToken.None));

        model.VisitIds = [101, 102];
        Assert.IsType<BadRequestResult>(await model.OnPostAsync(SeenStart, SeenEnd, CancellationToken.None));

        // Missing seenStart or seenEnd.
        model.VisitIds = [101];
        Assert.IsType<BadRequestResult>(await model.OnPostAsync(null, SeenEnd, CancellationToken.None));
        Assert.IsType<BadRequestResult>(await model.OnPostAsync(SeenStart, null, CancellationToken.None));

        // OnPostAllAsync requires at least one visit ID.
        model.VisitIds = [];
        Assert.IsType<BadRequestResult>(
            await model.OnPostAllAsync(SeenStart, SeenEnd, includeDecided: false, CancellationToken.None));

        Assert.Equal(0, requests);
    }

    [Fact]
    public async Task Should_ReloadAndExplainMissingInputs_When_DecisionFieldsAreIncomplete()
    {
        AbsenceVisitPageDto page = CreatePage();

        AbsenceVisitsModel noDecision = CreateModel(_ => JsonResponse(page));
        noDecision.VisitIds = [101];
        Assert.IsType<PageResult>(await noDecision.OnPostAsync(SeenStart, SeenEnd, CancellationToken.None));
        Assert.Equal("Choose what happens.", noDecision.Problem);
        Assert.Equal(101, noDecision.ProblemVisitId);
        Assert.Equal(nameof(AbsenceVisitsModel.Decision), noDecision.ProblemField);

        AbsenceVisitsModel missingDate = CreateModel(_ => JsonResponse(page));
        missingDate.VisitIds = [101];
        missingDate.Decision = "Extend";
        Assert.IsType<PageResult>(await missingDate.OnPostAsync(SeenStart, SeenEnd, CancellationToken.None));
        Assert.Equal("Enter the new due date.", missingDate.Problem);
        Assert.Equal(101, missingDate.ProblemVisitId);
        Assert.Equal(nameof(AbsenceVisitsModel.ExtendTo), missingDate.ProblemField);

        AbsenceVisitsModel missingCover = CreateModel(_ => JsonResponse(page));
        missingCover.VisitIds = [101];
        missingCover.Decision = "Cover";
        Assert.IsType<PageResult>(await missingCover.OnPostAsync(SeenStart, SeenEnd, CancellationToken.None));
        Assert.Equal("Choose who covers.", missingCover.Problem);
        Assert.Equal(101, missingCover.ProblemVisitId);
        Assert.Equal(nameof(AbsenceVisitsModel.CoveringRepId), missingCover.ProblemField);
    }

    [Fact]
    public async Task Should_SaveDecisionAndRedirectWithStatusMessage_When_ApiSucceeds()
    {
        string? capturedBody = null;
        AbsenceVisitsModel extendModel = CreateModel(req =>
        {
            capturedBody = req.Content?.ReadAsStringAsync().GetAwaiter().GetResult();
            return JsonResponse(new DecidedVisitsDto(1, 0));
        });
        extendModel.VisitIds = [101];
        extendModel.Decision = "Extend";
        extendModel.ExtendTo = new DateOnly(2026, 10, 22);

        RedirectToPageResult redirect = Assert.IsType<RedirectToPageResult>(
            await extendModel.OnPostAsync(SeenStart, SeenEnd, CancellationToken.None));
        Assert.Equal(AbsenceId, redirect.RouteValues!["Id"]);
        Assert.Equal("Saved for 1 visit: a later due date.", extendModel.StatusMessage);
        Assert.NotNull(capturedBody);
        Assert.Contains("\"extendTo\":\"2026-10-22\"", capturedBody);

        AbsenceVisitsModel coverBulk = CreateModel(_ => JsonResponse(new DecidedVisitsDto(2, 1)));
        coverBulk.VisitIds = [101, 102, 103];
        coverBulk.Decision = "Cover";
        coverBulk.CoveringRepId = "rep-2";
        Assert.IsType<RedirectToPageResult>(
            await coverBulk.OnPostAllAsync(SeenStart, SeenEnd, includeDecided: false, CancellationToken.None));
        Assert.Equal(
            "Saved for 2 visits: another rep covers, and can see it now. 1 visit left unchanged.",
            coverBulk.StatusMessage);

        AbsenceVisitsModel keepNothing = CreateModel(_ => JsonResponse(new DecidedVisitsDto(0, 2)));
        keepNothing.VisitIds = [101];
        keepNothing.Decision = "Keep";
        Assert.IsType<RedirectToPageResult>(await keepNothing.OnPostAsync(SeenStart, SeenEnd, CancellationToken.None));
        Assert.Equal(
            "Nothing was saved, because these visits don't need a decision any more.",
            keepNothing.StatusMessage);
    }

    [Fact]
    public async Task Should_ReloadAndSetChangedMessage_When_ApiReturnsConflict()
    {
        AbsenceVisitPageDto reloaded = CreatePage();
        AbsenceVisitsModel model = CreateModel(req =>
            req.Method == HttpMethod.Put
                ? new HttpResponseMessage(HttpStatusCode.Conflict)
                : JsonResponse(reloaded));
        model.VisitIds = [101];
        model.Decision = "Keep";

        Assert.IsType<PageResult>(await model.OnPostAsync(SeenStart, SeenEnd, CancellationToken.None));
        Assert.Equal(
            "This absence was changed while you had this page open, so nothing was saved. This is what is recorded now.",
            model.ChangedMessage);
        Assert.Equal(reloaded.Absence.Id, model.Data.Absence.Id);

        AbsenceVisitsModel reloadFails = CreateModel(req =>
            req.Method == HttpMethod.Put
                ? new HttpResponseMessage(HttpStatusCode.Conflict)
                : new HttpResponseMessage(HttpStatusCode.NotFound));
        reloadFails.VisitIds = [101];
        reloadFails.Decision = "Keep";
        Assert.IsType<NotFoundResult>(await reloadFails.OnPostAsync(SeenStart, SeenEnd, CancellationToken.None));
    }

    [Fact]
    public async Task Should_ReloadAndMapBadRequestProblem_When_ApiReturnsBadRequest()
    {
        AbsenceVisitPageDto reloaded = CreatePage(
            reps:
            [
                new CoveringRepDto("rep-2", "Aoife", "aoife@test", []),
                new CoveringRepDto("rep-away", "Brian", "brian@test", [new AbsentDaysDto(Today, Today.AddDays(40), null)])
            ]);

        // Extend with due date before absence end.
        AbsenceVisitsModel badExtend = CreateModel(req =>
            req.Method == HttpMethod.Put
                ? new HttpResponseMessage(HttpStatusCode.BadRequest)
                : JsonResponse(reloaded));
        badExtend.VisitIds = [101];
        badExtend.Decision = "Extend";
        badExtend.ExtendTo = SeenStart;
        Assert.IsType<PageResult>(await badExtend.OnPostAsync(SeenStart, SeenEnd, CancellationToken.None));
        Assert.Equal("The new due date must be after the absence.", badExtend.Problem);
        Assert.Equal(101, badExtend.ProblemVisitId);

        // Cover with unknown rep.
        AbsenceVisitsModel unknownRep = CreateModel(req =>
            req.Method == HttpMethod.Put
                ? new HttpResponseMessage(HttpStatusCode.BadRequest)
                : JsonResponse(reloaded));
        unknownRep.VisitIds = [101];
        unknownRep.Decision = "Cover";
        unknownRep.CoveringRepId = "missing-rep";
        Assert.IsType<PageResult>(await unknownRep.OnPostAsync(SeenStart, SeenEnd, CancellationToken.None));
        Assert.Equal("Choose another rep to cover.", unknownRep.Problem);

        // Cover with rep off for the whole window (single vs bulk).
        AbsenceVisitsModel awaySingle = CreateModel(req =>
            req.Method == HttpMethod.Put
                ? new HttpResponseMessage(HttpStatusCode.BadRequest)
                : JsonResponse(reloaded));
        awaySingle.VisitIds = [101];
        awaySingle.Decision = "Cover";
        awaySingle.CoveringRepId = "rep-away";
        Assert.IsType<PageResult>(await awaySingle.OnPostAsync(SeenStart, SeenEnd, CancellationToken.None));
        Assert.Equal("The covering rep is off themselves until it is due. Choose another rep.", awaySingle.Problem);

        AbsenceVisitsModel awayBulk = CreateModel(req =>
            req.Method == HttpMethod.Put
                ? new HttpResponseMessage(HttpStatusCode.BadRequest)
                : JsonResponse(reloaded));
        awayBulk.VisitIds = [101];
        awayBulk.Decision = "Cover";
        awayBulk.CoveringRepId = "rep-away";
        Assert.IsType<PageResult>(
            await awayBulk.OnPostAllAsync(SeenStart, SeenEnd, includeDecided: false, CancellationToken.None));
        Assert.Equal(
            $"Nothing was saved. {Shop.FullName}: The covering rep is off themselves until it is due. Choose another rep.",
            awayBulk.Problem);
        Assert.Null(awayBulk.ProblemVisitId);

        // Fallback message when no specific rule explains the 400.
        AbsenceVisitsModel fallback = CreateModel(req =>
            req.Method == HttpMethod.Put
                ? new HttpResponseMessage(HttpStatusCode.BadRequest)
                : JsonResponse(reloaded));
        fallback.VisitIds = [101];
        fallback.Decision = "Keep";
        Assert.IsType<PageResult>(await fallback.OnPostAsync(SeenStart, SeenEnd, CancellationToken.None));
        Assert.Equal("This could not be saved. Check it and try again.", fallback.Problem);
    }

    [Fact]
    public async Task Should_PropagateStaffAccessFailure_When_DecideCallFails()
    {
        AbsenceVisitsModel forbidden = CreateModel(_ => new HttpResponseMessage(HttpStatusCode.Forbidden));
        forbidden.VisitIds = [101];
        forbidden.Decision = "Keep";

        ViewResult denied = Assert.IsType<ViewResult>(
            await forbidden.OnPostAsync(SeenStart, SeenEnd, CancellationToken.None));
        Assert.Equal(StatusCodes.Status403Forbidden, denied.StatusCode);
    }

    private static AbsenceVisitPageDto CreatePage(CoveringRepDto[]? reps = null) =>
        new(
            new AbsenceDecisionsDto(
                Today,
                AbsenceId,
                "rep-1",
                "Dara Quinn",
                new AbsentDaysDto(SeenStart, SeenEnd, null),
                [
                    new AffectedVisitDto(
                        101,
                        Shop,
                        Today,
                        SeenEnd,
                        SeenStart,
                        null,
                        null,
                        null,
                        null,
                        null,
                        null,
                        SeenEnd.AddDays(5),
                        NeedsDecision: true)
                ]),
            reps ?? [new CoveringRepDto("rep-2", "Aoife", "aoife@test", [])]);

    private static AbsenceVisitsModel CreateModel(Func<HttpRequestMessage, HttpResponseMessage> send)
    {
        var http = new HttpClient(new StubHandler(send)) { BaseAddress = new Uri("https://sales.test") };
        var client = new ManagerClient(http, NullLogger<ManagerClient>.Instance);
        return new AbsenceVisitsModel(client)
        {
            Id = AbsenceId,
            PageContext = new PageContext
            {
                HttpContext = new DefaultHttpContext(),
                ActionDescriptor = new CompiledPageActionDescriptor
                {
                    ViewEnginePath = "/Pages/Staff/Manager/AbsenceVisits"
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
