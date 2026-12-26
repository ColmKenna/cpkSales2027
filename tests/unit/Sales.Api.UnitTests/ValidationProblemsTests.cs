using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Sales.Api.Features;

namespace Sales.Api.UnitTests;

public sealed class ValidationProblemsTests
{
    [Fact]
    public void Should_ReturnHttp400ValidationProblemWithSingleFieldError_When_SingleFieldIsCalled()
    {
        IResult result = ValidationProblems.SingleField("Name", "Enter a name.");

        ProblemHttpResult problem = Assert.IsType<ProblemHttpResult>(result);
        Assert.Equal(StatusCodes.Status400BadRequest, problem.StatusCode);

        HttpValidationProblemDetails details = Assert.IsType<HttpValidationProblemDetails>(problem.ProblemDetails);
        Assert.Equal(StatusCodes.Status400BadRequest, details.Status);
        Assert.Null(details.Detail);
        KeyValuePair<string, string[]> entry = Assert.Single(details.Errors);
        Assert.Equal("Name", entry.Key);
        Assert.Equal(["Enter a name."], entry.Value);
    }

    [Theory]
    [InlineData("ProductIds", "Choose 1 to 200 products.")]
    [InlineData("Quantity", "Quantity must be above 0 and at most 1000.")]
    [InlineData("TownId", "Choose a town.")]
    public void Should_PreserveExactFieldKeyAndMessage_When_SingleFieldIsCalledWithDifferentInputs(
        string field, string message)
    {
        IResult result = ValidationProblems.SingleField(field, message);

        ProblemHttpResult problem = Assert.IsType<ProblemHttpResult>(result);
        HttpValidationProblemDetails details = Assert.IsType<HttpValidationProblemDetails>(problem.ProblemDetails);
        Assert.Equal(StatusCodes.Status400BadRequest, problem.StatusCode);
        Assert.Single(details.Errors);
        Assert.Equal([message], Assert.Contains(field, details.Errors));
    }
}
