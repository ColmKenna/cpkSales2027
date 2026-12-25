using System.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Pricing;

namespace Sales.Api.UnitTests;

public sealed class HeadOfficeEndpointResultMappingTests
{
    private static readonly CatalogItemSummary SampleItem = new(
        Guid.Parse("11111111-1111-1111-1111-111111111111"),
        "SKU-001",
        "Sample Product",
        12.50m,
        new ProductMeasure(UnitOfMeasure.Each, 1m, 1m));

    [Fact]
    public void Should_MapAddPlaceStatus_When_KnownStatus()
    {
        var place = new Place(1, "Galway");

        Created<Place> created = Assert.IsType<Created<Place>>(
            GeographyEndpoints.ToResult(new AddPlaceResult(AddPlaceStatus.Added, place)));
        Assert.Null(created.Location);
        Assert.Equal(place, created.Value);

        Assert.IsType<NotFound>(
            GeographyEndpoints.ToResult(new AddPlaceResult(AddPlaceStatus.ParentNotFound)));
        Assert.IsType<Conflict>(
            GeographyEndpoints.ToResult(new AddPlaceResult(AddPlaceStatus.DuplicateName)));
    }

    [Fact]
    public void Should_ThrowUnreachableException_When_AddPlaceStatusIsUnexpected()
    {
        UnreachableException ex = Assert.Throws<UnreachableException>(() =>
            GeographyEndpoints.ToResult(new AddPlaceResult((AddPlaceStatus)999)));
        Assert.Contains("999", ex.Message);
    }

    [Fact]
    public void Should_MapDeleteTownStatus_When_KnownStatus()
    {
        var town = new TownDetails(
            new TownSummary(2, "Ennis", "Clare", "Munster"),
            1,
            2,
            null,
            false,
            0,
            true);

        Ok<TownDetails> ok = Assert.IsType<Ok<TownDetails>>(
            GeographyEndpoints.ToResult(new DeleteTownResult(DeleteTownStatus.Deleted, town)));
        Assert.Equal(town, ok.Value);

        Assert.IsType<NotFound>(
            GeographyEndpoints.ToResult(new DeleteTownResult(DeleteTownStatus.NotFound)));
        Assert.IsType<Conflict>(
            GeographyEndpoints.ToResult(new DeleteTownResult(DeleteTownStatus.InUse)));
    }

    [Fact]
    public void Should_ThrowUnreachableException_When_DeleteTownStatusIsUnexpected()
    {
        UnreachableException ex = Assert.Throws<UnreachableException>(() =>
            GeographyEndpoints.ToResult(new DeleteTownResult((DeleteTownStatus)999)));
        Assert.Contains("999", ex.Message);
    }

    [Fact]
    public void Should_MapAddLocationStatus_When_KnownStatus()
    {
        var location = new LocationSummary(
            10, "Main Depot", new TownSummary(2, "Ennis", "Clare", "Munster"), IsClosed: false);

        Created<LocationSummary> created = Assert.IsType<Created<LocationSummary>>(
            CustomerEndpoints.ToResult(new AddLocationResult(AddLocationStatus.Added, location)));
        Assert.Null(created.Location);
        Assert.Equal(location, created.Value);

        Assert.IsType<NotFound>(
            CustomerEndpoints.ToResult(new AddLocationResult(AddLocationStatus.CustomerNotFound)));

        ProblemHttpResult validation = Assert.IsType<ProblemHttpResult>(
            CustomerEndpoints.ToResult(new AddLocationResult(AddLocationStatus.TownNotFound)));
        Assert.Equal(StatusCodes.Status400BadRequest, validation.StatusCode);
        HttpValidationProblemDetails details = Assert.IsType<HttpValidationProblemDetails>(validation.ProblemDetails);
        Assert.Equal(["Choose a town."], details.Errors["TownId"]);

        Assert.IsType<Conflict>(
            CustomerEndpoints.ToResult(new AddLocationResult(AddLocationStatus.DuplicateName)));
    }

    [Fact]
    public void Should_ThrowUnreachableException_When_AddLocationStatusIsUnexpected()
    {
        UnreachableException ex = Assert.Throws<UnreachableException>(() =>
            CustomerEndpoints.ToResult(new AddLocationResult((AddLocationStatus)999)));
        Assert.Contains("999", ex.Message);
    }

