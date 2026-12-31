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

public sealed class AbsencesModelTests
{
    private static readonly DateOnly Today = new(2026, 10, 5);
    private static readonly DateOnly Start = new(2026, 10, 12);
    private static readonly DateOnly End = new(2026, 10, 14);

    [Fact]
    public async Task Should_LoadPageAndPropagateAccessFailure_When_GettingAbsences()
    {
        AbsencePageDto page = CreatePage();
        AbsencesModel model = CreateModel(_ => JsonResponse(page));

        Assert.IsType<PageResult>(await model.OnGetAsync(CancellationToken.None));
        Assert.Equal(Today, model.Data.Today);

        AbsencesModel forbidden = CreateModel(_ => new HttpResponseMessage(HttpStatusCode.Forbidden));
        ViewResult denied = Assert.IsType<ViewResult>(await forbidden.OnGetAsync(CancellationToken.None));
        Assert.Equal(StatusCodes.Status403Forbidden, denied.StatusCode);

        AbsencesModel failed = CreateModel(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError));
        ViewResult unavailable = Assert.IsType<ViewResult>(await failed.OnGetAsync(CancellationToken.None));
        Assert.Equal(StatusCodes.Status503ServiceUnavailable, unavailable.StatusCode);
    }

    [Fact]
    public async Task Should_ReloadAndAddFieldErrors_When_RequiredInputsAreMissing()
    {
        AbsencePageDto page = CreatePage();

        AbsencesModel missingRep = CreateModel(_ => JsonResponse(page));
        missingRep.StartsOn = Start;
        missingRep.EndsOn = End;
        Assert.IsType<PageResult>(await missingRep.OnPostAsync(null, null, null, CancellationToken.None));
        Assert.Equal("Choose a rep.", missingRep.Problem);
        Assert.Equal("true", missingRep.InvalidField(nameof(AbsencesModel.RepId)));

        AbsencesModel missingStart = CreateModel(_ => JsonResponse(page));
        missingStart.RepId = "rep-1";
        missingStart.EndsOn = End;
        Assert.IsType<PageResult>(await missingStart.OnPostAsync(null, null, null, CancellationToken.None));
        Assert.Equal("Enter the first and the last day off.", missingStart.Problem);
        Assert.Equal("true", missingStart.InvalidField(nameof(AbsencesModel.StartsOn)));
        Assert.Null(missingStart.InvalidField(nameof(AbsencesModel.EndsOn)));

        AbsencesModel missingBothDates = CreateModel(_ => JsonResponse(page));
        missingBothDates.RepId = "rep-1";
        Assert.IsType<PageResult>(await missingBothDates.OnPostAsync(null, null, null, CancellationToken.None));
        Assert.Equal("Enter the first and the last day off.", missingBothDates.Problem);
        Assert.Equal("true", missingBothDates.InvalidField(nameof(AbsencesModel.StartsOn)));
        Assert.Equal("true", missingBothDates.InvalidField(nameof(AbsencesModel.EndsOn)));
    }

    [Fact]
    public async Task Should_FormatStatusMessageAndRedirect_When_RecordingAbsenceSucceeds()
    {
        var savedDays = new AbsentDaysDto(Start, End, null);

        string? capturedBody = null;
        AbsencesModel zeroVisits = CreateModel(req =>
        {
            capturedBody = req.Content?.ReadAsStringAsync().GetAwaiter().GetResult();
            return JsonResponse(new RecordedAbsenceDto("Aoife Byrne", savedDays, 0, [], null));
        });
        zeroVisits.RepId = "rep-1";
        zeroVisits.StartsOn = Start;
        zeroVisits.EndsOn = End;
        zeroVisits.Hours = "3.5";
        Assert.IsType<RedirectToPageResult>(await zeroVisits.OnPostAsync(Start, End.AddDays(1), null, CancellationToken.None));
        Assert.Equal($"Aoife Byrne is off: {savedDays.Text}.", zeroVisits.StatusMessage);
        Assert.NotNull(capturedBody);
        Assert.Contains("\"minutesOff\":210", capturedBody);
        Assert.Contains("\"extended\":", capturedBody);

        AbsencesModel oneVisit = CreateModel(_ =>
            JsonResponse(new RecordedAbsenceDto("Aoife Byrne", savedDays, 1, [], null)));
        oneVisit.RepId = "rep-1";
        oneVisit.StartsOn = Start;
        oneVisit.EndsOn = End;
        Assert.IsType<RedirectToPageResult>(await oneVisit.OnPostAsync(null, null, null, CancellationToken.None));
        Assert.Equal(
            $"Aoife Byrne is off: {savedDays.Text}. 1 visit was on these days and needs another day.",
            oneVisit.StatusMessage);

        AbsencesModel manyVisits = CreateModel(_ =>
            JsonResponse(new RecordedAbsenceDto("Aoife Byrne", savedDays, 3, [], null)));
        manyVisits.RepId = "rep-1";
        manyVisits.StartsOn = Start;
        manyVisits.EndsOn = End;
        Assert.IsType<RedirectToPageResult>(await manyVisits.OnPostAsync(null, null, null, CancellationToken.None));
        Assert.Equal(
            $"Aoife Byrne is off: {savedDays.Text}. 3 visits were on these days and need another day.",
            manyVisits.StatusMessage);
    }

    [Fact]
    public async Task Should_ReloadAndExposeOverlap_When_RecordedAbsenceHasNoSavedDays()
    {
        AbsencePageDto reloaded = CreatePage();
        var overlap = new RecordedAbsenceDto(
            "Aoife Byrne",
            Days: null,
            VisitsOffTheirDay: 0,
            Existing: [new AbsentDaysDto(Start, End, null)],
            Extended: new AbsentDaysDto(Start, End.AddDays(2), null));
        AbsencesModel model = CreateModel(req =>
            req.Method == HttpMethod.Post ? JsonResponse(overlap) : JsonResponse(reloaded));
        model.RepId = "rep-1";
        model.StartsOn = End;
        model.EndsOn = End.AddDays(2);

        Assert.IsType<PageResult>(await model.OnPostAsync(null, null, null, CancellationToken.None));
        Assert.NotNull(model.Overlap);
        Assert.Equal("Aoife Byrne", model.Overlap.RepName);
        Assert.Null(model.Overlap.Days);
        Assert.Equal(overlap.Extended, model.Overlap.Extended);
        Assert.Equal(overlap.Existing, model.Overlap.Existing);
        Assert.Null(model.StatusMessage);
        Assert.Equal(reloaded.Today, model.Data.Today);
    }

    [Fact]
    public async Task Should_ReloadAndMapRefusalField_When_RecordAbsenceReturnsBadRequest()
    {
        AbsencePageDto reloaded = CreatePage();

        // End before start -> EndsOn error.
        AbsencesModel endBeforeStart = CreateModel(req =>
            req.Method == HttpMethod.Post
                ? new HttpResponseMessage(HttpStatusCode.BadRequest)
                : JsonResponse(reloaded));
        endBeforeStart.RepId = "rep-1";
        endBeforeStart.StartsOn = End;
        endBeforeStart.EndsOn = Start;
        Assert.IsType<PageResult>(await endBeforeStart.OnPostAsync(null, null, null, CancellationToken.None));
        Assert.Equal("The last day off can't be before the first.", endBeforeStart.Problem);
        Assert.Equal("true", endBeforeStart.InvalidField(nameof(AbsencesModel.EndsOn)));

        // Unreadable hours -> MinutesOff = 0 -> Hours error.
        AbsencesModel badHours = CreateModel(req =>
            req.Method == HttpMethod.Post
                ? new HttpResponseMessage(HttpStatusCode.BadRequest)
                : JsonResponse(reloaded));
        badHours.RepId = "rep-1";
        badHours.StartsOn = Start;
        badHours.EndsOn = Start;
        badHours.Hours = "soon";
        Assert.IsType<PageResult>(await badHours.OnPostAsync(null, null, null, CancellationToken.None));
        Assert.Equal("Enter the hours off in quarters of an hour, such as 3.75 or 4.", badHours.Problem);
        Assert.Equal("true", badHours.InvalidField(nameof(AbsencesModel.Hours)));

        // Unknown rep -> fallback message without field error.
        AbsencesModel unknownRep = CreateModel(req =>
            req.Method == HttpMethod.Post
                ? new HttpResponseMessage(HttpStatusCode.BadRequest)
                : JsonResponse(reloaded));
        unknownRep.RepId = "missing";
        unknownRep.StartsOn = Start;
        unknownRep.EndsOn = End;
        Assert.IsType<PageResult>(await unknownRep.OnPostAsync(null, null, null, CancellationToken.None));
        Assert.Equal("These days could not be saved. Check them and try again.", unknownRep.Problem);
    }

    [Fact]
    public async Task Should_HandleEndAbsenceValidationSuccessConflictAndFailure_When_EndingAbsence()
    {
        AbsencePageDto reloaded = CreatePage();

        AbsencesModel missingSeen = CreateModel(_ => JsonResponse(reloaded));
        Assert.IsType<BadRequestResult>(await missingSeen.OnPostEndAsync(7, null, End, null, CancellationToken.None));
        Assert.IsType<BadRequestResult>(await missingSeen.OnPostEndAsync(7, Start, null, null, CancellationToken.None));

        AbsencesModel removed = CreateModel(_ => JsonResponse(new EndedAbsenceDto(7, IsRemoved: true)));
        Assert.IsType<RedirectToPageResult>(await removed.OnPostEndAsync(7, Start, End, null, CancellationToken.None));
        Assert.Equal(
            "The absence was removed. Visits that lost their day still need another, and what was decided about them is undone.",
            removed.StatusMessage);

        AbsencesModel ended = CreateModel(_ => JsonResponse(new EndedAbsenceDto(7, IsRemoved: false)));
        Assert.IsType<RedirectToPageResult>(await ended.OnPostEndAsync(7, Start, End, null, CancellationToken.None));
        Assert.Equal(
            "The absence was ended. Visits that lost their day still need another.",
            ended.StatusMessage);

        AbsencesModel conflict = CreateModel(req =>
            req.Method == HttpMethod.Delete
                ? new HttpResponseMessage(HttpStatusCode.Conflict)
                : JsonResponse(reloaded));
        Assert.IsType<PageResult>(await conflict.OnPostEndAsync(7, Start, End, null, CancellationToken.None));
        Assert.Equal(
            "This absence was changed or ended while you had this page open, so nothing was saved. This is what is recorded now.",
            conflict.EndProblem);
        Assert.Equal(reloaded.Today, conflict.Data.Today);

        AbsencesModel notFound = CreateModel(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        Assert.IsType<NotFoundResult>(await notFound.OnPostEndAsync(7, Start, End, null, CancellationToken.None));
    }

    private static AbsencePageDto CreatePage() =>
        new(
            Today,
            [new AbsenceRepDto("rep-1", "Aoife Byrne", "aoife@test", 480)],
            []);

    private static AbsencesModel CreateModel(Func<HttpRequestMessage, HttpResponseMessage> send)
    {
        var http = new HttpClient(new StubHandler(send)) { BaseAddress = new Uri("https://sales.test") };
        var client = new ManagerClient(http, NullLogger<ManagerClient>.Instance);
        return new AbsencesModel(client)
        {
            PageContext = new PageContext
            {
                HttpContext = new DefaultHttpContext(),
                ActionDescriptor = new CompiledPageActionDescriptor
                {
                    ViewEnginePath = "/Pages/Staff/Manager/Absences"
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
