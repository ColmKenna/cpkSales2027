using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Rep;

public sealed class OnlineOrderingModel(CustomerAccessClient api) : CustomerSetupPageModel(api, false);