    [Fact]
    public void Should_MapAddContactStatus_When_KnownStatus()
    {
        var contact = new ContactSummary(5, "Aoife Murphy");

        Created<ContactSummary> created = Assert.IsType<Created<ContactSummary>>(
            ContactEndpoints.ToResult(new AddContactResult(AddContactStatus.Added, contact)));
        Assert.Null(created.Location);
        Assert.Equal(contact, created.Value);

        Assert.IsType<NotFound>(
            ContactEndpoints.ToResult(new AddContactResult(AddContactStatus.LocationNotFound)));
        Assert.IsType<Conflict>(
            ContactEndpoints.ToResult(new AddContactResult(AddContactStatus.DuplicateName)));

        ProblemHttpResult validation = Assert.IsType<ProblemHttpResult>(
            ContactEndpoints.ToResult(new AddContactResult(AddContactStatus.TypeNotAvailable)));
        Assert.Equal(StatusCodes.Status400BadRequest, validation.StatusCode);
        HttpValidationProblemDetails details = Assert.IsType<HttpValidationProblemDetails>(validation.ProblemDetails);
        Assert.Equal(["Choose another Contact Type."], details.Errors["TypeId"]);
    }

    [Fact]
    public void Should_ThrowUnreachableException_When_AddContactStatusIsUnexpected()
    {
        UnreachableException ex = Assert.Throws<UnreachableException>(() =>
            ContactEndpoints.ToResult(new AddContactResult((AddContactStatus)999)));
        Assert.Contains("999", ex.Message);
    }

    [Fact]
    public void Should_MapSetContactTypeStatus_When_KnownStatus()
    {
        var contact = new ContactWithType(5, "Aoife Murphy", new TypeChoice(7, "Buyer", false));

        Ok<ContactWithType> ok = Assert.IsType<Ok<ContactWithType>>(
            ContactEndpoints.ToResult(new SetContactTypeResult(SetContactTypeStatus.Saved, contact)));
        Assert.Equal(contact, ok.Value);

        Assert.IsType<NotFound>(
            ContactEndpoints.ToResult(new SetContactTypeResult(SetContactTypeStatus.NotFound)));
        Assert.IsType<Conflict>(
            ContactEndpoints.ToResult(new SetContactTypeResult(SetContactTypeStatus.TypeNotAvailable)));
    }

    [Fact]
    public void Should_ThrowUnreachableException_When_SetContactTypeStatusIsUnexpected()
    {
        UnreachableException ex = Assert.Throws<UnreachableException>(() =>
            ContactEndpoints.ToResult(new SetContactTypeResult((SetContactTypeStatus)999)));
        Assert.Contains("999", ex.Message);
    }

    [Fact]
    public void Should_MapLinkContactStatus_When_KnownStatus()
    {
        var contact = new ContactSummary(5, "Aoife Murphy");

        Ok<ContactSummary> ok = Assert.IsType<Ok<ContactSummary>>(
            ContactEndpoints.ToResult(new LinkContactResult(LinkContactStatus.Linked, contact)));
        Assert.Equal(contact, ok.Value);

        Assert.IsType<NotFound>(
            ContactEndpoints.ToResult(new LinkContactResult(LinkContactStatus.NotFound)));
        Assert.IsType<Conflict>(
            ContactEndpoints.ToResult(new LinkContactResult(LinkContactStatus.ContactInactive)));
    }

    [Fact]
    public void Should_ThrowUnreachableException_When_LinkContactStatusIsUnexpected()
    {
        UnreachableException ex = Assert.Throws<UnreachableException>(() =>
            ContactEndpoints.ToResult(new LinkContactResult((LinkContactStatus)999)));
        Assert.Contains("999", ex.Message);
    }

    [Fact]
    public void Should_MapSetContactActiveStatus_When_KnownStatus()
    {
        var change = new ContactActiveChange(
            new ContactSummary(5, "Aoife Murphy"),
            new ContactSummary(6, "Liam Byrne"),
            []);

        Ok<ContactActiveChange> ok = Assert.IsType<Ok<ContactActiveChange>>(
            ContactEndpoints.ToResult(new SetContactActiveResult(SetContactActiveStatus.Saved, change)));
        Assert.Equal(change, ok.Value);

        Assert.IsType<NotFound>(
            ContactEndpoints.ToResult(new SetContactActiveResult(SetContactActiveStatus.NotFound)));
        Assert.IsType<Conflict>(
            ContactEndpoints.ToResult(new SetContactActiveResult(SetContactActiveStatus.NotReplaced)));
    }

