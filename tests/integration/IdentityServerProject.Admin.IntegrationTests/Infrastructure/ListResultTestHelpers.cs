namespace IdentityServerProject.Admin.IntegrationTests.Infrastructure;

internal static class ListResultTestHelpers
{
    internal static ListResult<T> EmptyListResult<T>(int pageNumber = 1, int pageSize = 10) => new()
    {
        Items = [],
        TotalCount = 0,
        PageNumber = pageNumber,
        PageSize = pageSize
    };
}
