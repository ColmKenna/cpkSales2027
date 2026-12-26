using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.HeadOffice;

/// <summary>The Location Types that Head Office can choose for a location, and reps for a prospect.</summary>
public sealed class LocationTypesModel(HeadOfficeCustomerClient api) : TypeListPageModel(
    api,
    new TypeList(
        "location-types", "./LocationTypes", "Location Types", "Location Type", "Location or Prospect",
        "Locations and Prospects",
        "A Location Type says what a shop is, such as \"Pharmacy\". A Location or Prospect has at most one. It sets no defaults, " +
        "which come from Location Profiles."));