    [Fact]
    public void Should_ThrowUnreachableException_When_SetContactActiveStatusIsUnexpected()
    {
        UnreachableException ex = Assert.Throws<UnreachableException>(() =>
            ContactEndpoints.ToResult(new SetContactActiveResult((SetContactActiveStatus)999)));
        Assert.Contains("999", ex.Message);
    }

    [Fact]
    public void Should_MapReplaceMainContactStatus_When_KnownStatus()
    {
        var contact = new ContactSummary(6, "Liam Byrne");

        Ok<ContactSummary> ok = Assert.IsType<Ok<ContactSummary>>(
            ContactEndpoints.ToResult(new ReplaceMainContactResult(ReplaceMainContactStatus.Replaced, contact)));
        Assert.Equal(contact, ok.Value);

        Assert.IsType<NotFound>(
            ContactEndpoints.ToResult(new ReplaceMainContactResult(ReplaceMainContactStatus.NotFound)));
        Assert.IsType<Conflict>(
            ContactEndpoints.ToResult(new ReplaceMainContactResult(ReplaceMainContactStatus.MainContactChanged)));
        Assert.IsType<Conflict>(
            ContactEndpoints.ToResult(new ReplaceMainContactResult(ReplaceMainContactStatus.ContactInactive)));
    }

    [Fact]
    public void Should_ThrowUnreachableException_When_ReplaceMainContactStatusIsUnexpected()
    {
        UnreachableException ex = Assert.Throws<UnreachableException>(() =>
            ContactEndpoints.ToResult(new ReplaceMainContactResult((ReplaceMainContactStatus)999)));
        Assert.Contains("999", ex.Message);
    }

    [Fact]
    public void Should_MapAddCategoryStatus_When_KnownStatus()
    {
        var category = new CategoryLink(3, "Beverages");

        Created<CategoryLink> created = Assert.IsType<Created<CategoryLink>>(
            CategoryEndpoints.ToResult(new AddCategoryResult(AddCategoryStatus.Added, category)));
        Assert.Null(created.Location);
        Assert.Equal(category, created.Value);

        Assert.IsType<NotFound>(
            CategoryEndpoints.ToResult(new AddCategoryResult(AddCategoryStatus.ParentNotFound)));
        Assert.IsType<Conflict>(
            CategoryEndpoints.ToResult(new AddCategoryResult(AddCategoryStatus.DuplicateName)));
    }

    [Fact]
    public void Should_ThrowUnreachableException_When_AddCategoryStatusIsUnexpected()
    {
        UnreachableException ex = Assert.Throws<UnreachableException>(() =>
            CategoryEndpoints.ToResult(new AddCategoryResult((AddCategoryStatus)999)));
        Assert.Contains("999", ex.Message);
    }

    [Fact]
    public void Should_MapRenameCategoryStatus_When_KnownStatus()
    {
        var category = new CategoryLink(3, "Soft Drinks");

        Ok<CategoryLink> ok = Assert.IsType<Ok<CategoryLink>>(
            CategoryEndpoints.ToResult(new RenameCategoryResult(RenameCategoryStatus.Renamed, category)));
        Assert.Equal(category, ok.Value);

        Assert.IsType<NotFound>(
            CategoryEndpoints.ToResult(new RenameCategoryResult(RenameCategoryStatus.NotFound)));
        Assert.IsType<Conflict>(
            CategoryEndpoints.ToResult(new RenameCategoryResult(RenameCategoryStatus.DuplicateName)));
    }

    [Fact]
    public void Should_ThrowUnreachableException_When_RenameCategoryStatusIsUnexpected()
    {
        UnreachableException ex = Assert.Throws<UnreachableException>(() =>
            CategoryEndpoints.ToResult(new RenameCategoryResult((RenameCategoryStatus)999)));
        Assert.Contains("999", ex.Message);
    }

    [Fact]
    public void Should_MapMoveCategoryStatus_When_KnownStatus()
    {
        var preview = new CategoryMovePreview(
            [new CategoryLink(3, "Soft Drinks")],
            [new CategoryLink(1, "Drinks")],
            CategoryMoveStatus.Allowed,
            new CategoryMoveImpact(1, 4));

        IResult moved = CategoryEndpoints.ToResult(new MoveCategoryResult(MoveCategoryStatus.Moved, preview));
        IStatusCodeHttpResult statusResult = Assert.IsAssignableFrom<IStatusCodeHttpResult>(moved);
        Assert.Equal(StatusCodes.Status200OK, statusResult.StatusCode);

        Assert.IsType<NotFound>(
            CategoryEndpoints.ToResult(new MoveCategoryResult(MoveCategoryStatus.NotFound)));
        Assert.IsType<Conflict>(
            CategoryEndpoints.ToResult(new MoveCategoryResult(MoveCategoryStatus.Refused)));
    }

