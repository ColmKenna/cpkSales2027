using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.HeadOffice;

/// <summary>A product's brands, supplier, profile and attributes as Head Office chooses them. Null means none.</summary>
public sealed class ClassificationForm
{
    public int? PrimaryBrandId { get; set; }
    public int[] AlternativeBrandIds { get; set; } = [];
    public int? SupplierId { get; set; }
    public int? ProfileId { get; set; }
    public int[] AttributeIds { get; set; } = [];

    public static ClassificationForm For(ProductClassificationDto saved) => new()
    {
        PrimaryBrandId = saved.PrimaryBrandId,
        AlternativeBrandIds = saved.AlternativeBrandIds,
        SupplierId = saved.SupplierId,
        ProfileId = saved.ProfileId,
        AttributeIds = saved.AttributeIds
    };

    public ProductClassificationDto ToDto() =>
        new(ProfileId, AttributeIds, PrimaryBrandId, AlternativeBrandIds, SupplierId);
}
