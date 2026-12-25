namespace Sales.Web.Services;

public sealed record CustomerDto(int Id, string Name);
public sealed record CustomerListDto(CustomerDto[] Items, string? Next);
public sealed record LocationDto(int Id, string Name, TownDto Town);
public sealed record CustomerDetailsDto(CustomerDto Customer, LocationDto[] Locations, int? Next);

public sealed record ContactDto(int Id, string Name);
public sealed record LocationDetailsDto(
    CustomerDto Customer, LocationDto Location, int? MainContactId, ContactDto[] Contacts, ContactDto[] OtherContacts);