    [Fact]
    public void Should_ThrowUnreachableException_When_MoveCategoryStatusIsUnexpected()
    {
        UnreachableException ex = Assert.Throws<UnreachableException>(() =>
            CategoryEndpoints.ToResult(new MoveCategoryResult((MoveCategoryStatus)999)));
        Assert.Contains("999", ex.Message);
    }

    [Fact]
    public void Should_MapArchiveCategoryStatus_When_KnownStatus()
    {
        var preview = new CategoryArchivePreview(
            [new CategoryLink(3, "Soft Drinks")],
            [new CategoryLink(1, "Drinks")],
            CategoryArchiveStatus.Allowed,
            new CategoryArchiveImpact(0, 2));

        IResult archived = CategoryEndpoints.ToResult(new ArchiveCategoryResult(ArchiveCategoryStatus.Archived, preview));
        IStatusCodeHttpResult statusResult = Assert.IsAssignableFrom<IStatusCodeHttpResult>(archived);
        Assert.Equal(StatusCodes.Status200OK, statusResult.StatusCode);

        Assert.IsType<NotFound>(
            CategoryEndpoints.ToResult(new ArchiveCategoryResult(ArchiveCategoryStatus.NotFound)));
        Assert.IsType<Conflict>(
            CategoryEndpoints.ToResult(new ArchiveCategoryResult(ArchiveCategoryStatus.Refused)));
    }

    [Fact]
    public void Should_ThrowUnreachableException_When_ArchiveCategoryStatusIsUnexpected()
    {
        UnreachableException ex = Assert.Throws<UnreachableException>(() =>
            CategoryEndpoints.ToResult(new ArchiveCategoryResult((ArchiveCategoryStatus)999)));
        Assert.Contains("999", ex.Message);
    }

    [Fact]
    public void Should_MapUnarchiveCategoryStatus_When_KnownStatus()
    {
        var category = new CategoryLink(3, "Soft Drinks");

        Ok<CategoryLink> ok = Assert.IsType<Ok<CategoryLink>>(
            CategoryEndpoints.ToResult(new UnarchiveCategoryResult(UnarchiveCategoryStatus.Active, category)));
        Assert.Equal(category, ok.Value);

        Assert.IsType<NotFound>(
            CategoryEndpoints.ToResult(new UnarchiveCategoryResult(UnarchiveCategoryStatus.NotFound)));
        Assert.IsType<Conflict>(
            CategoryEndpoints.ToResult(new UnarchiveCategoryResult(UnarchiveCategoryStatus.ParentArchived)));
    }

    [Fact]
    public void Should_ThrowUnreachableException_When_UnarchiveCategoryStatusIsUnexpected()
    {
        UnreachableException ex = Assert.Throws<UnreachableException>(() =>
            CategoryEndpoints.ToResult(new UnarchiveCategoryResult((UnarchiveCategoryStatus)999)));
        Assert.Contains("999", ex.Message);
    }

    [Fact]
    public void Should_MapSetClassificationStatus_When_KnownStatus()
    {
        var classification = new ProductClassification(1, [2, 3], 4, [5], 6);

        Ok<ProductClassification> ok = Assert.IsType<Ok<ProductClassification>>(
            ProductEndpoints.ToResult(SetClassificationStatus.Set, classification));
        Assert.Equal(classification, ok.Value);

        Assert.IsType<NotFound>(
            ProductEndpoints.ToResult(SetClassificationStatus.ProductNotFound, classification));
        Assert.IsType<Conflict>(
            ProductEndpoints.ToResult(SetClassificationStatus.EntryNotAvailable, classification));
    }

    [Fact]
    public void Should_ThrowUnreachableException_When_SetClassificationStatusIsUnexpected()
    {
        var classification = new ProductClassification(null, [], null, [], null);

        UnreachableException ex = Assert.Throws<UnreachableException>(() =>
            ProductEndpoints.ToResult((SetClassificationStatus)999, classification));
        Assert.Contains("999", ex.Message);
    }

