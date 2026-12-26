namespace Sales.Web.Services;

public sealed record RestrictionGroupDto(int Id, string Name, bool IsArchived, int ProductCount, int RepCount)
{
    public bool IsUsed => ProductCount > 0 || RepCount > 0;
}
