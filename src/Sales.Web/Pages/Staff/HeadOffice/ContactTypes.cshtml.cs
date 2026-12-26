using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.HeadOffice;

/// <summary>The Contact Types that Head Office can choose for a contact.</summary>
public sealed class ContactTypesModel(HeadOfficeCustomerClient api) : TypeListPageModel(
    api,
    new TypeList(
        "contact-types", "./ContactTypes", "Contact Types", "Contact Type", "contact", "contacts",
        "A Contact Type says what a person does at their shop, such as \"Owner\" or \"Buyer\". A contact has at most " +
        "one. Open a location to choose it for its contacts."));
