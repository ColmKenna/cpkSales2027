using Sales.Api.Data;
using Sales.Api.Features.Directory;

namespace Sales.Api.UnitTests;

public sealed class DirectoryTypeStoreTests : OrderingTestBase
{
    private DirectoryTypeStore _store = null!;
    private int _customer;
    private int _location;

    public static TheoryData<int> Kinds => [(int)DirectoryTypeKind.Locations, (int)DirectoryTypeKind.Contacts];

    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();
        _store = new DirectoryTypeStore(_db);
        var geography = new GeographyStore(_db);
        int town = await geography.AddTownAsync("Rathdrum");
        var customers = new CustomerStore(_db);
        _customer = (await customers.AddAsync("Murphy Group"))!.Id;
        _location = (await customers.AddLocationAsync(_customer, "Murphy's Rathdrum", town)).Location!.Id;
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task Should_DeleteOnlyWhatNothingHas_When_OneOfTwoTypesIsUsed(int kindValue)
    {
        var kind = (DirectoryTypeKind)kindValue;
        int used = (await _store.AddAsync(kind, "Used"))!.Id, spare = (await _store.AddAsync(kind, "Spare"))!.Id;
        await UseAsync(kind, used);

        Assert.Equal(DeleteTypeStatus.InUse, (await _store.DeleteAsync(kind, used)).Status);
        Assert.Equal(DeleteTypeStatus.Deleted, (await _store.DeleteAsync(kind, spare)).Status);
        Assert.Equal(DeleteTypeStatus.NotFound, (await _store.DeleteAsync(kind, spare)).Status);
        Assert.Equal([new DirectoryTypeSummary(used, "Used", false, 1)], await _store.ListAsync(kind));
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task Should_KeepItsUsersAndItsName_When_ATypeIsArchived(int kindValue)
    {
        var kind = (DirectoryTypeKind)kindValue;
        int type = (await _store.AddAsync(kind, "Used"))!.Id;
        await UseAsync(kind, type);

        Assert.Equal(new DirectoryTypeSummary(type, "Used", true, 1), await _store.SetArchivedAsync(kind, type, true));
        Assert.Null(await _store.AddAsync(kind, "USED"));
        Assert.Equal(new DirectoryTypeSummary(type, "Used", false, 1), await _store.SetArchivedAsync(kind, type, false));
        Assert.Null(await _store.SetArchivedAsync(kind, 999, true));
    }

    [Fact]
    public async Task Should_KeepTheListsApart_When_TheyHaveTheSameName()
    {
        Assert.NotNull(await _store.AddAsync(DirectoryTypeKind.Locations, "Wholesaler"));
        Assert.NotNull(await _store.AddAsync(DirectoryTypeKind.Contacts, "Wholesaler"));

        await _store.SetArchivedAsync(DirectoryTypeKind.Contacts, 1, true);

        Assert.False(Assert.Single(await _store.ListAsync(DirectoryTypeKind.Locations)).IsArchived);
    }

    [Fact]
    public async Task Should_CountContactsWhoAreInactive_When_TheyHaveTheType()
    {
        int owner = (await _store.AddAsync(DirectoryTypeKind.Contacts, "Owner"))!.Id;
        var contacts = new ContactStore(_db);
        int mary = (await contacts.AddAsync(_customer, _location, "Mary Walsh", owner)).Contact!.Id;
        await contacts.SetActiveAsync(_customer, _location, mary, false);

        Assert.Equal(1, Assert.Single(await _store.ListAsync(DirectoryTypeKind.Contacts)).UseCount);
        Assert.Equal(DeleteTypeStatus.InUse, (await _store.DeleteAsync(DirectoryTypeKind.Contacts, owner)).Status);
    }

    private async Task UseAsync(DirectoryTypeKind kind, int type)
    {
        if (kind == DirectoryTypeKind.Contacts)
        {
            await new ContactStore(_db).AddAsync(_customer, _location, "Mary Walsh", type);
            return;
        }

        await new LocationSetupStore(_db).SetAsync(
            _customer, _location, new LocationSetup(type, [], null), new LocationSetup(null, [], null));
    }
}