    [Fact]
    public void Should_MapSetMeasureStatus_When_KnownStatus()
    {
        Ok<CatalogItemSummary> ok = Assert.IsType<Ok<CatalogItemSummary>>(
            ProductEndpoints.ToResult(new SetMeasureResult(SetMeasureStatus.Set, SampleItem)));
        Assert.Equal(SampleItem, ok.Value);

        Assert.IsType<NotFound>(
            ProductEndpoints.ToResult(new SetMeasureResult(SetMeasureStatus.NotFound)));
        Assert.IsType<Conflict>(
            ProductEndpoints.ToResult(new SetMeasureResult(SetMeasureStatus.InRunOut)));
    }

    [Fact]
    public void Should_ThrowUnreachableException_When_SetMeasureStatusIsUnexpected()
    {
        UnreachableException ex = Assert.Throws<UnreachableException>(() =>
            ProductEndpoints.ToResult(new SetMeasureResult((SetMeasureStatus)999)));
        Assert.Contains("999", ex.Message);
    }

    [Fact]
    public void Should_MapSetRunOutStatus_When_KnownStatus()
    {
        const string payload = "run-out";

        Ok<string> ok = Assert.IsType<Ok<string>>(
            ProductEndpoints.ToResult(SetRunOutStatus.Set, payload));
        Assert.Equal(payload, ok.Value);

        Assert.IsType<NotFound>(
            ProductEndpoints.ToResult(SetRunOutStatus.NotFound, payload));
        Assert.IsType<Conflict>(
            ProductEndpoints.ToResult(SetRunOutStatus.Retired, payload));

        StatusCodeHttpResult preconditionFailed = Assert.IsType<StatusCodeHttpResult>(
            ProductEndpoints.ToResult(SetRunOutStatus.UnitChanged, payload));
        Assert.Equal(StatusCodes.Status412PreconditionFailed, preconditionFailed.StatusCode);
    }

    [Fact]
    public void Should_ThrowUnreachableException_When_SetRunOutStatusIsUnexpected()
    {
        UnreachableException ex = Assert.Throws<UnreachableException>(() =>
            ProductEndpoints.ToResult((SetRunOutStatus)999, "run-out"));
        Assert.Contains("999", ex.Message);
    }

    [Fact]
    public void Should_MapMarkProductStatus_When_KnownStatus()
    {
        const string payload = "mark-product";

        Ok<string> ok = Assert.IsType<Ok<string>>(
            ProductEndpoints.ToResult(MarkProductStatus.Marked, payload));
        Assert.Equal(payload, ok.Value);

        Assert.IsType<NotFound>(
            ProductEndpoints.ToResult(MarkProductStatus.NotFound, payload));
        Assert.IsType<Conflict>(
            ProductEndpoints.ToResult(MarkProductStatus.Retired, payload));
    }

    [Fact]
    public void Should_ThrowUnreachableException_When_MarkProductStatusIsUnexpected()
    {
        UnreachableException ex = Assert.Throws<UnreachableException>(() =>
            ProductEndpoints.ToResult((MarkProductStatus)999, "mark-product"));
        Assert.Contains("999", ex.Message);
    }

    [Fact]
    public void Should_MapPreviewRetirementStatus_When_KnownStatus()
    {
        var preview = new ProductRetirementPreview(
            new UnavailableProduct(SampleItem.Id, SampleItem.Sku, SampleItem.Name, 3, 2, 1),
            ["Core"]);

        Ok<ProductRetirementPreview> ok = Assert.IsType<Ok<ProductRetirementPreview>>(
            ProductEndpoints.ToResult(new PreviewRetirementResult(RetireProductStatus.Retired, preview)));
        Assert.Equal(preview, ok.Value);

        Assert.IsType<NotFound>(
            ProductEndpoints.ToResult(new PreviewRetirementResult(RetireProductStatus.NotFound)));
        Assert.IsType<Conflict>(
            ProductEndpoints.ToResult(new PreviewRetirementResult(RetireProductStatus.AlreadyRetired)));
    }

    [Fact]
    public void Should_ThrowUnreachableException_When_PreviewRetirementStatusIsUnexpected()
    {
        UnreachableException ex = Assert.Throws<UnreachableException>(() =>
            ProductEndpoints.ToResult(new PreviewRetirementResult((RetireProductStatus)999)));
        Assert.Contains("999", ex.Message);
    }

