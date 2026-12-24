namespace Sales.Web.Pages.Staff.HeadOffice;

internal static class ProductCount
{
    public static string Describe(int count) => count == 1 ? "1 product" : $"{count} products";
}
