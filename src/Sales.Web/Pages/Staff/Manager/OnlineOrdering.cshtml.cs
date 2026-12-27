using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Manager;

public sealed class OnlineOrderingModel(CustomerAccessClient api) : CustomerSetupPageModel(api, true);