    [Fact]
    public void Should_MapRetireProductStatus_When_KnownStatus()
    {
        IResult retired = ProductEndpoints.ToResult(RetireProductStatus.Retired, SampleItem.Id);
        IStatusCodeHttpResult statusResult = Assert.IsAssignableFrom<IStatusCodeHttpResult>(retired);
        Assert.Equal(StatusCodes.Status200OK, statusResult.StatusCode);

        Assert.IsType<NotFound>(
            ProductEndpoints.ToResult(RetireProductStatus.NotFound, SampleItem.Id));
        Assert.IsType<Conflict>(
            ProductEndpoints.ToResult(RetireProductStatus.AlreadyRetired, SampleItem.Id));
    }

    [Fact]
    public void Should_ThrowUnreachableException_When_RetireProductStatusIsUnexpected()
    {
        UnreachableException ex = Assert.Throws<UnreachableException>(() =>
            ProductEndpoints.ToResult((RetireProductStatus)999, SampleItem.Id));
        Assert.Contains("999", ex.Message);
    }

    [Fact]
    public void Should_MapLinkReplacementStatus_When_KnownStatus()
    {
        Guid replacementId = Guid.Parse("22222222-2222-2222-2222-222222222222");

        IResult linked = ProductEndpoints.ToResult(LinkReplacementStatus.Linked, SampleItem.Id, replacementId);
        IStatusCodeHttpResult statusResult = Assert.IsAssignableFrom<IStatusCodeHttpResult>(linked);
        Assert.Equal(StatusCodes.Status200OK, statusResult.StatusCode);

        Assert.IsType<NotFound>(
            ProductEndpoints.ToResult(LinkReplacementStatus.NotFound, SampleItem.Id, replacementId));

        ProblemHttpResult validation = Assert.IsType<ProblemHttpResult>(
            ProductEndpoints.ToResult(LinkReplacementStatus.SameProduct, SampleItem.Id, SampleItem.Id));
        Assert.Equal(StatusCodes.Status400BadRequest, validation.StatusCode);
        HttpValidationProblemDetails details = Assert.IsType<HttpValidationProblemDetails>(validation.ProblemDetails);
        Assert.Equal(["A product can't replace itself."], details.Errors["replacementId"]);

        Assert.IsType<Conflict>(
            ProductEndpoints.ToResult(LinkReplacementStatus.LinkedTheOtherWay, SampleItem.Id, replacementId));
    }

    [Fact]
    public void Should_ThrowUnreachableException_When_LinkReplacementStatusIsUnexpected()
    {
        Guid replacementId = Guid.Parse("22222222-2222-2222-2222-222222222222");

        UnreachableException ex = Assert.Throws<UnreachableException>(() =>
            ProductEndpoints.ToResult((LinkReplacementStatus)999, SampleItem.Id, replacementId));
        Assert.Contains("999", ex.Message);
    }

    [Fact]
    public void Should_MapSetRestrictionGroupStatus_When_KnownStatus()
    {
        const string payload = "restriction-group";

        Ok<string> ok = Assert.IsType<Ok<string>>(
            ProductEndpoints.ToResult(SetRestrictionGroupStatus.Set, payload));
        Assert.Equal(payload, ok.Value);

        Assert.IsType<NotFound>(
            ProductEndpoints.ToResult(SetRestrictionGroupStatus.ProductNotFound, payload));
        Assert.IsType<Conflict>(
            ProductEndpoints.ToResult(SetRestrictionGroupStatus.GroupNotAvailable, payload));
    }

    [Fact]
    public void Should_ThrowUnreachableException_When_SetRestrictionGroupStatusIsUnexpected()
    {
        UnreachableException ex = Assert.Throws<UnreachableException>(() =>
            ProductEndpoints.ToResult((SetRestrictionGroupStatus)999, "restriction-group"));
        Assert.Contains("999", ex.Message);
    }

    [Fact]
    public void Should_MapChangeBasePriceStatus_When_KnownStatus()
    {
        Ok<CatalogItemSummary> ok = Assert.IsType<Ok<CatalogItemSummary>>(
            ProductEndpoints.ToResult(new ChangeBasePriceResult(ChangeBasePriceStatus.Changed, SampleItem)));
        Assert.Equal(SampleItem, ok.Value);

        Assert.IsType<NotFound>(
            ProductEndpoints.ToResult(new ChangeBasePriceResult(ChangeBasePriceStatus.NotFound)));
        Assert.IsType<Conflict>(
            ProductEndpoints.ToResult(new ChangeBasePriceResult(ChangeBasePriceStatus.CurrentPriceChanged)));
    }

    [Fact]
    public void Should_ThrowUnreachableException_When_ChangeBasePriceStatusIsUnexpected()
    {
        UnreachableException ex = Assert.Throws<UnreachableException>(() =>
            ProductEndpoints.ToResult(new ChangeBasePriceResult((ChangeBasePriceStatus)999)));
        Assert.Contains("999", ex.Message);
    }

    [Fact]
    public void Should_MapSchedulePriceStatus_When_KnownStatus()
    {
        var request = new ScheduledPrice(14.99m, new DateOnly(2027, 1, 15));

        Ok<ScheduledPrice> ok = Assert.IsType<Ok<ScheduledPrice>>(
            ProductEndpoints.ToResult(SchedulePriceStatus.Scheduled, request));
        Assert.Equal(request, ok.Value);

        Assert.IsType<NotFound>(
            ProductEndpoints.ToResult(SchedulePriceStatus.NotFound, request));

        ProblemHttpResult validation = Assert.IsType<ProblemHttpResult>(
            ProductEndpoints.ToResult(SchedulePriceStatus.NotInFuture, request));
        Assert.Equal(StatusCodes.Status400BadRequest, validation.StatusCode);
        HttpValidationProblemDetails details = Assert.IsType<HttpValidationProblemDetails>(validation.ProblemDetails);
        Assert.Equal(
            ["A scheduled price must start on a day after today, in Ireland."],
            details.Errors[nameof(ScheduledPrice.StartsOn)]);

        Assert.IsType<Conflict>(
            ProductEndpoints.ToResult(SchedulePriceStatus.DuplicateDate, request));
    }

    [Fact]
    public void Should_ThrowUnreachableException_When_SchedulePriceStatusIsUnexpected()
    {
        var request = new ScheduledPrice(14.99m, new DateOnly(2027, 1, 15));

        UnreachableException ex = Assert.Throws<UnreachableException>(() =>
            ProductEndpoints.ToResult((SchedulePriceStatus)999, request));
        Assert.Contains("999", ex.Message);
    }

    [Fact]
    public void Should_MapAddQuantityBreakStatus_When_KnownStatus()
    {
        var entry = new QuantityBreakEntry(10m, 11.25m, UnitOfMeasure.Each, true, null);

        Ok<QuantityBreakEntry> ok = Assert.IsType<Ok<QuantityBreakEntry>>(
            ProductEndpoints.ToResult(new AddQuantityBreakResult(AddQuantityBreakStatus.Added, entry)));
        Assert.Equal(entry, ok.Value);

        Assert.IsType<NotFound>(
            ProductEndpoints.ToResult(new AddQuantityBreakResult(AddQuantityBreakStatus.ProductNotFound)));

        StatusCodeHttpResult preconditionFailed = Assert.IsType<StatusCodeHttpResult>(
            ProductEndpoints.ToResult(new AddQuantityBreakResult(AddQuantityBreakStatus.UnitChanged)));
        Assert.Equal(StatusCodes.Status412PreconditionFailed, preconditionFailed.StatusCode);

        ProblemHttpResult validation = Assert.IsType<ProblemHttpResult>(
            ProductEndpoints.ToResult(new AddQuantityBreakResult(AddQuantityBreakStatus.NotAboveMinimum)));
        Assert.Equal(StatusCodes.Status400BadRequest, validation.StatusCode);
        HttpValidationProblemDetails details = Assert.IsType<HttpValidationProblemDetails>(validation.ProblemDetails);
        Assert.Equal(
            ["A break must start above the least that can be ordered."],
            details.Errors["FromQuantity"]);

        Assert.IsType<Conflict>(
            ProductEndpoints.ToResult(new AddQuantityBreakResult(AddQuantityBreakStatus.DuplicateQuantity)));
    }

    [Fact]
    public void Should_ThrowUnreachableException_When_AddQuantityBreakStatusIsUnexpected()
    {
        UnreachableException ex = Assert.Throws<UnreachableException>(() =>
            ProductEndpoints.ToResult(new AddQuantityBreakResult((AddQuantityBreakStatus)999)));
        Assert.Contains("999", ex.Message);
    }
}
