# Duende IdentityServer with Admin Console

[![CI](../../actions/workflows/ci.yml/badge.svg)](../../actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](LICENSE)

A sign-in server for your applications, with a web console to manage it. It runs **Duende IdentityServer 8** and **ASP.NET Core Identity** on .NET 11, stores its data in SQL Server, and starts locally with one command through .NET Aspire.

You get:

- sign-in, registration, password reset, two-factor sign-in and external providers;
- an admin console at `/Admin` for clients, APIs, scopes, users, roles, sessions and audit logs;
- unit, integration and browser tests.

<!-- template:begin -->
**This repository is a template.** Copy it, run one script to give it your project's name, and build on the result. Begin with [Start a new project](#start-a-new-project).

<!-- template:end -->
<!-- samples:begin -->
It also includes sample applications that sign in through the server: a Web API (`Sales.Api`), a Razor Pages web app (`Sales.Web`), and a React app behind a Backend-for-Frontend (`Sales.Spa.Bff`). You can [remove them](#remove-the-sample-applications).
<!-- samples:end -->

> [!IMPORTANT]
> Duende IdentityServer is a commercial product. It is free for development and testing, but production use usually needs a paid license. See [License](#license).

## Contents

- [Prerequisites](#prerequisites)
  <!-- template:begin -->
- [Start a new project](#start-a-new-project)
  <!-- template:end -->
- [Run it locally](#run-it-locally)
- [Make it yours](#make-it-yours)
- [Connect your own application](#connect-your-own-application)
- [Remove the sample applications](#remove-the-sample-applications) <!-- samples:line -->
- [Change the database](#change-the-database)
- [Deploy](#deploy)
- [Test](#test)
- [Settings](#settings)
- [How it is built](#how-it-is-built)
- [Features](#features)
- [License](#license)

---

## Prerequisites

| Tool | Needed for |
|---|---|
| [.NET 11 SDK](https://dotnet.microsoft.com/download), 11.0.100 or later | Everything |
| [Docker](https://www.docker.com/), running | The local SQL Server and mail server, and the integration tests |
| [PowerShell 7](https://learn.microsoft.com/powershell/scripting/install/installing-powershell) (`pwsh`) | The scripts in `scripts/` |
| Node.js 24.24.0 | Front-end and browser tests |

<!-- samples:begin -->
The React sample needs Node.js to run too.

<!-- samples:end -->
The commands below are written for PowerShell and run from the repository root.

Trust the local HTTPS certificate once on each machine:

```pwsh
dotnet dev-certs https --trust
```

---

<!-- template:begin -->
## Start a new project

Do this before you write any code of your own. The examples create a project called `MyCompany.Identity`.

### Step 1: Copy the template

If this repository's GitHub page has a **Use this template** button, use it to create your repository, then clone that one. Otherwise, clone this repository and point it at an empty one of your own:

```pwsh
git clone <this-repository-url> MyCompany.Identity
cd MyCompany.Identity
git remote set-url origin <your-repository-url>
```

<!-- samples:begin -->
### Step 2: Remove the sample applications, if you don't want them

Keep them if you want a working example of an API, a web app or a React app that signs in. Otherwise:

```pwsh
pwsh -File ./scripts/remove-samples.ps1
git add -A
git commit -m "Remove the sample applications"
```

You can also do this later.

<!-- samples:end -->
### Step 3: Rename the projects

See what would change, then apply it:

```pwsh
pwsh -File ./scripts/rename-template.ps1 -NewPrefix "MyCompany.Identity" -Preview
pwsh -File ./scripts/rename-template.ps1 -NewPrefix "MyCompany.Identity"
git add -A
git commit -m "Rename the projects"
```

- The name must be a valid C# namespace: letters, digits, underscores and dots, but no hyphens.
- You can run the script only once on each copy.
- Both scripts stop if you have uncommitted changes, so commit after each one.

The script:

| Changes | To |
|---|---|
| Projects, namespaces, folders, solution file and CI | `MyCompany.Identity`, `MyCompany.Identity.Admin.Services` and so on |
| Name shown on pages and in emails | "MyCompany Identity" |
| User secrets and the local SQL Server data volume | New ones, so projects made from this template don't share secrets or data |
| Sample applications, if you kept them | `MyCompany.Identity.Api`, with client IDs such as `mycompany-identity-web` <!-- samples:line --> |
| This README and the CI workflow | Your project's names. Parts that apply only to the template are removed, including this section |

`AppHost`, `ServiceDefaults` and the database names stay the same. The existing database migrations are kept.

**To run two projects at the same time**, give one of them different ports. Add `-HttpsPort 7301` to move the identity server and everything that refers to it. Change the other ports by hand: the mail server (8025) and any sample applications (7202 to 7204) in `src/AppHost/AppHost.cs`, and the ones in each `Properties/launchSettings.json`, which include the Aspire dashboard.

### Step 4: Check that it works

```pwsh
dotnet build MyCompany.Identity.slnx
dotnet test MyCompany.Identity.slnx
```

Then continue with [Run it locally](#run-it-locally).

---

<!-- template:end -->
## Run it locally

### 1. Set the passwords

Nothing has a built-in password. Choose your own and store them as user secrets, which stay outside the repository:

```pwsh
dotnet user-secrets set "Parameters:sql-password"           "<SQL Server password>"    --project src/AppHost
dotnet user-secrets set "Parameters:seed-sysadmin-password" "<administrator password>" --project src/AppHost
```

Use at least 8 characters with upper-case and lower-case letters, a digit and a symbol. SQL Server and the identity server both reject weaker ones.

<!-- samples:begin -->
The sample applications need three more:

```pwsh
dotnet user-secrets set "Parameters:razor-client-secret"     "<any random text>"      --project src/AppHost
dotnet user-secrets set "Parameters:spa-bff-client-secret"   "<any random text>"      --project src/AppHost
dotnet user-secrets set "Parameters:seed-test-user-password" "<test user's password>" --project src/AppHost
```

To start without the samples, skip these and add `-- --Samples:Enabled=false` to the command in the next step. To make that permanent, set `Samples:Enabled` to `false` in the same user secrets.

<!-- samples:end -->
### 2. Start it

```pwsh
dotnet run --project src/AppHost
```

This starts SQL Server and a mail server in Docker, creates the databases, and starts the identity server. The first run takes longer because it downloads the container images. You don't need to install the Aspire CLI.

The console prints a link to the **Aspire dashboard**, which shows the logs and status of each part.

Press Ctrl+C to stop. SQL Server takes about 15 seconds to shut down. Wait for that before you start again, because an early restart can leave the identity server unable to start.

### 3. Open it

| What | Address |
|---|---|
| Admin console | `https://localhost:7201/Admin` |
| OpenID Connect discovery document | `https://localhost:7201/.well-known/openid-configuration` |
| Sample API | `https://localhost:7202/api/v1/catalog/items` <!-- samples:line --> |
| Sample web app | `https://localhost:7203` <!-- samples:line --> |
| Sample React app | `https://localhost:7204` <!-- samples:line --> |
| Mailbox: every email the server sends arrives here, and none are delivered | `http://localhost:8025` |
| Aspire dashboard | `https://localhost:17256` (use the link from the console, which signs you in) |

### 4. Sign in

| Account | User name | Password |
|---|---|---|
| Administrator | `admin@example.com` | Your `seed-sysadmin-password` |
| Test user, with no special rights | `testuser@example.com` | Your `seed-test-user-password` <!-- samples:line --> |

These accounts are created only in Development, and only if they don't exist yet. Changing a password in user secrets later doesn't change an existing account.

<!-- samples:begin -->
### 5. Try the field sales MVP

Open [Roles](https://localhost:7201/Admin/Roles) as the administrator and create the roles below using their exact names. In **Users**, open a confirmed account, select **Roles** and assign one or more roles. Use a separate browser profile to sign in at [Staff](https://localhost:7203/staff) with that account.

| Role | Starting page |
|---|---|
| Field Salesperson | [Rep home](https://localhost:7203/rep/home) |
| Sales Manager | [Visit planning overview](https://localhost:7203/manager/visits) |
| Head Office User | [Worklist](https://localhost:7203/head-office/worklist) |

For staff with several roles, the first matching row opens and the header links to each permitted area. The existing test user keeps the public catalogue and customer orders unless given a staff role. `SysAdmin` alone grants no staff access.

**ST-001 and ST-002** cover staff sign-in and access. Each staff request checks current role assignments through IdentityServer. The client needs the `api` and `roles` scopes. To verify revocation, remove a role in the admin console and reload the corresponding staff page in the other browser.

**CD-007A** is available under **Worklist → Manage geography**. Add a region, then a county within that region, then a town within that county. Development applies the `AddDirectoryGeography` migration on startup. Other environments need the updated ordering migration bundle.

**CD-007B** is available by opening a town there. **Move to another county** shows what would change before you confirm, such as "23 Locations move to Wexford" and "Primary Rep changes from Colm to Brian". Locations that are assigned more specifically keep their rep, and so does a town that has its own. If the locations, their reps or the county's towns change after the preview, nothing moves and the page shows the new impact. Every move is kept with its time and who made it, so a rep who owned a location through the old county still sees what they recorded there. A town with locations, or one that a rep has ever been assigned to, offers **Archive** instead of **Delete**. An archived town is not offered for new locations. Those that it has stay as they are, and it can be un-archived. Development applies the `AddTownMoves` migration on startup. Other environments need the updated ordering migration bundle.

**CD-001** is available under **Worklist → Manage customers**. Add a customer, which opens its page. Search for a town by the start of its name, choose it, and name the location. A customer's name must be unique, and a location's name must be unique within its customer and town. Development applies the `AddCustomerDirectory` migration on startup.

**CD-003A** is available by opening a location from its customer's page. Add a new contact, or link someone who is already a contact at the same customer. A location's first contact becomes its main contact, and replacing them asks for confirmation. A contact's name must be unique within its customer. Development applies the `AddContacts` migration on startup.

**CD-003B** hides inactive contacts on a location's page. Only active contacts show at first, and **Show inactive (3)** opens the rest. **Mark inactive** is beside every contact, and **Mark active** undoes it. Either applies at every location that the person is linked to, and their links stay. An inactive contact can't be linked to another location or become a main contact. Marking a main contact inactive is **CD-004**. Development applies the `AddContactIsActive` migration, which marks every existing contact active, on startup. Other environments need the updated ordering migration bundle.

**CD-004** marks a main contact inactive. **Mark inactive** beside the main contact first asks for a new main contact at that location, which can be chosen later. Without one, the location shows "Mary Walsh (inactive) — replacement needed", both to Head Office on the location's page and to the rep on the Location Hub. So does any other location where that person is the main contact, and the message after saving names those. The flag goes once someone else is made the main contact, or the person is marked active again. The Gap Lists (**CD-008**) show every flagged location. This story adds no migration.

**CD-005** is **Set location from GPS** on the rep's Location Hub, for a location that is theirs now. The browser asks for permission the first time. The reading is saved at once and shows as "Confirmed on site", with its coordinates, how accurate the device said it was, who took it and when. A reading more than 2 km from the middle of the location's town asks "Are you at Murphy's Pharmacy now?" before it is saved. Set the middle of a town under **Worklist → Manage geography**: open the town and paste its latitude and longitude from a map. While a town has no position, a reading is compared with the location's last one, and the first one is saved without a check. Locations have no address or Eircode to compare with. A reading that can be out by more than 2 km is refused. **Is this position wrong?** goes back to the earlier position, one at a time, or removes the only one. Positions taken back stay in the database. A former owner of a location doesn't see its position. The Gap Lists (**CD-008**) show the locations without a position. Development applies the `AddPositions` migration on startup. Other environments need the updated ordering migration bundle.

**CD-008** is available under **Worklist → Fix gaps**. It lists the locations with an **Inactive Main Contact**, with **No Profile**, with **No Rep** or with an **Unconfirmed Position**, and says how many there are of each. **Fix** opens a form beneath the location, and saving comes back to the same page of the list, without that location. For a main contact, choose someone from the customer or enter a new person. A location without any contacts is not listed. For a profile, choose one or more; the Location Type and Master Location stay as they are. No Rep means that neither the location nor its town, county or region is assigned. Everyone at Head Office sees that list, but only someone who is also a Sales Manager can choose the rep, because only Sales Managers may see reps' names and email addresses. For a position, paste the latitude and longitude from a map. One that is more than 2 km from the middle of the town asks first. The rep then sees "Entered from a map" on the Location Hub, and can still set the position on site. Head Office can't replace a position that is there already. If someone else fixed the gap while the form was open, nothing is replaced. Development applies the `AddEnteredPositions` migration on startup. Other environments need the updated ordering migration bundle.

**CD-006** is available under **Worklist → Manage Location Profiles**. A Location Profile is a kind of shop, such as "Large pharmacy". Add one, then set how often and for how long to visit its Locations, and a Low Stock Threshold for any product. Every default is optional. Visit Frequency is 1 to 52 weeks and Visit Duration is 5 to 480 minutes. A threshold is in the product's unit (**PM-003**), and stops applying if that unit changes until someone sets it again. A Location can have several profiles, and each default resolves on its own to the most demanding one: the most frequent visits, the longest duration and the highest threshold. When Locations have the profile, a change first shows how many are affected, leaving out those where another profile is at least as demanding. If that number changes before you confirm, nothing is saved and the page shows the new one. Names must be unique, whatever their letter case. Profiles can be renamed but not deleted or archived. These are not the profiles that describe products (**PM-004**). Give Locations their profiles with **CD-002**. The Low Stock Hint arrives with **A1-008**, and visit planning in Iteration 7. Development applies the `AddLocationProfiles` migration on startup. Other environments need the updated ordering migration bundle.

**CD-002** is available by opening a location from its customer's page and choosing **Change these**. Choose its Location Type, any number of Location Profiles and its Master Location. All three are optional and are saved together. The location's page then shows the defaults that its profiles settle on and where each one comes from, such as "Every 2 weeks (from Large pharmacy)", with the Low Stock Threshold for each product. A Master Location belongs to the same customer. It can't be a branch of another one, and a location with branches can't have a Master Location, so there is one level of branches. A Master Location's page lists its branches. If someone else changed the location while the form was open, nothing is saved and the form shows what is there now. Add the types first under **Worklist → Manage Location Types**. Their names must be unique, whatever their letter case. Archive or delete them with **CD-009**. Ordering at a Master Location arrives in Iteration 9. Development applies the `AddLocationSetup` migration on startup. Other environments need the updated ordering migration bundle.

**CD-009** is available under **Worklist → Manage Location Types** and **Worklist → Manage Contact Types**. A Contact Type says what a person does, such as "Owner" or "Buyer". Each type shows how many Locations and Prospects, or how many contacts, use it, and contacts who are marked inactive count too. One that nothing uses can be deleted. One in use offers only **Archive**, and can be un-archived later. Both ask for confirmation. A Location, Prospect or contact keeps an archived type that it has, marked "(archived)" where the type is chosen, until someone chooses another, and it can't be chosen anywhere else. A name must be unique in its list among active and archived types, and types can't be renamed. Choose a contact's type on a location's page, while adding the person or with **Set type** beside them. A contact has at most one, and it is the same at every location they are linked to. Reps don't see Contact Types yet. Development applies the `AddContactTypes` migration on startup. Other environments need the updated ordering migration bundle.

**CD-010** is **Temporary closure** on the rep's Location Hub, for a location that is theirs now, and on the location's page for Head Office. Enter the **First day closed** and the **Last day closed**, which count as closed days themselves. The location then shows "Closed until 14 Oct 2026" to both, or "Will be closed from 10 Oct 2026 until 14 Oct 2026" before it begins, and who last changed it. Either of them can change the days, to extend or shorten it, whoever recorded it. **It is open again** ends the closure from today, and **Cancel this closure** removes one that has not begun. Once the last day has passed, in Ireland, the location no longer shows as closed. A location has one closure at a time, which can end up to a year from today and be extended again later. If someone else changed the closure while the page was open, nothing is saved and the page shows what is recorded now. Calls and Orders are not affected. Blocking visits on those days arrives with visit planning in Iteration 7, and closing a location for good is **CD-011**. Head Office doesn't see the names of reps here. Development applies the `AddTemporaryClosures` migration on startup. Other environments need the updated ordering migration bundle.

**CD-011** closes a location for good. On its page, Head Office chooses **Close this location**, which first shows what that affects, such as "1 Draft Order can't be submitted" and "2 Pending Orders continue normally". While it is closed, reps can't record new or follow-up Calls or take new Orders there. A Draft Order can't be changed or submitted, and its rep can delete it or keep it. Submitted Orders carry on: their rep can change or cancel them until the order cut-off, and they are accepted and despatched as usual. Saved Calls can still be corrected. The location stays in the customer's list and in the rep's search, marked "(closed)", with its history. It leaves the Gap Lists (**CD-008**). Its rep sees its position but can't change it (**A1-002B**). Closing a Master Location doesn't close its branches. They keep it as their Master Location, but no other location can choose it. A temporary closure (**CD-010**) stays as it was and can't be changed until the location reopens. **Reopen this location** makes it active again at once. Each time that a location was closed stays in the database. Cancelling open visits when a location closes, and resuming them when it reopens, arrive with visit planning in Iteration 7. Development applies the `AddPermanentClosures` migration on startup. Other environments need the updated ordering migration bundle.

**PM-005A** is available under **Worklist → Browse categories**. Add categories to any depth, open one to see its subcategories and the products directly in it, or search for one by name. "180 products beneath · 12 here" counts the category together with every level below it, then the category alone. A category's name must be unique under its parent. Development applies the `AddCategories` migration on startup.

**PM-005B** renames a category and tidies up after a new subcategory. **Rename this category** is at the bottom of a category's page. The new name shows at once in every breadcrumb, in the category search and in the reps' category filters. Saved Calls and Orders don't show categories, so they stay as they were. When you add a subcategory to a category that has products of its own, the page asks **Recategorise products?** and lists them. Tick the ones that belong in the new subcategory and choose **Move ticked products**, or choose **Leave the rest here**. **PM-007** moves products to any other category, or back. This story has no migration.

**PM-006** moves a category with everything beneath it. Open a category and choose **Choose where to move it** at the bottom of its page, then search for its new parent or choose the top level. The page shows, for example, "4 subcategories and 180 products move", counting every level, and nothing changes until you confirm. A category can't move into itself or into a category beneath it, or to a place where another category has its name. If a subcategory or product was added or taken away while the page was open, nothing moves and the page shows the new numbers. Breadcrumbs, counts and the reps' category filters follow at once. This story has no migration.

**PM-007** moves many products at once. Open a category and choose **Move products** beside **Add product**. Filter the products directly in the category by words in their names and codes, then search for the category they belong in and choose it. Every listed product starts ticked. Untick the ones that should stay and choose **Move ticked products**. Up to 200 products are listed and moved at a time. A product that someone else moved in the meantime stays where they put it, and the message says how many were left out. One added after the list opened isn't moved. Saved Calls and Orders stay as they were. Finding products across categories, by brand or by supplier arrives with **PM-010**. This story has no migration.

**PM-009** archives a category. Open it and choose **Archive category** at the bottom of its page. If it holds subcategories or products, there are two ways on. **Move first** links to the pages that move them (**PM-006** and **PM-007**). **Archive all** archives the category with every subcategory beneath it and moves all their products to one active category outside it. Choose that category and type the archived one's name to confirm. The products stay on sale. If anything was added or taken away while the page was open, nothing is archived and the page shows the new numbers. An empty category needs only a confirmation. An archived category takes no products or subcategories, isn't offered as a destination, and keeps its name taken. It is listed under **Archived** on the page of the category above it, and the category search marks it "(archived)". **Un-archive** makes one category active again, starting from the top of an archived branch. It doesn't bring products back. Development applies the `AddCategoryArchiving` migration on startup. Other environments need the updated ordering migration bundle.

**PM-001** is available by opening a category and choosing **Add product**. Enter a code, a name and a base price. The code must be unique across all categories. The product is in the catalogue at once, including the public catalogue at `/`, which anyone can read without signing in, until it is put in a restriction group. The product is sold as Each unless you choose another unit (**PM-003**). To sell it in a Range, open the product and add it to an active Range or to a new one (**RL-003**).

**RL-004** is **Remove** beside a product on a Range's page, and beside a Range on a product's page. A product that is also in another active Range is removed at once and stays on sale. If it is the product's last active Range, the page warns that the product becomes **Unavailable** and asks to confirm. A product that was never in a Range is on sale without one, so only a product that has left its Ranges is Unavailable. Reps and customers can't order an Unavailable product, and the public catalogue leaves it out. Reps can still count it in a Stock Check. The Order Pad shows it only when the rep searches by name or code, and says why it can't be added. An Order that already has it, Draft or Pending, keeps it until the order cut-off, which takes it off unless it is back on sale by then (**HO-008B**). Until then the rep can lower the quantity or remove the product, but not order more. On a Call that isn't saved yet, the product must come off the Draft Order first. Adding the product to any active Range puts it back on sale. **Find products** lists Unavailable products when its box for them is ticked. Ordering Replacements is **A1-010**. Development applies the `TrackProductsThatLeftARange` migration on startup. Other environments need the updated ordering migration bundle.

**RL-005** is **Archive this Range** on a Range's page. It first shows how many products become Unavailable, how many stay on sale because another active Range has them, and how many open Orders (Draft or Pending) have a product that becomes Unavailable. Those Orders still go through, without the products that are Unavailable at the cut-off (**HO-008B**). The products that become Unavailable are listed with the most widely stocked first, then by Orders Accepted in the last 30 days. A Location stocks a product if there was some at the latest count of it there, on a visit or on a follow-up to one. **Archive Range** applies at once. If products were added or removed while the page was open, nothing is archived and the page shows the new numbers. An archived Range can still be opened and copied, but not changed, and its name can be used again. Replacements can be linked from the same list (**RL-010**). Archived Ranges are listed under **Archived** on the **Ranges** page (**RL-011**).

**RL-006** is **Un-archive this Range** on an archived Range's page. It applies at once: reps can choose the Range on the Order Pad again, and its products that were Unavailable can be ordered again. If another active Range has taken the name since, nothing changes, and the page suggests copying the Range under another name instead. Products that were retired directly (**RL-009**) stay Unavailable.

**RL-007** is **Availability** on a product's page. Mark a product as **Discontinuing** when it is coming to an end, or back as **Active**. It applies at once. Reps and customers can still order the product, and see "Being discontinued" beside it: on the Order Pad, under Low, when reviewing an Order, on a Call, in the public catalogue and where customers choose what to order. Submitted Orders and saved Calls don't show it. A Discontinuing product stays in its Ranges. If it leaves its last active Range it is Unavailable like any other, and is Discontinuing again when it comes back on sale. The message also names what replaces the product (**RL-010**). A rep can give it free of charge (**PR-009**). Development applies the `MarkProductsDiscontinuing` migration on startup. Other environments need the updated ordering migration bundle.

**RL-008** is **Run-out** in the same list, for a product that won't be restocked. Enter the **Run-out Quantity**, which is what is left to sell in the product's unit. Reps and customers then see "Limited stock, no restock — not guaranteed until confirmed by head office. About 340 left" wherever they see "Being discontinued" for **RL-007**. What remains is worked out on each page load: the quantity, less what has been ordered since on Pending and Accepted Orders and by customers in the public catalogue. Orders submitted before Run-out began don't count, but what a rep adds to one afterwards does. A Draft doesn't count until it is submitted. At zero the product is **Unavailable**, and it comes back on sale if an Order is cancelled or lowered. An Order can ask for more than is left, and two Orders can be submitted at once. Both go through, and the product's page says by how much it is oversold. Deciding who goes short arrives with stock allocation. Saving another quantity during Run-out corrects the one that it began with. To start counting afresh, mark the product as Active first. The product's unit can't change during Run-out. Development applies the `SellOffRunOutStock` migration on startup. Other environments need the updated ordering migration bundle.

**RL-008b** is **Temporarily Unavailable** in the same list, for a product that is out of stock and coming back. **Expected Back** is optional. Reps and customers see "Back in stock around 25 October", or "Temporarily out of stock" without a day. Nobody can put the product on a new Order, but reps can still count it in a Stock Check. Unlike an Unavailable product, it stays in the public catalogue, on the Order Pad and in **Find products**, and it can't be chosen where customers place an order. It keeps its Ranges and its price. An Order that already has it, Draft or Pending, goes through with it, and the cut-off leaves it on (**HO-008B**). The rep can lower its quantity but not order more. The day must be after today and less than a year away. Nothing changes by itself when it comes: save a new day, or mark the product as Active once it is back. When the day has passed, reps and customers see "Temporarily out of stock" and the product's page says that it is overdue. Marking a product in Run-out as Temporarily Unavailable ends its Run-out. If the product leaves its last active Range it is Unavailable, like any other. Development applies the `MarkProductsTemporarilyUnavailable` migration on startup. Other environments need the updated ordering migration bundle.

**RL-009** is **Retire this product** under **Availability** on a product's page. It first shows how many Locations stock the product, how many Orders with it were Accepted in the last 30 days, and how many open Orders (Draft or Pending) have it, counted as they are for **RL-005**. Those lose it at the cut-off (**HO-008B**). **Retire product** applies at once, whatever Ranges the product is in: it is **Unavailable** as described for **RL-004**, and reps see "retired" as the reason. It stays listed in its Ranges, but un-archiving one or adding the product to another doesn't put it back on sale. Archiving a Range counts its retired products separately. Retiring a product ends its Run-out. To undo a mistake, choose what to mark the product as on its page and choose **Bring back**. Someone who had the page open since before the product was retired can't bring it back by accident. Replacements can be linked from the page that retires a product (**RL-010**). There is no new migration.

**RL-010** is **Replacements** on a product's page. **Link a Replacement** finds the product that replaces this one, and **Link a product that it replaces** starts from the new product instead. One link shows on both products, and **Remove** on either takes it away. A product can have several Replacements and can replace several others. It can't replace itself, and two products can't replace each other. The pages that archive a Range (**RL-005**) and retire a product (**RL-009**) link Replacements too, without leaving the page. Links apply at once, even if the reader then keeps the Range or the product. Reps and customers see what replaces a product only once it is no longer Active: "Being discontinued — replaced by SPF30 v2 200ml", or "Replaced by SPF30 v2 200ml" at the end of the Run-out message. They don't see Replacements that are Unavailable, or restricted ones that they have no permission for. Reps also see them for products that can't be ordered (**A1-009**), and ordering them from there is **A1-010**. Development applies the `LinkProductReplacements` migration on startup. Other environments need the updated ordering migration bundle.

**RL-011** is **Ranges**, opened with **Manage Ranges** on the Worklist. It lists the Active Ranges first, and **Archived** switches to the archived ones, which open to be un-archived (**RL-006**) or copied. Each Range shows how many products it has, how many can be ordered now, and how many can't. A product counts as available if it can be ordered through any active Range, so an archived Range can have available products. Temporarily Unavailable products count as unavailable, because nobody can order them now. There is no new migration.

**PM-002A** is available by opening a category and choosing a product's code. Enter the new base price and choose **Change price**. New orders use it at once, and orders already placed keep the price they had. The page lists every price the product has had. If someone else changed the price while the page was open, nothing is saved and the page shows their price. The start date reads "Not recorded" for sample products and for the first price of any product added before the `AddBasePrices` migration. Development applies that migration on startup. Other environments need the updated ordering migration bundle.

**PM-002B** schedules a price from the same form. Enter the new base price, choose the day under **Starts on**, and choose **Change price**. The day must be after today. The API changes the price when that day begins in Ireland, and until then every Order uses the current one. If the API was stopped at midnight, it changes the price when it starts. Scheduled prices are listed under the form, where each can be cancelled until it starts, and then they move to the price history. Two prices can't start on the same day: cancel the first one to replace it. Leaving **Starts on** empty changes the price at once, as often as needed, and the scheduled prices still start on their day. A Draft Order has no fixed prices, so it is submitted at the price of the day it is submitted. The page shows and enters prices per unit, such as "€4.80 per kg", for a product that is sold by measure (**PM-003**). Development applies the `AddScheduledPrices` migration on startup. Other environments need the updated ordering migration bundle.

**PM-003** is **Unit and quantity steps** on a product's page, and the same fields under **Add product**. Choose Each, Kilogram, Litre or Metre. For a measure, enter the minimum and the step, with up to 3 decimal places. With a minimum of 1 kg and a step of 0.5 kg, reps and customers can order 1, 1.5, 2 and so on, and anything else is refused with the nearest quantities that fit. A change applies at once. Submitted Orders keep the unit and quantities they had. A Draft Order whose quantity no longer fits says so, and the rep enters it again before submitting. A quantity from a page that still showed the old unit is refused. A new unit does not convert the base price: the same amount becomes the price for one of the new unit, for scheduled prices too. The price history shows the unit of each price. Stock counts and despatches are in the product's unit but don't have to follow the step, and a line's cost is rounded to whole cents. "Usually about N here" compares only Orders in the same unit. Development applies the `AddProductMeasures` migration on startup. Other environments need the updated ordering migration bundle.

**PM-008A** is available under **Worklist → Manage restriction groups**. Add a group such as "Pharmacy-only medicines", then open a product and choose its group. A group that no product or rep's permission uses can be deleted. A group in use can only be archived, which keeps its products but takes no new ones, and it can be un-archived later. Both ask for confirmation. A group's name must be unique among active and archived groups. A product in a group is hidden as **A1-017** describes. Development applies the `AddRestrictionGroups` migration on startup. Other environments need the updated ordering migration bundle. Brands, suppliers, profiles and attributes (**PM-004**) follow the same rules (**PM-008B**).

**PM-008B** is on the same page as adding, under **Worklist → Manage brands and other lists**. Each brand, supplier, profile and attribute shows how many products use it. A brand counts products that have it as an alternative too. One that no product uses can be deleted. One in use can only be archived, and it can be un-archived later. Deleting and archiving ask for confirmation. Products keep an archived entry that they have, marked "(archived)" on their page, until someone chooses another. It can't be chosen for other products. Development applies the `AddProductListArchiving` migration on startup. Other environments need the updated ordering migration bundle.

**PM-004** is **Brands, supplier, profile and attributes** on a product's page. A product can have a primary brand, any number of alternative brands, a supplier, a profile and any number of attributes, and all of them are optional. An alternative brand needs a primary brand, and can't be the same one. Saving replaces all of them at once. Add the entries to choose from under **Worklist → Manage brands and other lists**. A name must be unique in its list, whatever its letter case, among active and archived entries. Entries can't be renamed. **PM-008B** archives and deletes them. Choosing the restriction group is **PM-008A**, and hiding the product from reps at once is **A1-017**. Nothing here is shown to reps or customers yet. Finding products by brand and supplier arrives with **PM-010**. Development applies the `AddProductClassification` migration on startup. Other environments need the updated ordering migration bundle.

**PR-001** is available under **Worklist → Manage Price Tiers**. A tier is one of two kinds, chosen when it is created. A percentage tier takes a % off every product's Base Price, such as 10%. A price-list tier has fixed prices for the products on it, and leaves every other product at its Base Price. **Set prices for products** finds products as **Find products** does, shows what each costs in the tier now, and saves up to 50 at once. On a percentage tier, a product can have a fixed price or a different % off, which replaces the default instead of adding to it, and 0 means no discount. Prices with a % off follow the Base Price when it changes, and are rounded to whole cents. A fixed price stays, and stops applying if the product's unit changes (**PM-003**) until someone sets it again. A fixed price that is not below the Base Price can be saved, and the page says that it saves the Customer nothing. If someone else changed one of the prices while the page was open, nothing is saved and the page shows the prices as they are now. Names must be unique, whatever their letter case. Tiers can be renamed but not deleted or archived. Assigning them to Customers is **PR-003**. Development applies the `AddPriceTiers` migration on startup. Other environments need the updated ordering migration bundle.

**PR-002** flags a fixed price as **Drifted** when the product's Base Price is no longer what it was when the fixed price was set, whether it was changed at once or on a scheduled date (**PM-002B**). The tier's page, and the page that sets its prices, say what the Base Price changed from and to, and what the fixed price is worth now, such as 25% off the current Base Price. The list of tiers counts the drifted prices in each. The flag goes when the product gets another fixed price or a % off, when its price is removed from the tier, or when the Base Price returns to what it was. A % off never drifts, and neither does a fixed price that is not in use because the product's unit changed. A fixed price set before this was added counts from the Base Price on the day that the migration ran. Development applies the `AddBasePriceWhenSet` migration on startup. Other environments need the updated ordering migration bundle.

**PR-003** is **Choose Price Tiers** on a Customer's page. A Customer can have several tiers, which count for all its Locations at once, including those added later. Each product costs the Customer the lowest of its Base Price and the price in each tier. Every tier starts from the Base Price, so discounts are never added together, and a tier that asks more than the Base Price has no effect. After saving, the page shows a sample: up to three products that each tier has its own price for, and others to make at least ten where there are that many, with the price in each tier, what the Customer pays and which tier gives it. If someone else changed the Customer's tiers while the page was open, nothing is saved. Reps see the price on the Order Pad, in the quantity popover, on Replacements, when reviewing an Order and on a Call. A Draft follows the prices as they change, and submitting fixes them. A submitted Order keeps its prices, and a product added to it afterwards gets the price on that day. Orders in the public catalogue are not linked to a Customer, so they stay at the Base Price. Which tier gives a price, and what the others ask, is **PR-005**, and quantity breaks are **PR-004**. Development applies the `AddCustomerPriceTiers` migration on startup. Other environments need the updated ordering migration bundle.

**PR-004** is **Quantity breaks** on a product's page. Enter a quantity and a price without tax, such as 10 at €2.00 and 30 at €1.75, and choose **Add break**. A line with at least that quantity has that price for all of it. A break for a product sold by measure can start at a quantity such as 2.5 kg. It must start above the least that can be ordered, and doesn't have to follow the step. A line costs the lowest of the Base Price, the Customer's Price Tiers and the breaks that its quantity reaches. Tiers take nothing off a break. A break is saved with a warning that it may never apply when the Base Price, a break from a smaller quantity or a Price Tier is not more expensive. The list on the page keeps the warning up to date. A product has one break for each quantity: remove it first to change its price. A break stops applying while the product is sold by another unit (**PM-003**). Changes count at once. Reps see the breaks that help their Customer in the quantity popover, and a line that has one says so. A Draft follows the breaks and its quantities, and submitting fixes the prices. A product on a submitted Order keeps its price when its quantity changes, and one added afterwards gets the price for its quantity that the rep was shown. Orders in the public catalogue stay at the Base Price. The full list of prices is **PR-005**, and the prompt for the next break is **PR-006**. Development applies the `AddQuantityBreaks` migration on startup. Other environments need the updated ordering migration bundle.

**PR-005** explains the price of a line to the rep. A line on a Draft, when reviewing it and on a Call, shows its price for the quantity on it, what gives that price, and the next lowest one that applies, such as "12 at €2.00 each — quantity break 10+ (better than your tier price €2.16)". Choosing the price opens every price that it was chosen from: the Base Price, each of the Customer's Price Tiers by name, and every quantity break. The lowest is marked "Best price", and a break that the quantity doesn't reach says how much it needs. When two are the same, the Base Price comes first, then the tiers, then the breaks. Products on the Order Pad and Replacements show the same for the least that can be ordered. The quantity popover shows its price in the same words (**A1-007C**). A submitted Order shows its fixed price without a breakdown, because the prices around it may have changed since. Offers (**PO-001** to **PO-004**) depend on the whole Order, so they are listed above it instead. This story has no migration.

**PR-006** prompts the rep when a line is close to its next quantity break, such as "2 more for €2.00 each — save €4.00 on 10" for 8 on the line. The prompt in the quantity popover follows what the rep types, on the Order Pad, the Low tab and a Call. Once the product is on the Draft, its line shows the prompt too. A break is within reach from half its quantity, so a break at 10 prompts from 5, and only the next break is named. The saving is what the larger quantity costs less than it would at the line's price now. A product sold by measure (**PM-003**) prompts in its unit, for the first quantity in its steps that reaches the break. There is no prompt when the Customer already pays no more than the break, when less of a Run-out product is left than the break needs, or when the product can't be ordered. A product on a submitted Order has none either, because a new quantity doesn't change its price. Without JavaScript, the popover has the prompt for the quantity that it opened with. This story has no migration.

**PR-007** is **Price Override** beside a product under **Review order**. The rep enters a lower price for one and a reason, and it applies at once, without approval. The popover first shows the price without it and the lowest price that the rep's discount allowance reaches. A price that isn't lower than the first, or is below the second, is refused with the reason. A Sales Manager sets each rep's allowance under **Overview → Manage rep allowances**, as a % off the best price that the line has: Base Price, Price Tier or quantity break. It starts at 0, and a rep with 0 can't lower prices. The lowest price is rounded up to a whole cent. The rep who took the Order can change or remove the override while it is a Draft or Pending. On a Pending Order it counts from the price that was fixed when the Order was submitted. An override stays when the quantity changes, but a lower price, such as from a quantity break, wins over it. If the price or the allowance changes so that a Draft's override is below the lowest price, the Order can't be submitted until the rep changes or removes it. A Pending Order keeps what it has. Changing the product's unit and entering a new quantity removes the override. The Order's saved page (**A1-013A**) shows the lowered price, and says that it is an override with **A1-013C**. An offer that uses the product (**PO-001** to **PO-003**) can't be combined with an override, but a Spend Threshold (**PO-004**) can. Development applies the `AddPriceOverrides` migration, which adds one column to `Reps` and three to `LocationOrderLines`, on startup. Other environments need the updated ordering migration bundle.

**PR-009** is **Give free** beside a product that is **Discontinuing**, on the Order Pad, under Low and under **Review order**. The rep enters how much, and it goes on the Order at once at €0.00, without approval, beside the line that the Customer pays for if there is one. An Order can also start with a free product. The popover shows how much the rep has left this month. A Sales Manager sets each rep's **Free each month** under **Overview → Manage rep allowances**. It is a whole number that starts at 0, over all the rep's Orders and products, and one piece, kilogram, litre or metre counts as 1. Months are calendar months in Ireland. What is free on a Draft counts from the moment it is added. Lowering or removing it, deleting the Draft, cancelling the Order, or losing the product at the order cut-off (**HO-008B**) gives the quantity back at once. Giving more on a line from an earlier month takes the whole line out of this month's allowance. The rep who took the Order can change it while it is a Draft or Pending. If the product stops being Discontinuing, or the allowance becomes smaller, what is on an Order already stays, and can only be lowered or removed. A free quantity follows the product's minimum and step (**PM-003**), and doesn't count towards a quantity break or towards "Usually about N here". The free line isn't offered while recording a Call: continue the Draft once the Call is saved. The warehouse's despatches are recorded for the product as a whole, and count for the paid line first. A saved Order (**A1-013A**) lists the free line at €0.00, and says that it is free of charge with **A1-013C**. Development applies the `GiveProductsFree` migration, which adds columns to `Reps`, `LocationOrderLines` and `NotSuppliedLines` and changes the primary keys of the last two, on startup. Other environments need the updated ordering migration bundle.

**PO-001** is available under **Worklist → Manage promotions**. Head Office chooses what the Customer must buy, which is one product or any products from an active Range, and what they get, which can be the same product. Then it enters a name, both quantities, whether the reward is free or has a lower price, and optionally the most times that one Order can earn it. A Range counts everything on the Order from it together, except products sold by measure (**PM-003**). The reward's quantity must fit its minimum and step, and its price must be below its Base Price. Who it is for and on which days are chosen with it (**PO-005**). Its terms can't be changed, and its name can be used again once it has ended. A rep sees "Offers on this Order" on a Draft as soon as the Order earns one. A free reward goes on the Order by itself at €0.00, beside any of the same product that the Customer pays for. A reward with a lower price counts for as much of it as the rep puts on the Order, and the page says how much more they can add. What it saves is taken off the total. Offers are never added together: what is bought counts towards one offer only, and the offer that saves the most goes first. An offer can't be combined with a Price Override (**PR-007**) either. On a Draft, the override has no effect on a line while an offer uses it, and is dropped when the Order is submitted. On a Pending Order, a line with an agreed override doesn't count towards offers. Submitting fixes the offers with the prices. A change to a Pending Order works its offers out again, and it keeps an offer that has ended since. A reward that the rep can't order, or may not see (**A1-017**), is not offered. At the order cut-off (**HO-008B**), a free reward stays when what earned it can't be supplied, unless rewards are all that is left. Saved Orders list their offers for the rep and for Head Office. While recording a Call the offers are not shown yet: they appear when the Draft is opened. Other kinds of promotion are **PO-002**, **PO-003** and **PO-004**, overlap warnings **PO-006**, offers within reach **PO-007**, and the full list **PO-008**. The public catalogue has no promotions. Development applies the `AddPromotions` migration, which also changes the primary keys of `LocationOrderLines` and `NotSuppliedLines`, on startup. Other environments need the updated ordering migration bundle.

**PO-002** is **Create a Bundle** under **Worklist → Manage promotions**. Head Office chooses 2 to 10 different products, and then enters a name, how much of each is in one set, and the price of one set without tax, such as 1 SPF30, 1 Aftersun and 1 Lip Balm for €18.00. The quantities must fit each product's minimum and step (**PM-003**), and the price must be below what the products cost separately at their Base Prices. It is live and ends like any promotion (**PO-001**). An Order that has the whole set gets the price by itself, once for every full set. The lines keep their own prices, and the saving against them is taken off the total. There is no saving when the Customer already pays no more for the set, such as with a Price Tier. The rules for combining offers with each other and with a Price Override, and for a Pending Order, are those of **PO-001**. When the order cut-off (**HO-008B**) takes some of a Bundle off, the rest keeps its share of the saving, and the saved Order says so. A rep isn't told yet that a Bundle is nearly complete, which is **PO-007**. Development applies the `AddBundlePromotions` migration on startup. Other environments need the updated ordering migration bundle.

**PO-003** is **Create a Mix and Match** under **Worklist → Manage promotions**. Head Office chooses what the Customer can choose from: an active Range, a category with everything beneath it, or a list of 2 to 20 products. Then it enters a name, how many to buy (2 to 999) and the price of that many without tax, such as any 3 from Suncare for €25.00. The price must be below what that many of the dearest product cost at its Base Price. What is in a Range or category can change while the offer runs. Only products sold as Each count (**PM-003**), and several of one product count too. It is live and ends like any promotion (**PO-001**). An Order gets the price by itself, starting with the highest prices on it: with items at €12, €11, €10 and €6, the first three cost €25.00 and the last keeps its price. It gets the price again for the next three, as long as that saves something. The lines keep their own prices, and the saving is taken off the total. The rules for combining offers with each other and with a Price Override, and for a Pending Order, are those of **PO-001**. A Pending Order also keeps counting what it has matched already when that leaves the Range or category. A rep doesn't see the names of listed products that they may not see (**A1-017**). When the order cut-off (**HO-008B**) takes some of the matched products off, the rest keep their share of the saving. A rep isn't told yet that they are nearly there, which is **PO-007**. Development applies the `AddMixAndMatchPromotions` migration on startup. Other environments need the updated ordering migration bundle.

**PO-004** is **Create a Spend Threshold** under **Worklist → Manage promotions**. Head Office enters a name, what the Order must come to and the amount that comes off it, both without tax, such as spend €500.00, get €25.00 off. The amount must be less than the Order must come to. It is live and ends like any promotion (**PO-001**). An Order that reaches the threshold gets the amount off its total by itself, once, and every line keeps its own price. What counts is the best price of each product after what the other offers take off, but before any Price Override (**PR-007**). So an Order at €510.00 still gets the €25.00 when the rep lowers it to €490.00. A Spend Threshold comes on top of the Order's other offers, and doesn't stop the rep from lowering a price. When an Order reaches several, it gets the one that takes the most off. The total never goes below zero. A Pending Order is worked out again after each change, and keeps a promotion that has ended for as long as it reaches it. When the order cut-off (**HO-008B**) takes products off and what is left no longer reaches the threshold, the Order keeps a share of the amount for what is left, and the saved Order says so. A rep isn't told yet how much more to add, which is **PO-007**. Development applies the `AddSpendThresholdPromotions` migration on startup. Other environments need the updated ordering migration bundle.

**PO-005** is on the form of every promotion under **Worklist → Manage promotions**. Head Office chooses who it is for: every Customer, the Customers with any of the chosen Price Tiers (**PR-003**), or up to 100 Customers that it finds by name. A Price Tier is followed as it changes, so a Customer that gets it later gets the promotion too. All of a Customer's Locations are included. Head Office can also set the first and the last day, such as 1 Oct to 31 Oct. Both count as whole days in Ireland. Without a first day it starts at once, and without a last day it runs until Head Office ends it. The first day can be up to a year from today, and the last day up to two. Nothing has to run for a promotion to start or stop: each time that a Draft is read or submitted, it follows the promotions that count at that moment for its Customer. The list shows each one with its audience and days (**PO-008**). **End early** stops a live one at once for new and Draft Orders, and **Cancel** stops a scheduled one from starting. Neither can be undone. Submitted Orders keep what they have, also when the period is over or the Customer loses the Price Tier. The offer, its audience and its days can't be changed after creating it: cancel it and create another. A name can be used again once the promotion has ended or its last day has passed, but not while one with that name is live or scheduled. Development applies the `AddPromotionReach` migration on startup, which gives existing promotions the day of their creation as their first day. Other environments need the updated ordering migration bundle.

**PO-006** warns before a promotion is created that another one beats. When Head Office chooses **Create** on any of the four forms, the new promotion is compared with every live and scheduled one that shares a day and a Customer with it. Two Price Tiers share a Customer when somebody has both. If another promotion wins, nothing is saved yet: the page names it, with an Order that shows it and what both save, such as "On an Order for 10 SPF30, “Summer” saves €24.00 and this promotion saves €16.00". Head Office can then change the new promotion, or choose **Create it anyway**. The comparison uses the rules that Orders use (**PO-001**), on the smallest Order that earns the new promotion: the whole set of a Bundle, or enough of one product by itself. For a Range, a category or a list it tries each product, and says for how many the other promotion wins. When both save the same, the older one wins. It uses Base Prices, so a Price Tier, a quantity break or a larger Order can turn out differently, and the page says so. A Spend Threshold is compared only with other Spend Thresholds, because it comes on top of the other offers. A promotion on an archived Range, or whose reward can't be ordered now, beats nothing. There is no warning when the new promotion wins against an older one. This story has no migration.

**PO-008** is the list under **Worklist → Manage promotions**. It opens with the live promotions, and **Scheduled** and **Ended** show the others. Each promotion shows its kind, how many products it is on, what it offers, its audience and its days. The number of products includes the reward and leaves out what doesn't count towards the promotion, such as products of a Range that are sold by measure. A Spend Threshold is on the whole Order instead. A live or scheduled promotion is flagged **Cannot apply** when no new Order can earn it with what can be ordered today, and the list says why. That is when the product to buy, the reward or one of a Bundle's products is Unavailable or Temporarily Unavailable, or is sold by another unit than when the promotion was created. It is also when the Range is archived, or when none of the products to choose from in a Range, a category or a list can be ordered. The names lead to the products. The flag goes away by itself once the cause does, and Submitted Orders keep what they have. A Run-out product counts as available while any of it is left, and the flag doesn't look at what a single rep may see (**A1-017**). Ended promotions are listed with the last to end first, 50 on a page, and say when Head Office ended or cancelled them early. This story has no migration.

**CV-009** is available to a Sales Manager under **Visit planning overview → Manage rep permissions**. Open a rep and grant or remove permission for a restriction group. Removing asks for confirmation. Archiving a group makes its permissions inactive, and they stay inactive after it is un-archived until a manager grants them again. The reps are the confirmed, unsuspended users with the `Field Salesperson` role. The warning says how many lines on the rep's Draft Orders will be flagged. Permissions decide which products a rep can see (**A1-017**). Development applies the `AddRestrictionPermissions` migration on startup. Other environments need the updated ordering migration bundle.

**CV-001A** is available to a Sales Manager under **Overview → Manage territories**. Give at least one account the Field Salesperson role first. Open a region, county or town to see who owns what is in it, choose **Assign**, pick a rep and preview the impact, such as "23 Locations move from Colm to Aoife". Nothing changes until you confirm. The most specific assignment decides who owns a location: its own, then its town's, its county's and its region's. If the locations or their owners change after the preview, nothing is saved and the page shows the new impact. Every assignment is kept with its start, its end and the manager who made it. Development applies the `AddTerritoryAssignments` migration on startup. Other environments need the updated ordering migration bundle and the [`RoleDirectories`](#other-settings) setting, with `Field Salesperson` readable by `Sales Manager`. The AppHost sets it locally. A rep sees the change on their next request (**A1-002A**). An assignment can be replaced, and only reversing a batch (**CV-005**) removes one. **CV-001B** transfers areas between reps.

**CV-001B** is **Transfer areas from one rep to another** under **Overview → Manage territories**. Choose who the areas come from and who gets them, tick what goes, preview the impact and confirm. Ticking a Region, a County or a Town takes everything that the first rep owns in it, including Towns and Locations assigned to them one by one, and leaves what other reps own there. Open a County to tick only some of its Towns: the County itself then stays with the first rep, even when every Town goes. A Region goes by itself with the last County that the rep holds in it, and the preview says so. When a manager assigns an area that another rep already holds, wholly or in part, the page also offers to transfer it. The areas of someone who is no longer a rep can still be transferred to a current one. If the Locations or their owners change after the preview, nothing is transferred and the page shows the new impact. A transfer ends the previous assignments and adds new ones to the history, as assigning does. Open visits go with the areas (**CV-003**). This story has no migration.

**CV-002** is the **Location Coverage** page. Open **Overview → Manage territories**, go down to a Town and choose one of its Locations. The page shows the effective owner and where that comes from, such as "Aoife (via Rathdrum)". **Assignment history** lists every assignment of the Location itself, its Town, its County and its Region, latest first, and says for each whether its rep owns the Location now, did before, or never did because a more specific assignment won. When Head Office has moved the Town to another County (**CD-007B**), the history covers each County only for the time the Town was in it, and the moves are listed below. Times are Irish. **Specialists** lists the reps attached to it besides the owner (**CV-006**). This story has no migration.

**CV-003** decides what happens to open visits when Locations change rep. The preview of **Reassign Locations** (**CV-004**) asks whether to move them all, leave them all or choose for each. A visit that moves is marked "Inherited from Colm" for the new rep, who chooses a new day. A visit that is left keeps its day and stays on the first rep's Home as "Handover — finish visit". That rep can work at the Location until they have made the visit, and then until its due date or the end of that day, whichever is later. A Call by either rep completes it. Visits can't be left with someone who is no longer a rep. The other ways that a Location changes rep don't ask: assigning or transferring an area, reversing a batch and moving a Town. There, open visits move with the Location, and visits that were left with a rep before stay with that rep. Development applies the `AddVisitHandovers` migration on startup. Other environments need the updated ordering migration bundle.

**CV-004** is **Reassign Locations as a named batch** under **Overview → Manage territories**. Choose whose Locations, filter them by words, area, Location Profile or Location Type, untick any that should stay, choose who gets them and name the batch, such as "Paternity cover". Nothing changes until you confirm the preview. Each Location is then assigned to the other rep directly, so it stays with them when its Town or County is assigned to someone else, and the areas around it do not change. If the first rep no longer owns all of the Locations, nothing is saved and the page says how many are affected. A batch can have up to 1,000 Locations, and two batches can have the same name. **Batches** lists them, latest first, each with the Locations that it reassigned, and a Location's **Assignment history** names the batch. The preview also asks what happens to open visits (**CV-003**). Development applies the `AddAssignmentBatches` migration on startup. Other environments need the updated ordering migration bundle.

**CV-005** is **Reverse** on a batch's page. It lists the batch's Locations, and says for each who would get it. Those unchanged since the batch start ticked. Those reassigned since start unticked and show who has them now, and can still be ticked. A returned Location is assigned as it was before the batch: directly to the first rep if it was, and otherwise through its Town, County or Region again. If that area belongs to someone else by now, the Location would go to them, so it starts unticked and says so. A Location that would go to someone who is no longer a rep, or that would keep its owner, is not offered. If a ticked Location changes before you confirm, nothing is saved and the page shows the list again. A batch can be reversed in parts, and its page lists when and how many Locations were returned. Earlier assignments stay in the history. Development applies the `AddBatchReversals` migration on startup. Other environments need the updated ordering migration bundle.

**CV-006** is **Attach Specialists to Locations** under **Overview → Manage territories**. A Specialist covers Locations beside their Primary Rep, who stays the owner. Choose a rep and a scope: a brand, a customer, a Region, County or Town, and Location Profiles. A Location must match everything in the scope, and **Or, add another scope** covers those that match another one too, up to 10. The preview says how many Locations match and how many products the brands add, and nothing changes until you confirm. A brand doesn't limit the Locations: "Brand: SunCo" on its own matches all of them. From the next request the rep finds the Locations under **Find a Location** and can do there what the Primary Rep can: see everyone's Calls and submitted Orders, record Calls, take Orders, set the position and record a temporary closure. The Location Hub says "You are a Specialist here for SunCo" and names the Primary Rep. The Order Pad there gets **Your Specialist brands**, which lists the products that have the brand as their primary or an alternative one. A scope without a brand adds no products. Restricted products stay hidden from a Specialist without permission, and so does a brand that has nothing else. Scopes follow the Locations: one that gets another Location Profile, or whose Town moves to another County, gains or loses its Specialists at once. **Location Coverage** lists a Location's Specialists. An assignment can't be changed, only ended: open it and choose **End this**. The rep then sees only what they recorded there, and their Draft Orders there can only be deleted. A brand or Town that a scope names can be archived but not deleted. Development applies the `AddSpecialistAssignments` migration on startup. Other environments need the updated ordering migration bundle.

**CV-007** is **Find Locations without a rep** under **Overview**, and also under **Manage territories**. It lists the open Locations that nobody owns, grouped by Town. **Choose your area** says which Regions and Counties you look after, and the list then starts with those. Each Sales Manager chooses their own area and several can look after the same place. **Everywhere** still lists the rest, so a Location outside everyone's area is not missed, and an area doesn't limit where a manager can assign reps. Until you choose one, every unassigned Location is listed. **Assign** beside a Location, or **Assign whole Town**, opens a form beneath it to choose the rep, and saving comes back to the same place in the list. A whole Town also gives the rep the Locations added to it later, and those closed for good (**CD-011**), which are counted but not listed. Locations with a rep of their own keep that rep. If the Locations or their reps change while the form is open, nothing is assigned and the page shows the new number. A Location that only has a Specialist (**CV-006**) is still unassigned. Development applies the `AddManagedAreas` migration on startup. Other environments need the updated ordering migration bundle.

**CV-008** is **See what a rep covers, and what they gained and lost** under **Overview → Manage territories**. Open a rep to see their coverage summary. **Territories** lists each Region, County and Town that is assigned to them, with how many Locations are in it and how many of those are carved out, such as "140 Locations, 23 carved out", and who owns the carved-out ones. A Location is carved out when another rep owns it because of a more specific assignment. Locations that are assigned to the rep one by one are listed below, up to 50. **Specialist scopes** lists what they are a Specialist for now and were before (**CV-006**). **Gained and lost** lists every change of owner that the rep was part of, latest first: how many Locations, from or to whom, and because of what. That is an assignment, a batch (**CV-004**), its reversal (**CV-005**) or a Town that Head Office moved to another County (**CD-007B**). An assignment that changed no Location's owner is listed too. The page starts with the latest 50 changes and can show all. The system does not record when a Location was added, so the history counts the Locations that exist now. The list of reps includes people who are no longer reps but were assigned to something, so their history stays readable. Like the other counts of territories, these include Locations that are closed for good. This story has no migration.

**CV-010** is **Covering for another team** on the Sales Manager's **Overview**. It says when another manager asked one of your reps to cover visits for a rep who isn't yours: who covers for whom, at which Locations and until when, with a link to the decisions. There is nothing to confirm. It goes when the visits are made or the cover ends. No rep belongs to a manager, so your reps are those who own an open Location in the area that you chose under **My area** (**CV-007**). Until you choose one, Overview asks you to when another manager has decided a cover. Covers that you decided yourself, and those between two of your own reps, are not listed.

**VP-010** is **Team visits** on the Sales Manager's **Overview**: what needs attention in the visits, **By rep** or **By region**. It opens with **By rep**, and the browser then remembers which of the two was chosen last. Each line counts the visits that are overdue, those that a rep marked as missed in the last 4 weeks (**VP-009**), those that need a decision because the rep is off (**VP-007**), those due within 14 days, the days until then with more planned than fits in the Working Day (**VP-005**), and those left with an earlier rep to finish (**CV-003**). What needs the most attention comes first, and each count opens the list behind it, with the reasons for missed visits. Several overdue visits at one Location count once, because one Call completes them all, but each missed one counts. A visit counts for the rep who makes it, so a covered one (**VP-008**) is the covering rep's, and a missed one stays with the rep who marked it. Visits at Locations without a rep are listed as **No rep**. The page starts with the visits in the area that the manager chose under **My area** (**CV-007**), and **Everywhere** counts the rest too. Until a manager chooses an area, everything counts. A day that is too full is counted when at least one of its visits is in the area. In **By region** it counts in each region that it has a visit in. The number of Locations without a rep always stands at the top of the page. This story has no migration.

**VP-011** is **Create a visit campaign** under **Overview → Visit campaigns**: one visit at each of up to 1,000 Locations, for one reason. Filter the open Locations by name, area, Location Profile and Location Type, and choose the brand that the campaign is about if there is one. The page lists who would visit each, with those that need a decision first. The Primary Rep visits, unless a Specialist (**CV-006**) matches: a Specialist for a brand only matches campaigns about that brand, and one without a brand matches any. When several match, the manager chooses. A Location without a rep or Specialist is left out unless the manager assigns it there, which makes that rep its Primary Rep for good. Then enter the name, the Due Window, a Due Reason with its type, and the Outcome List: up to 6 outcomes, each of which completes the visit or leaves it due. The preview shows what would change, and nothing does until it is confirmed. The visits are then in the reps' **Planner**, on Rep home and on the Location at once, with the campaign and its reason, beside the Location's recurring visits. A Specialist's visit stays theirs when the Location changes hands and opens the Location to them until it is made. A Location that closes for good loses its visits for good. A Call completes a campaign's visit as **VP-013** describes. Following and changing a campaign is **VP-012** below, and changing the Due Reason Types is **VP-016** below. Development applies the `AddVisitCampaigns` migration on startup. Other environments need the updated ordering migration bundle.

**VP-012** makes the page of a campaign show how far it is, and lets a Sales Manager change it. **Overview → Visit campaigns** lists each campaign with its progress, such as "22 of 38 done". The campaign's page adds how many visits are still to do, overdue, missed and cancelled, how many have each outcome, and the same progress for each rep, which opens to their visits. A cancelled visit doesn't count towards the total. A visit that was made or missed stays with the rep who did that. **Extend the due date** gives every open visit a later one, overdue visits included, and shows what would change first. The days that reps planned stay, and so does a date that is later still because a rep is off (**VP-007**). A cover that goes on lasts until the new date, and one that has ended doesn't come back. To cancel visits, tick them and confirm. They leave the rep's pages at once and can't be brought back. A Specialist who had the Location only for that visit can't open it any more. A visit counts under the latest outcome that a Call recorded for it (**VP-013**). Development applies the `AddCampaignChanges` migration on startup. Other environments need the updated ordering migration bundle.

**VP-013** adds **Campaigns** to **Record Call**, with **A1-005B**. A Location that waits for a campaign's visit shows the campaign, its Due Reason, when it is due and its Outcome List, and the rep chooses one outcome or none. An in-person Call with an outcome that completes the visit marks it done, together with the Location's recurring visits, which any in-person Call completes. With another outcome, or none, the campaign's visit stays due. A phone Call can record an outcome too, but it is not a visit, so every visit stays due. An outcome is enough for a Call by itself. Anyone who can record a Call at the Location can record the outcome, also when the visit is a Specialist's, and the visit then counts for them. If the visit was made or cancelled while the form was open, nothing is saved, and the page takes that outcome off and says so. A saved Call lists its outcomes and whether it completed the visit. **Edit Call** (**A1-014**) changes or removes an outcome. A visit that is done stays done, and one that is still due becomes done when the in-person Call gets an outcome that completes it. An outcome that the rep forgot goes on a follow-up Call (**A1-015**). Development applies the `AddCallOutcomes` migration, which adds one table and drops the unused `VisitDues.OutcomeId`, on startup. Other environments need the updated ordering migration bundle.

**VP-015** lets a Sales Manager ask for one visit outside the recurring ones, with **Add one-off visit** on a Location's page under **Territories**. The page lists the other visits that are overdue there or begin within 14 days, because another visit may not be needed. The Primary Rep is chosen already. Another rep can be chosen instead; they get this visit and what they need to make it, and the Location's assignment stays as it is. The visit has a Due Window and, when the manager wants, a Due Reason with its type, a Suggested Day and its own number of minutes. It is on the rep's Planner and Rep home at once. Sending the form twice creates one visit, and nothing is saved when the Primary Rep changed or the Location closed in the meantime. In the Planner and in today's sequence, the one-off visit is a stop of its own beside the Location's usual visit, with its own day, minutes and place. The Suggested Day is shown beside the choice of day and is never chosen for the rep, and the warning about a day after the due date shows the Due Reason. While a one-off visit waits, **Record Call** asks what the Call is for. An in-person Call for the one-off visit completes only that visit, and one for the usual visit leaves the one-off visit due. A phone Call completes neither. What a Call was for can't be corrected afterwards. A manager can cancel a one-off visit that is still open, on the same page, but can't change it. The Due Reason Types are those that campaigns use (**VP-016**). Development applies the `AddOneOffVisits` migration, which adds one table and one column to Calls, on startup. Other environments need the updated ordering migration bundle.

**VP-016** is **Manage Due Reason Types** under **Overview → Visit campaigns → See campaigns**. A Due Reason Type says what kind of reason a campaign (**VP-011**) or a one-off visit (**VP-015**) has, such as "Order deadline". Each has a name, one of 8 icons and one of 6 colours, and its name always stands beside the icon. The list starts with four and shows how many campaigns and one-off visits use each. A Sales Manager can add one, and change its name, icon or colour, which then changes wherever it is shown, also on earlier visits. Types are archived, never deleted. Archiving asks for confirmation. An archived type stays on the campaigns and visits that have it, but can't be chosen for new ones until it is un-archived. A name must be unique among active and archived types, whatever its letter case. When a type is archived while someone is creating a campaign or a one-off visit with it, nothing is saved and the form asks for another. Development applies the `AddDueReasonTypeArchiving` migration on startup. Other environments need the updated ordering migration bundle.

**MB-001** shows a chain on the rep's Location Hub. A Location that others have as their Master Location (**CD-002**) lists its branches with who each one's rep is, and flags those that are closed for a while (**CD-010**). Branches that are closed for good are left out and counted. Beneath them are the chain's Agreed Ranges, oldest first, and the Range Proposals that wait for Head Office. Whoever may work at the Master Location sees all of it, whoever the branches belong to, but can open only the branches that they work at themselves. A Range that has only restricted products is hidden from a rep without permission. Reps propose changes with **MB-002**. Head Office decides them with **MB-003**. **Start multi-branch order** is **MB-005**. Development applies the `AddAgreedRanges` migration on startup. Other environments need the updated ordering migration bundle.

**MB-002** adds a **Range Review** to a Call at a Master Location (**A1-005A**). The rep ticks Agreed Ranges to remove and chooses active Ranges to add, always whole Ranges and always subject to Head Office confirmation. It can be on any Call there, in person or by phone, together with pitch notes, a Stock Check or an Order, and it is enough by itself. Saving the Call puts one Range Proposal at the top of the Head Office **Worklist**, oldest first, and on the chain's Location Hub. Nothing changes for the chain until Head Office decides. While a change for a Range waits, nobody can propose another for the same Range and chain. If someone else gets there first, the Call isn't saved, and the page says what it took off. The saved Call lists what was proposed. Until Head Office decides, the rep who recorded it can take changes off with **Edit Call** (**A1-014**), and more changes go on a follow-up Call (**A1-015**). Head Office confirms or rejects each Range with **MB-003**. It needs no migration.

**MB-003** and **HO-005** let Head Office decide a Range Proposal. Open it from the top of the **Worklist**, choose **Confirm** or **Reject** for each Range, and give a reason for each one that you reject. All of its Ranges are decided at once. The proposal is then Confirmed, Partly Confirmed or Rejected, and leaves the Worklist. A confirmed addition is an Agreed Range of the chain straight away, a confirmed removal is one no longer, and a rejected change changes nothing. The rep sees the result of the Range Review on the Location Hub, and each decision with its reason on the saved Call. A Range that was archived after the rep proposed it can't be added, so reject it or make it active again (**RL-006**) first. If the rep took a change off or someone else decided the proposal while the page was open, nothing is saved and the page shows what it says now. A decision can't be changed, but a rep can propose the Range again. The Agreed Ranges are on each branch's Order Pad (**MB-004**). Development applies the `AddRangeDecisions` migration on startup. Other environments need the updated ordering migration bundle.

**MB-004** shows a chain's Agreed Ranges on the **Order Pad** (**A1-011A**) of each of its branches. A branch is a Location with a Master Location (**CD-002**), and every rep who takes an Order there sees them. Each Agreed Range is a section above the other products, open at first, and the one agreed first is at the top. A product is listed once: in the first of these sections that has it, and then not among **Other products**. A change that Head Office confirms (**MB-003**) counts from the next page load. The search and the filters cover the sections too, and leave out those without a match. Archived Ranges (**RL-005**), and those that have only restricted products, are left out. A section that the rep closes stays closed in that browser tab while they work at the Location, but is open while they search. Agreed Ranges are a guide: every other product can still be ordered. An Order for the Master Location itself (**MB-008**) has the sections too. **Low** and Calls don't. It needs no migration.

**MB-005** lets a rep build one order for several branches of a chain. **Start multi-branch order** on the Master Location's hub (**MB-001**) lists every open branch, all ticked at first. Closed branches are left out, and those that are closed for a while are flagged. The rep picks one product at a time, from the chain's Agreed Ranges (**MB-004**) or any other product they may order, enters one quantity for every branch, and adjusts the branches that need something else. An empty branch gets the quantity for every branch, and 0 gives it none. The summary follows along, such as "24 × 9 branches, 1 adjusted". An adjustment stays when the quantity for every branch changes. **Split Review** then shows what each branch gets. Whoever may work at the Master Location can order for all of its open branches. Every change is saved at once, and each rep has one such order per chain, so they can stop and go on later or on another device. A branch that closes or leaves the chain in the meantime comes off, with a message. Prices are for one, at the Master Location. Wide screens have a grid instead (**MB-006**). Saving the split makes an Order for each branch (**MB-007**). Development applies the `AddMultiBranchOrders` migration on startup. Other environments need the updated ordering migration bundle.

**MB-006** shows the products of a multi-branch order (**MB-005**) as a grid on screens at least 64rem (1024 pixels) wide: a row for each product and a column for each branch. What is on the order comes first, then the chain's Agreed Ranges, then the other products, and each product is listed once. A quantity under **All** fills every branch. A branch that the rep changes is shown in bold and keeps its own quantity when **All** changes. Emptying its box gives it the same as the others again, and 0 gives it none. Tab, the arrow keys and Enter move between the boxes. The totals for each product, for each branch and for the whole order follow while the rep types, and show "–" while a quantity in them can't be ordered. A row is saved when the rep leaves a box, and a row without quantities, or **Remove**, takes the product off. A row that couldn't be saved says why. The page warns before it closes with such a row, and **Try again** is there after a lost connection. A product that can't be ordered any more, or that is sold differently now, shows its quantities without boxes until the rep removes it or enters them again. Narrow screens, and browsers without scripts, keep one product at a time. It is the same order on both, so a rep can go on with it on another device. It needs no migration.

**MB-007** turns a multi-branch order (**MB-005**) into ordinary Orders. **Split Review** lists each branch with what it gets, and those that get nothing say "No order". **Save** creates one Draft Order for each of the others and finishes the multi-branch order. Each records the Master Location that ordered it, the branch that it is for and the rep who took it. Nothing is saved while a product on it can't be ordered as it is, or when the order or its branches changed after the page opened. Saving twice creates the Orders once. The rep finds them under **Your Orders for branches** on the Master Location's hub until they are accepted, and edits, submits or deletes each one by itself. Prices, quantity breaks and offers are those of the branch. A rep who works at the Master Location can finish these Orders although the branch is someone else's, as long as the branch is open and still in the chain, but can't start others there. The branch's own rep sees them once they are submitted. The Order's page, for reps and for Head Office, says which Master Location ordered it. Once accepted, an Order counts for the branch's suggested Stock Check like any other. Development applies the `AddBranchOrders` migration, which adds two columns to `LocationOrders`, on startup. Other environments need the updated ordering migration bundle.

**MB-008** covers a Master Location that is also a shop. One Call there can have its own Stock Check and Draft Order beside the chain's Range Review (**MB-002**), and the page says that the stock and the Order are for the Master Location itself, not for its branches. **Save Call, then start multi-branch order** saves the Call and opens the multi-branch order (**MB-005**), or goes on with the one that the rep started before. An in-person Call offers it on its summary. The Master Location's own Order stays apart from the multi-branch order, which is only for its branches. **New Order for this Location** on its hub takes one without a Call, and its **Order Pad** lists the chain's Agreed Ranges first, like that of a branch (**MB-004**). There is nothing to set up: any Master Location with an open branch can be used this way. It needs no migration.

**PL-001** lets a rep capture a Lead: a tip about a business that nobody has visited yet. **Rep home → My Leads** has a short form for what it is and where, such as "New chemist, Main Street Arklow", its source, such as "Mentioned by Murphy's Rathdrum", and an optional **Actionable From** day within the next two years. The Lead is saved at once and belongs to the rep who captured it. It is Active, or Scheduled when that day is still to come, and a Scheduled Lead becomes Active by itself on the day. Beneath the form are the rep's own Active Leads, newest first, and their Scheduled ones, first day first. Other reps don't see them. Sending the form twice saves one Lead. A rep can capture Leads before anything is assigned to them. Development applies the `AddLeads` migration on startup. Other environments need the updated ordering migration bundle.

**PL-002** lets a rep work their Leads. **My Leads** opens with the Stale Leads, longest quiet first, and then the Active ones. **Scheduled** and **Dead** show the others. A Lead is Stale when nothing has happened for 8 weeks, and then says so, such as "No activity for 9 weeks — follow up or archive". The weeks count from the day it was captured, the day it became actionable or the day it was last followed up, whichever is latest. **Followed up today** makes it Active again. **Archive** closes a Lead with a reason, such as "Unit never opened", which makes it Dead and can't be undone. A Scheduled Lead can be closed too. To change the Stale Period, set `Leads:StaleAfterWeeks` in `src/Sales.Api/appsettings.json` and restart the API. It then applies to every open Lead. Development applies the `AddLeadProgress` migration on startup. Other environments need the updated ordering migration bundle.

**PL-003** turns a Lead into a Prospect: a business that a rep has visited and that is not a customer. **Visit** on an Active or Stale Lead opens a new Prospect that starts from the Lead. The name is what the Lead said, for the rep to replace with the real one, and the notes keep the Lead's text and source. When the Lead ends with the name of a town, such as "New chemist, Main Street Arklow", that town is offered. Otherwise the rep finds it by the start of its name. It can be any active town, whether or not the rep covers it. **Save Prospect** saves the Prospect and marks the Lead Converted, both or neither, and sending it twice saves one. **Converted** on **My Leads** lists those Leads with the Prospect that each became. A Converted Lead can't be followed up or archived. A Prospect has no Location until its first Call or Order (**PL-007**), and a town that has one can be archived but not deleted. Development applies the `AddProspects` migration on startup. Other environments need the updated ordering migration bundle.

**PL-004** lets a rep save a Prospect while they are in the shop, with or without a Lead. **Rep home → My Prospects → New Prospect** asks for the name, the town, the Susceptibility (**High**, **Medium** or **Low**, with an optional reason), what they sell, notes and an optional position. **What they sell** works like the Competitor Notes on a Call: up to 10 notes, each linked to nothing, to products or to a category that the rep may see. **Use my position** reads the position from the device, and refuses one that can be out by more than 2 km. **Visit** on a Lead opens the same form. The Prospect is saved at once as a draft, and **My Prospects** lists it with "To complete: address, contact details, location type". The rep fills those in later with **PL-005**. While saving, the server compares the name with the Locations and the Prospects in the same town, whoever has them, and keeps the likely duplicates for Head Office. "Murphy's Pharmacy" is like "Murphy Chemists Ltd", for example. A match never stops the rep, and the rep isn't told about it. Head Office decides them with **PL-006**. Development applies the `AddProspectDetails` migration on startup. Other environments need the updated ordering migration bundle.

**PL-005** lets a rep complete a Prospect after the visit. **My Prospects** lists those that still miss something under **To finish**, and the others under **Complete**. Opening one shows all that was saved in the shop, and has a form for the address, the Main Contact's name and the Location Type. Any of them can be saved now and the rest later, and the "To complete" list says what is left. The rep can still change them once the Prospect is complete, and clearing one puts the Prospect back under **To finish**. If the details were changed on another page while the form was open, nothing is saved and the form shows what is there now. **Change Susceptibility** adds a new choice, with an optional reason, above the earlier ones, which stay with their dates. The name, town, notes, position and what they sell can't be changed. A Location Type that a Prospect has counts as used on **Manage Location Types**, so it can be archived but not deleted. Development applies the `AddProspectCompletion` migration on startup. Other environments need the updated ordering migration bundle.

**PL-006** lets Head Office decide whether a Prospect is a duplicate. It also covers **HO-005b**. **Duplicate Review** on the **Worklist**, above the Orders, lists the Prospects that look like a customer or another Prospect, longest waiting first and at most 50. A customer shows its ordering pattern, such as "Last order 14 Mar 2026 · previously ordered roughly every 5 weeks". That is the usual gap between the days of its last 30 Accepted Orders, and it needs orders on three days. Opening a Prospect shows the records side by side. Head Office then chooses one outcome, for good:

- **Keep it with** the customer's rep closes the Prospect. Its rep sees "Already covered by" and that rep's name, but not which customer it is.
- **Hand it over** moves the customer's Location to the Prospect's rep, with its open visits, and closes the Prospect. The rep sees "Already a customer — now assigned to you, last ordered 14 Mar 2026". If the Location changed rep while the page was open, nothing is saved.
- **Merge them** makes one Prospect of two. Head Office chooses which rep goes on. That Prospect gets the notes of both, and any address, Main Contact or Location Type that it lacked. The other one is closed.
- **It is new** takes the Prospect off the Worklist, and its rep goes on with it.

A Location that is closed for good can't be kept or handed over until it is reopened. **My Prospects** lists closed Prospects under **Decided by Head Office**, and they can't be changed. Adding an address with **PL-005** now looks for another Prospect at that address in the same town. Locations have no address to compare. A rep's name is stored when they save a Prospect or its details, so an older Prospect can't be handed over until its rep saves something. The API reads that name from the identity server's `/api/me/roles`, so deploy the two together. Development applies the `AddDuplicateDecisions` migration on startup. Other environments need the updated ordering migration bundle.

**PL-007** lets a rep record Calls and take Orders at a Prospect, and turns it into a customer. **Record Call** and **New Order** on the Prospect's page work as at any Location, also while the Prospect still misses something. The first time, the Prospect gets a Location that belongs to the rep, whoever covers the town. The rep finds it under **Find a Location**, marked "Prospect". Head Office doesn't see it among the customers or in the Gap Lists yet. Its Pending Orders say "Prospect — accepting converts to customer", for the rep and for Head Office, and Order Detail shows the address, the Main Contact and the Location Type that the rep wrote down.

When the first Order is accepted at the cut-off, the Prospect becomes a customer. Its Main Contact becomes a contact, and its Location Type goes to the Location. The address shows on the Location's page and on its Orders. If another customer has the name already, the town is added to it. **My Prospects** lists it under **Now customers**, where the rep can still add what is missing but not change what is there. An Order that is cancelled, also at the cut-off because nothing on it can be supplied, leaves it a Prospect. Orders can't be rejected until **HO-006**.

If Head Office decides that a Prospect with Calls or Orders is a duplicate (**PL-006**), those move to the customer or Prospect that it is. A Pending Order keeps its prices and is accepted there. A Prospect that became a customer before Head Office decided stays on the Worklist, and can only be kept as a customer of its own. Development applies the `AddProspectConversion` migration on startup. Other environments need the updated ordering migration bundle.

**A1-001A** is the [Rep home](https://localhost:7203/rep/home) page. **Today** lists the Calls and Orders that the signed-in rep captured today, earliest first. An Order taken on a Call appears beneath it, and each Order shows its state now: Draft, Pending, Accepted or Cancelled. The day starts and ends at midnight in Ireland. Reps record Calls with **A1-005A**, start draft Orders on them with **A1-007A**, and submit Orders with **A1-011A**. Scheduled, overdue and due soon visits are **A1-001C**, and customer requests are **A1-001D**. Development applies the `AddCallsAndLocationOrders` migration on startup. Other environments need the updated ordering migration bundle.

**A1-001B** is **Not supplied** on Rep home, for Orders that lost products at the order cut-off (**HO-008B**). It shows how many of the signed-in rep's Orders the customer still has to be told about, and opens to list each one with its Location, what was taken off, how much and why. An Order that was Cancelled because everything on it was Unavailable is there too. **Told them** records the time, greys the Order and takes it out of the count, and **Undo** takes that back. The Order leaves the list at midnight in Ireland, and **Undo** is then on the Order's own page (**A1-013B**). Any Call recorded at the Location after the cut-off, by any rep and follow-ups included, clears its Orders at once. The rep who took the Order sees it, even after the Location is assigned to someone else. A product in a restriction group that the rep has no active permission for is listed without its name. The list is not shown when there is nothing on it. Development applies the `AddNotSuppliedTold` migration, which adds one column to `NotSuppliedLines`, on startup. Other environments need the updated ordering migration bundle.

**A1-001C** shows visits on Rep home. **Today** starts with the visits that the rep scheduled for today in the **Planner** (**VP-004**), by Town, each with its due date and, where it applies, "Covering for Colm" (**VP-008**), "Handover — finish visit" or "Inherited from Colm" (**CV-003**). Once an in-person Call has completed a visit it reads "Done", with the Call and its Orders beneath. When someone else made it, it says who. **Other Calls and Orders** lists everything else that the rep recorded today, earliest first. **Overdue and due soon** lists the rep's other Locations whose visit is overdue, or has begun and is due within 14 days, whether or not it has a day yet. The first 10 of each are in view, and the rest open below. Visits that the rep covers or has to finish for others keep their own lists, without those scheduled for today. The number of visits in the Cycle End Digest is **VP-009**. A visit for a campaign shows its Due Reason (**VP-011**). This story has no migration.

**A1-001D** is **Customer requests** on Rep home, which is hidden when there are none. It starts closed and says how many requests of each kind it holds: expired invitations, declined requests and requests awaiting approval. An expired invitation that the customer asked to renew (**SS-002**) goes to the rep who owns the location, who presses **Send new invitation**. A declined request (**HO-006b**) shows the manager's reason, and **Request again** opens the location's contacts. That link is missing once the rep no longer works at the location, the contact has left it, or it has closed for good. A declined request stays in the list until the rep requests the account again. This story has no migration.

**A1-002A** is available to a Field Salesperson under **Rep home → Find a Location**. The search covers only the locations that the signed-in rep owns now or is a Specialist at (**CV-006**), and results change while they type. Every word must appear in the location's name, its town or its customer. Opening a location shows its town, its main contact, and its 10 latest Calls and Orders. A rep whose location has been reassigned can still open it from a link. It then reads "No longer assigned to you" and shows only what that rep recorded there. A rep who has never owned a location gets "not found". **Record Call** is **A1-005A**. **New Order**, which takes an Order without a Call, is **A1-011A**. The position is **CD-005**, a temporary closure is **CD-010**, and closing for good is **CD-011**. The main contact shows as active, or as inactive and needing a replacement (**A1-002B**). Online ordering status arrives with **A1-002C**.

**A1-003** makes it quicker to move visits in the **Planner** (**VP-004**), whose week is the rep's agenda. Select a visit and choose **Move to…**: the days of the next week are there too, so a visit can leave the week shown. It is saved at once. When the rep has other visits in the same Town on the day that it came from, the page then offers to move those as well. Those that will be in time start ticked, those that will be late say so and start unticked, and those that can't be made on the new day say why. Each is saved by itself, so one that changed in the meantime doesn't hold up the rest. A single visit that moves past its due date asks first, and the rep can schedule it anyway or choose another day. A day lists its visits by Town, in the Planner and on Rep home, and a visit that gets the day later joins the end of its Town. A single one-off visit has the manager's Suggested Day beside the choice of day (**VP-015**). Development applies the `AddVisitScheduledAt` migration on startup. Other environments need the updated ordering migration bundle.

**A1-004** lets a rep choose the visit sequence of today on Rep home. The visits start out by Town, as in **A1-003**, and are numbered. **Move up** and **Move down** move a visit by one place, and with a mouse it can also be dragged. Each move is saved at once and stays for the day, on every device. A visit can go between those of another Town, and a Town that the rep comes back to is then listed again. A visit that gets today as its day later joins the end of its Town, or of the day when no other visit is in that Town. One that leaves the day loses its place. Visits that are done keep their place but can't be moved. The **Planner** lists the day in the same sequence, but only today's can be chosen. Development applies the `AddVisitSequence` migration on startup. Other environments need the updated ordering migration bundle.

**A1-005A** is available to a Field Salesperson under **Record Call** on a location that they own. Choose **In person** or **Phone**; neither is chosen beforehand. An in-person Call needs pitch notes, a competitor note (**A1-016**) or a **Stock Check** (**A1-006**), and shows a summary to check before it is saved. A phone Call needs pitch notes, a competitor note or at least one product under **Stock mentioned**: search by name or code, then choose **Low**, **Out** (low, with a count of 0) or **Add count**. Products in a restriction group that the rep has no active permission for are never found. Nothing is stored until the Call is saved, and sending the same Call twice records it once. The Call then appears on Rep home and on the location's page. **View Call** opens it again (**A1-013A**). A mentioned product can go on an Order (**A1-007A**). Campaign outcomes are **VP-013**. Development applies the `AddCallContent` migration on startup. Other environments need the updated ordering migration bundle.

**A1-006** is the **Stock Check** on an in-person Call. The list starts with the products from the last in-person Call at the location that had any, whoever recorded it, together with the products on its last 3 Accepted Orders. Each product appears once and says where it came from. Enter a count, tick **Low**, or leave the product alone, which saves it as "Not checked" and suggests it again on the next visit. Remove what does not belong, and add any other product by name, by code or by choosing a category. A Call holds up to 100 products. Products in a restriction group that the rep has no active permission for are left out, and so are categories that hold nothing else. Orders are Accepted at the daily cut-off (**HO-008A**). A product that is Unavailable (**RL-004**) can still be counted. The low-stock hint is **A1-008**. Development applies the `AddLocationOrderLines` migration on startup. Other environments need the updated ordering migration bundle.

**A1-007A** is **Add to order** on a Call, in person or by phone. Tick **Low** beside a product, choose **Add to order**, and enter how many. The popover shows the product, what was counted, and its price now. A quantity is a whole number of at least 1, or follows the minimum and step of a product sold by measure (**PM-003**). The product then reads "On order (N)", which reopens the popover to change the quantity. The Call has one **Draft Order**, listed beneath the stock. Clearing **Low** or removing the product from the stock list does not change the Order; its own **Remove** button does. Like the rest of the Call, the Order is stored only when the Call is saved. It then appears as a Draft on Rep home and on the location's page. Opening and submitting it is **A1-011A**, and deleting it is **A1-012**. A draft stores no price, because an Order's prices are fixed when it is submitted. Prices from tiers are **PR-003** and from quantity breaks **PR-004**. The source of a line's price is **PR-005**. The prompt for the next break is **PR-006**. This story has no migration.

**A1-007C** makes the price in the quantity popover follow what the rep types, on a Call, the Order Pad and the Low tab. It shows the price for that quantity, what gives it and the next lowest one, in the words of **PR-005**, such as "€2.00 each — quantity break 10+ (better than your tier price €2.16)". While the box is empty, or has a quantity that can't be ordered, the price is for the least that can be ordered. A rep's Price Override (**PR-007**) counts too. A product on a submitted Order shows its fixed price, whatever the quantity. Without JavaScript, the popover has the price for the quantity that it opened with. This story has no migration.

**A1-008** is the low-stock hint on a Call. When a count is at or below the Location's Low Stock Threshold for that product, "Below low-stock level (N)" appears beneath **Low** as the rep types, where N is the threshold. It shows in person, by phone, on a follow-up Call and when correcting a saved Call. It never ticks **Low**: that stays the rep's decision. The threshold comes from the Location's Location Profiles (**CD-006**, **CD-002**), and the highest one applies when several set it. There is no hint without a threshold, without a count, or when the threshold or the count is in another unit than the product has now. Correcting a Call uses today's threshold, not the one from the day of the Call. Thresholds for a single Location arrive with visit planning. This story has no migration.

**A1-009** is what reps read about a product that isn't Active: on the Order Pad, under **Low**, when reviewing an Order, where a quantity is entered, and on a Call. Each state has its own icon, and the text always says the same as the icon. A product that can't be ordered says why, and what replaces it: "Unavailable: retired. Replaced by SPF30 v2 200ml", or "Back in stock around 25 October. Replaced by SPF30 v2 200ml". It can still be counted in a Stock Check. If it was already on a Draft or Pending Order, the Order says "Unavailable since you added it", with the same reason and Replacements. The states are worked out on each page load. This story has no migration.

**A1-010** lets a rep order what replaces a product that isn't Active, from beneath it on the Order Pad, under **Low**, when reviewing an Order and, once it is ticked **Low**, on a Call. A single Replacement is shown at once, and several open under "What replaces SPF30 (2)". Each has its own **Add to order**, which asks for the quantity, so a rep can choose more than one. The Low product then reads "Replaced (SPF30 v2 200ml, 6)" for as long as that Replacement is on the Order. Ordering the same product by itself, from its own row, replaces nothing. A Replacement that can't be ordered either says why and has no button, but opens what replaces it in its turn, up to 5 steps. A product that was already on the Order stays there unless the rep removes it. Replacements that the rep may not see are left out. Every rep has every active Range for now, so none is "Outside your ranges" yet. Development applies the `TrackOrderReplacements` migration on startup. Other environments need the updated ordering migration bundle.

**A1-011A** is **New Order** on a location that is assigned to the rep, and **Continue** beside a Draft on Rep home and on the location's page. The **Order Pad** lists every product the rep may see, and searches by name, code or category. **Low** lists what was marked Low on the Order's Call, or on the location's latest Call when the Order was taken without one. Each product there reads "Not added", "Added (N)" or "Removed", and there is no button to add them all. The first product starts the Draft, and every change after that is saved at once. **Review order** shows the lines and the total at today's prices, which are the best that the Customer's Price Tiers (**PR-003**) and the quantity breaks (**PR-004**) give. It says "Usually about N here" when a quantity is more than double the middle quantity on the location's last 20 submitted Orders, if at least two of them had the product. That never stops the rep. **Submit Order** makes the Order Pending and fixes its prices. If its lines or prices changed after the review page opened, nothing is submitted and the page shows them as they are now. An Order holds up to 200 lines. Editing, cancelling and deleting an Order is **A1-012**, and reading a submitted one is **A1-013A**. A Low product that is Unavailable reads "Can't add" (**RL-004**). "Replaced" is **A1-010**. A rep can lower a price with **PR-007**. They can give a Discontinuing product free of charge with **PR-009**. "Outside your ranges" arrives with range management. Offers that an Order earns are **PO-001** to **PO-004**, and the full Offer Summary is **A1-011C**. Development applies the `AddOrderSubmission` migration on startup. Other environments need the updated ordering migration bundle.

**A1-012** is **Delete Order** and **Cancel Order** under **Review order**, and **Edit** beside a Pending Order that the signed-in rep took, on Rep home and on the location's page. Deleting removes a Draft for good. When the last product is taken off a Draft, the page asks whether to delete it. A Pending Order can still be changed or cancelled by the rep who took it, even after the location is assigned to someone else. Its changes are saved at once and it stays submitted. Products already on it keep their price, and a product added later gets the price that the rep was shown. It must keep at least one product, so the page offers to cancel it instead of removing the last one. Deleting and cancelling ask for confirmation. A rep sees other reps' submitted Orders at a location that they own now, but cannot change them. A draft at a location that is no longer the rep's can only be deleted. Accepted and Cancelled Orders are locked. If an Order was submitted, accepted or cancelled after a page opened, a change from that page is refused. A Pending Order stays open to change until the daily cut-off (**HO-008A**). Rejected Orders arrive with head office's order controls, and customers' own Orders with self-service. This story has no migration.

**A1-013A** is **View Call** beside a saved Call and **View** beside a submitted Order, on Rep home and on the location's page. A Call shows when it was recorded and by whom, its pitch notes, its Stock Check or stock mentioned, and the Orders taken on it. An Order shows its state now (Pending, Accepted, "Accepted, partly despatched", "Accepted (all despatched)" or Cancelled), when it was taken and submitted, its Call, and its products with their fixed prices and total. A rep can always open what they recorded. They can also open other reps' Calls and submitted Orders at a location that they own now, but not other reps' Drafts. A product in a restriction group that the rep has no active permission for is listed without its name, so that the counts and the total stay right. Opening an Accepted or Cancelled Order from an old link to edit it leads to this page. **A1-014** corrects a saved Call, and **A1-015** adds to it with a follow-up Call. What has been despatched is shown as **HO-004** describes. Price overrides and free lines arrive with **A1-013C**, and Rejected Orders with head office's order controls. This story has no migration.

**A1-013B** is **Not supplied** on that page, for an Order that lost products at the order cut-off (**HO-008B**). It lists what was taken off, how much and why, and says when the rep told the customer. **Told them** and **Undo** do the same as on Rep home (**A1-001B**), but stay there after midnight. Only the rep who took the Order can use them. The Location's rep now, if that is someone else, sees what it says. Once a Call is recorded at the Location after the cut-off, the Order needs no answer, so the page shows when that Call was, unless the customer was told, and the buttons go. A product in a restriction group that the reader has no active permission for is listed without its name. This story has no migration.

**A1-014** is **Edit Call** on a saved Call that the signed-in rep recorded, even after the location is assigned to someone else. It changes the channel, the pitch notes, the text of competitor notes, counts and **Low** marks, and it removes notes or products entered by mistake. It adds nothing: pitch notes that were never recorded, another competitor note, another product, or a count for a product that was "Not checked" belong on a follow-up Call (**A1-015**). A saved Call cannot be deleted, so a correction must leave at least one thing that the rep recorded. A phone Call has no "Not checked" products, so changing the channel to **Phone** removes them. The rep can keep or remove a product that is no longer available to them, but not change it. The Call keeps its time, and its Order does not change. The earlier values are not kept. If the Call was corrected in another tab after the page opened, nothing is saved and the page shows the Call as it is now. A corrected count is what the next Stock Check and the Order's **Low** tab show. A visit that the Call completed stays done. The `AddCallRevision` migration adds one column to `Calls`.

**A1-015** is **Record follow-up Call** on a saved Call, for whatever the rep forgot. Whoever owns the location now can record one, even when another rep recorded the first Call. It is a Call of its own, with its own time, its own choice of **In person** or **Phone** and, if needed, its own Order. It starts with the products that are still "Not checked", and any other product can be added. The products left empty are not saved again. Following up a follow-up adds to the first Call. Each Call links to the other, and neither changes the other. The latest count of a product is its current one: the next Stock Check starts from the last one together with what follow-ups found since, and a new Order's **Low** tab lists the latest Call together with the Calls it is linked to. A follow-up that adds to a phone Call by phone does not count as a Stock Check, as with any phone Call. An in-person follow-up completes the visits that are still due, as any in-person Call does. Development applies the `AddFollowUpCalls` migration on startup. Other environments need the updated ordering migration bundle.

**A1-016** is **Competitor Notes** on a Call, in person, by phone or as a follow-up. A Call can have up to 10 notes of up to 1,000 characters, and one note is enough to save a Call. Each note is linked to **None**, to **Products** (1 to 10) or to one **Category**. The product picker lists what the rep counted or marked Low on this Call first, and then searches all products. Changing the link of a note that has products or a category asks before it clears them. Products and categories that the rep may not see are never offered. A saved note keeps its category when that is archived later. If the reader may not see a linked product or category, the note says so without its name. **Edit Call** changes the text of a note or removes it, but not what it is linked to, and a new note goes on a follow-up Call. Linking a note to a **Range** arrives with range management. Development applies the `AddCompetitorNotes` migration on startup. Other environments need the updated ordering migration bundle.

**A1-017** hides restricted products. A rep without active permission for a product's group doesn't find it or its category in the Order Pad, the product search or the Stock Check, and the API refuses to put it on a Call or an Order. The public catalogue shows a restricted product to nobody, and customers can't order one there, because signing in as a customer gives no permission. Granting, removing, archiving and choosing a product's group all apply to the next request. A line already on a Draft reads "No longer available to you", without the product's name, and must be removed before the Order is submitted. Submitted Orders and saved Calls keep the line, its quantity and its price, but not the name. The picker for Competitor Notes (**A1-016**) leaves out the same products, and the one for Replacements (**A1-010**) must too. Development applies the `CoverPublicCatalogQuery` migration on startup. Other environments need the updated ordering migration bundle.

**HO-008A** accepts Pending Orders automatically at the daily order cut-off. An Order submitted before the cut-off is Accepted within moments of it, and one submitted at or after it waits for the next. From the cut-off on, the rep can no longer change or cancel the Order. If the API was stopped at the cut-off, it accepts the waiting Orders when it starts. Rep pages show the date and time of the cut-off. The cut-off is at 17:00 in Ireland every day, including weekends and public holidays. To change it, set `OrderCutOff:Time` in `src/Sales.Api/appsettings.json`, set `OrderCutOff:Weekends` to `false` for no cut-off on Saturdays and Sundays, and restart the API. A new time also applies to Orders that are Pending already. Head Office sees submitted Orders under **Worklist → View Orders**, Accepted ones first, and opens one to read its products, prices and times. Nothing there accepts an Order or changes its lines. There is no connection to a warehouse system: being released to the warehouse means being on the Accepted list, where Head Office records despatches (**HO-004**). Unavailable products are taken off at the cut-off as **HO-008B** describes. Stock shortfalls are handled with **HO-008C**, and holding or rejecting an Order is **HO-006**. Development applies the `AddOrderAcceptance` migration on startup. Other environments need the updated ordering migration bundle.

**HO-008B** takes products that are Unavailable off Pending Orders at the cut-off, and the rest of each Order is Accepted as usual. A product counts as Unavailable if it was retired or is in no active Range any more when the cut-off runs. One that is back on sale by then stays on. So does one in Run-out with nothing left, because the Orders that sold the last of it must still get it, and one that is Temporarily Unavailable, which stays outstanding until it is back. An Order whose products are all Unavailable is Cancelled at the cut-off, because there is nothing to send. Head Office sees what was taken off under **Not supplied** on the Order, with the quantity and the reason. Rep home tells the rep (**A1-001B**). So does the rep's own page of the Order (**A1-013B**). Orders that were Accepted already don't change. Development applies the `KeepLinesNotSupplied` migration on startup. Other environments need the updated ordering migration bundle.

**HO-004** is **Record Despatch** on an Accepted Order, under **Worklist → View Orders**. The form starts with everything that is outstanding and today's date. Change the quantities that differ on the warehouse's report, enter 0 for a product that was not sent, and choose **Confirm Despatch**. The date can be any day from the Order's acceptance until today, in Ireland. More than is outstanding is refused, for example with "Only 36 outstanding", and then nothing is recorded. The Order becomes "Accepted, partly despatched" until everything has been sent, and then "Accepted (all despatched)". Each product shows its progress, such as "24 despatched 12 Oct · 12 outstanding", to Head Office and to the rep, whose pages show it the next time they load. Sending the form twice records one Despatch. If someone else recorded one after the form opened, nothing is recorded and the page shows the Order as it is now. A recorded Despatch can't be changed or deleted. Customers see despatches when self-service arrives. Development applies the `AddDespatches` migration on startup. Other environments need the updated ordering migration bundle.

**SS-007** gives every order that a customer places online its own page at `/customer/orders/{number}`. It opens as the confirmation, and the customer's start page links to it until the order is processed. Beside the order number it shows the company's phone number and email address. Set these as `OnlineOrders:Phone` and `OnlineOrders:Email` in `src/Sales.Api/appsettings.json`. They are empty there, and the page leaves out what is empty, so set them before customers order. Development has made-up ones. `OnlineOrders:ChangesBeforeCutOff` says what customers may do themselves until the order cut-off: `ChangeAndCancel` (the default), `CancelOnly`, or `None`, which asks them to contact the company. The API enforces it, also for a page that was open before. Restart the API after changing any of these. A product on the order keeps its price when its quantity changes, and one that is added gets today's price. Offers follow the new quantities. The last product can't be removed, but the order can be cancelled. An order on hold can't be changed online. An order for several branches is one order for each branch, and each is changed or cancelled by itself.

**SS-008** is **Order history** on the customer's start page, at `/customer/orders`. It lists every order for the locations that they can order for, last placed first and 20 to a page: their own, those of colleagues, and those that a rep took. Drafts are left out, and so are locations that are closed for good. Each says who placed it, without naming the rep, and how far it has got. An order that was sent in part says how many of its products are outstanding, and its page lists for each product how much was sent on which day and how much is outstanding. These figures come from the despatches that Head Office records (**HO-004**) and are read on each page load. Orders for several branches that were made together, online or by a rep, are one entry that opens to show each branch. Choosing one location lists its orders by themselves. A customer can open any order in the list, but can only change or cancel one that they placed. They never see that a rep lowered a price, or why. This story has no migration.

**SS-009** is **Repeat this order** on the page of any order that a customer can open: their own, a colleague's, or one that a rep took. It lists what was bought then, with the same quantities at today's prices, and also what was taken off the order because it was not available. Free products are left out. **Add all** or **Add only the ticked ones** puts them on the order that the customer has in progress for that location, or starts one. Nothing is ordered until they place it. A product that is on that order already keeps its quantity there, so repeating twice adds nothing twice. If one of the chosen products can't be ordered any more when the form is sent, none are added. Beneath are the products that can't be ordered as before. An Unavailable one shows its Replacements (**RL-010**) with a quantity to order, a Temporarily Unavailable one says when it should be back (**RL-008b**), and one that is sold in another unit or in other steps now asks for a new quantity. An order for several branches is repeated one branch at a time, from the page of each branch's order. This story has no migration.

**HO-006b** is **Visit planning → Customer requests** for a Sales Manager, at `/manager/online-ordering`. It lists the online ordering accounts that reps requested (**SS-001**), longest waiting first, and every manager sees all of them. The email about a new request goes to `OrderingMail:ManagerInbox` and links to this page. **Approve and send invitation** emails the customer their invitation, which works for seven days. If the email can't be sent, the request stays in the list, where a manager can send it again or decline it. **Decline** needs a reason of up to 200 characters. The rep sees it under **Customer requests** on Rep home, and can request the account again from the Location. If someone else decided the request first, or the rep changed it, nothing is saved. A request can only be declined once the contact has left the location or the location has closed for good. This story has no migration.

**OS-005A** is an app for the reps' Android tablets, in `src/Sales.Tablet`. A rep signs in on the identity server's own page and the app downloads their day: today's visits, what is overdue or due soon, the visits that they cover or have to finish for others, and every Location where they can work. For 24 hours after signing in, the app opens that day directly, with or without a connection. After that it asks them to sign in again, which needs a connection. **Find a Location** searches by location, town and customer as the website does. **Sync** downloads the day again, and if that fails, the saved one stays. When the last Sync was before today, the app says so, as in "As of 27 December sync". Someone else who signs in on the same tablet sees only their own day. The server keeps who downloaded a day and when, for what the rep records on it. Development applies the `AddRepSnapshots` migration on startup. Other environments need the updated ordering migration bundle, and `Seed:NativeClients` only registers the app in Development, so register it there as a client without a secret, with the redirect address `com.cpk.tablet:/signin`.

**OS-001A**, with the part of **OS-004** that is about Calls, lets a rep record a Call and its Stock Check in the app without a connection. **Record a Call** on a Location has what the website's form has, except Range changes, which stay on the website for now. A Stock Check starts from the products that the website would suggest, and the app shows the last three Calls at each Location. What the rep types is saved on the tablet as they type it, apart from the downloaded day, so closing the app loses nothing and no download changes it. **Unsent work** lists what is in progress, ready to send or in need of attention, and those sent in the last seven days. Until a Call is sent, **Edit Call** changes it. After that, **Open on website** and **Record follow-up call** take its place.

**Sync** first sends the saved Calls one by one, as in "Sending 2 of 3", and then downloads the day. Calls in progress stay where they are. If the connection is lost, the Calls that the server confirmed are sent and the rest wait for the next Sync. The server saves each Call once, however often it arrives. If it is unclear whether a Call arrived, it can't be edited until a Sync has found out. When the session has ended, the app asks the rep to sign in again and then sends the Calls. The server accepts a Call as things were when the rep recorded it, also when the Location went to someone else or was closed since, or a product was restricted. It takes the time that the tablet gives, but none before the download or in the future. The app tells the rep what had changed. If the server can't accept a Call at all, the Call stays on the tablet as **Needs attention** (**OS-003**). Another rep who signs in on the tablet doesn't see it. Development applies the `AddOfflineCalls` migration on startup. Other environments need the updated ordering migration bundle.

**OS-009A** is **Prices and offers** on a Location in the app. It works out without a connection what products would cost that Customer. Prices are without tax, as on the website: the best of the base price, the Customer's Price Tiers and the quantity breaks, with a prompt when the next break is near. The offers that these products earn, those within reach and those that a change lost are named too. A rep can try a **Price Override** down to what their discount allowance reaches, and give a Discontinuing product free within what is left of their month. The app runs the server's own price and offer rules, from the same files, on the prices and promotions of the last Sync. A promotion starts and ends with its days, also when the app is open past midnight. A base price that Head Office scheduled for the next day needs a Sync. Nothing on this page is an Order, and it is gone when the rep leaves it. After this update, the app downloads the day once more before it opens, which needs a connection. This story has no migration.

**OS-001B**, with the part of **OS-004** that is about Orders, lets a rep take an Order in the app without a connection. **Take an Order** is on a Location and on a saved Call. It has the prices and offers of **Prices and offers**, the products that the latest Call marked Low, Replacements for products that can't be ordered, the "Usually about 5 here" warning, a reason for each Price Override, and the flag for Head Office. **Check Order** shows what the customer agrees to, and **Save Order** makes it ready to send. A Location shows its last five submitted Orders. Until the rep saves an Order, a Sync prices it anew. After that, no Sync changes what was agreed, but the app says when a product on it is Unavailable now or the Location is no longer theirs. **Edit Order** changes it until it is sent, at the prices of the last Sync.

**Sync** sends Orders after the Calls, in the same way: one by one, and each is saved once however often it arrives. An Order is submitted when it arrives, so the first cut-off after that accepts it, and the app shows when that is. The server keeps the prices and offers that the rep agreed, also when they changed, a promotion ended or the rep's allowances were lowered since the download. To know that the app did not make a mistake, it works out the same Order from the prices of that download, which it keeps in compressed form. An Order that doesn't come to the same total is refused and stays on the tablet as **Needs attention**. When the Location was closed or went to someone else, or the rep has given more free of charge than they may, the Order is saved and the app says so. A product that Head Office took off sale is taken off at the cut-off, as on any Order, and the app names it. After this update, the app downloads the day once more before it opens, which needs a connection. Development applies the `AddOfflineOrders` migration on startup. Other environments need the updated ordering migration bundle, and the server has to be updated before the app.

**OS-003** lets a rep deal with the Calls and Orders that the server refused, and with anything else that they recorded in the app. That only happens when something went wrong in the app or on the server, and not because Head Office changed something since. The one exception is a Prospect in a town that Head Office deleted (**OS-009B**). They come first in **Unsent work**, under **Needs attention**, with what went wrong, when the app last tried and the number that Head Office needs to look into it. **Open** shows one, with **Edit Call** or **Edit Order** to correct it. Editing an Order prices it again from the last Sync. **Mark ready to send** lets the next Sync try it again exactly as it is, an Order at the prices that were agreed. **Delete** asks first, and then removes it from the tablet for good. Orders that were taken on a deleted Call stay. A Sync alone never tries a refused one again. They count among the unsent work on Home, which also says how many need attention. This story has no migration.

**OS-005B**, **OS-006** and **OS-007** protect what a rep has not sent when their session ends. **Sign out** is at the top of the app. When Calls or Orders are not sent yet, it says how many and offers **Sync first**. It also asks when there is no connection, because signing in again needs one. Whatever ends the session, unsent work stays on the tablet. The sign-in page says how much there is, without saying whose. Only the rep who recorded it can open or send it, by signing in on the same tablet. Signing out also tells the identity server to end the session, if it can be reached. It doesn't sign the rep out of the website in the tablet's browser.

When a Sync needs a new sign-in, the app asks for it, as in "Sign in again to send 2 Calls", and goes on with the Sync afterwards. The Call or Order on the screen stays as it was. The question stays until signing in works. Without a connection, the rep can go on recording until 24 hours after they signed in. On the day that those end, the app says when, with **Sign in again** to get another 24 hours. When a Sync finds that the account is suspended or is not a rep's any more, the day closes at once and its download is deleted, so nothing new can be recorded. If the sign-in itself has run out as well, the app can't tell that from an ordinary one, and the day closes when the 24 hours end. The unsent work stays locked on the tablet until the account can be used again. Other lost permissions, such as a Location or a restricted product, count for new work from the next Sync on. These stories have no migration.

**OS-009B** lets a rep add Leads, turn them into Prospects and take GPS positions in the app without a connection. **Leads and Prospects** lists their Active, Stale and Scheduled Leads of the last Sync and those that they added since. **Add a Lead** has the website's form. **Visit** starts a Prospect with what the Lead says, and chooses the town when the Lead ends with the name of exactly one. **New Prospect** starts one without a Lead. Towns are found by the start of their name, in every county. **Set location from GPS** on a Location saves where the tablet is, and a Prospect can have a position too. The app asks for permission the first time, and finding a position without a connection can take a minute. When it is more than 2 km from the town, the app asks whether the rep is there now. One that is only good to more than 2 km is refused. Following up and archiving Leads, completing a Prospect's details, and recording Calls and Orders there stay on the website.

**Sync** sends moved visits (**OS-008**), Calls, Orders, Leads, Prospects and positions in that order, each once however often it arrives. A Prospect waits for the next Sync when its Lead did not arrive. Each keeps the time at which the rep recorded it. A Prospect is saved without its Lead when that was closed or converted in the meantime, and in its town when that was archived. If Head Office deleted the town, the Prospect stays in the app as **Needs attention** until the rep chooses another. Of two positions at a Location, the one that was taken last counts, also when the earlier one arrives after it. A rep's reading still counts before one that Head Office took from a map. The app says what had changed. After this update, the app downloads the day once more before it opens, which needs a connection. Development applies the `AddOfflinePositions` migration on startup. Other environments need the updated ordering migration bundle, and the server has to be updated before the app.

**OS-008** lets a rep move visits to another day in the app without a connection. **Planner** shows the days of this week and the next with their visits, how full each day is, and the visits that need a day by town. **Move** has the website's rules: days off, closures and the end of a cover are not offered, and a day after the deadline needs a confirmation. A manager's Suggested Day is named, and the rep can choose any other. **Take off this day** is there too, and a Location has the same under **Planned visits**. Home shows the new days at once. A move that was not sent can be deleted, and moving the visit again replaces it, so that only the last day is sent. Putting today's visits in sequence, moving a town's visits together and setting the minutes of a visit stay on the website.

**Sync** sends moved visits before anything else, each once however often it arrives. When the office changed the visit in the meantime, the office's version counts and a **Schedule Conflict** says so. That happens when a manager gave the visit to another rep or cancelled it, changed its dates so that the chosen day no longer fits, or recorded the rep as off on that day, and when the Location is temporarily closed on it. A different Suggested Day never is a conflict, and neither is a visit that was made or that the rep moved again on the website: that only shows on the move. Reps see their open conflicts in the app, on Home and in the Planner, and on the website's Planner. A Sales Manager sees them under **Visit planning → Schedule Conflicts**, at `/manager/visits/conflicts`, for their own area or everywhere: **Open** with the earliest day first, and **Resolved** with what settled each. There is no button for that. A conflict is resolved when either side changes the visit again: another day, rep or date, the visit made, missed or cancelled, or the day free again. When the visit was gone already, it is resolved once another one is planned or made there, or when the chosen day has passed. After this update, the app downloads the day once more before it opens, which needs a connection. Development applies the `AddScheduleConflicts` migration on startup. Other environments need the updated ordering migration bundle, and the server has to be updated before the app.

**OS-002** reminds a rep in the app to **Sync**. The reminder says what is not sent yet and offers **Sync now**, on whatever page the rep is. It appears when they save the Call for the last visit that they had planned for today, when the tablet has a connection again, and when they save something else after that last visit. The last two come at most once an hour each, also when the app is closed in between. **Not now** hides a reminder, and a Sync ends it. From 16:00 in Ireland, Home highlights the count of what is not sent. To change that time, set `SyncReminder:LateFrom` in `src/Sales.Api/appsettings.json` and restart the API. A tablet has the new time after its next Sync. There are no reminders when everything is sent, or before the first Sync of the day. Something that is still in progress brings no reminder by itself, because a Sync doesn't send it, but it is in the count. The reminders are inside the app: Android shows no notification while it is closed or in the background. After this update, the app downloads the day once more before it opens, which needs a connection. This story has no migration, and the server has to be updated before the app.

**OS-009C** completes the app with multi-branch orders, run-out stock and online ordering invitations. **Multi-branch order** on a Master Location has the website's steps: the branches, the products with a quantity for every branch or for some, and **Split Review**. **Save for the website** makes it ready to send. The Sync makes it the rep's multi-branch order on the website, where they check it and save the Draft Orders. No branch has an Order until then. When the rep has one for that chain on the website already, the two are merged: the quantities from the tablet count for the branches and products that it has, and everything else stays. Sending the same one again adds nothing. It is saved whatever changed since the download. The app says when a branch left the chain or closed. It also says when the Location went to someone else, and then the rep can't open the order on the website any more.

A product in Run Out shows in the app about how many are left, less what the rep has put on saved Orders since the last Sync. They can order more than that, with a warning. The server keeps the whole quantity, also when others sold the last ones in the meantime, and the app then names the product. Once such an Order is accepted, Head Office divides the stock under **Short Products**.

**Customer requests** on the app's Home lists the customers whose invitation expired and who asked for another, and the online ordering accounts that a manager declined. **Send new invitation** works without a connection too. Unlike everything else, these requests and approvals don't wait for a Sync: while the app is open, it exchanges them every five minutes and as soon as there is a connection. If the email can't be sent, the app tries again by itself. If the request was answered already, or the rep can't invite that customer any more, no invitation goes out and the app says so. Asking for an account, also after it was declined, stays on the website. After this update, the app downloads the day once more before it opens, which needs a connection. Development applies the `AddBranchOrderHandovers` migration on startup. Other environments need the updated ordering migration bundle, and the server has to be updated before the app.

To try the app, download **tablet-app** from the latest CI run and unpack it. Start the servers on your PC, connect a tablet by USB with [USB debugging](https://developer.android.com/studio/debug/dev-options) on, and run:

```pwsh
adb install -r com.cpk.tablet-Signed.apk
adb reverse tcp:7201 tcp:7201
adb reverse tcp:7202 tcp:7202
adb reverse tcp:7203 tcp:7203
```

The browser on the tablet warns about the development certificate when you sign in. Choose **Advanced**, then **Proceed to localhost**. If `adb install` refuses the update because of its signature, remove the earlier app from the tablet first. To build the app yourself, run `dotnet workload install maui-android` and `dotnet build src/Sales.Tablet`, with the Android SDK installed. For other servers, add `-p:IdentityServerAddress=https://…/ -p:SalesApiAddress=https://…/ -p:WebsiteAddress=https://…/`. The app is not in the solution, because it needs that SDK. Everything in it that is not Android's is in `src/Sales.Tablet.Core`, which is.

Most of the manager page is a landing page. Team schedules belong to later stories.
<!-- samples:end -->

---

## Make it yours

| To change | Edit |
|---|---|
| The name on pages, in emails and in authenticator apps | `Accounts:ApplicationName` in `src/IdentityServerProject/appsettings.json` |
| Colours and layout | `shared.css`, `public.css` (sign-in pages) and `admin.css` in `src/IdentityServerProject/wwwroot/css` |
| The "id" logo | `brand-icon` in `_AuthCardHeader.cshtml` and `_AdminLayout.cshtml`, in `src/IdentityServerProject/Pages/Shared` |
| Registration, email and external sign-in | [Accounts, email and external sign-in](#accounts-email-and-external-sign-in) |
| The title and introduction of this README | The top of this file |
| The license | `LICENSE`. Choose one for your own code, and keep the MIT notice for the code that came from the template |

---

## Connect your own application

### Register a web application

**In the admin console:** open **Clients**, choose **New client**, and pick the kind of application: web application, single-page app with a backend (BFF), single-page app in the browser, or machine to machine. Any client secret is shown only once.

**For local development**, let the AppHost register it, so that every developer gets it automatically. In `src/AppHost/AppHost.cs`, before `builder.Build()`:

```csharp
var myAppSecret = builder.AddParameter("my-app-secret", true);

identityServer
    .WithEnvironment("Seed__Clients__my-app__DisplayName", "My app")
    .WithEnvironment("Seed__Clients__my-app__Uri", "https://localhost:7300")
    .WithEnvironment("Seed__Clients__my-app__Secret", myAppSecret);
```

Set `Parameters:my-app-secret` in the AppHost's user secrets, then use these values in your application:

| Setting | Value |
|---|---|
| Authority | `https://localhost:7201` |
| Client ID and secret | `my-app`, and the secret you set |
| Flow | Authorization code with PKCE |
| Redirect address | `https://localhost:7300/signin-oidc` |
| Address after signing out | `https://localhost:7300/signout-callback-oidc` |
| Scopes | `openid`, `profile`, `email`, `roles`, `api`, `offline_access` |

A client is added only if its ID isn't in the database yet. After that, change it in the admin console.

If the server refuses a sign-in request, for example because the redirect address is wrong, the browser shows an error page with an error code. In Development it also shows the reason. The server's log has the full details.

### Protect an API

Registering a client this way also creates an API scope called `api`, in an API resource called `api-resource`. To accept those tokens in an API, add the `Microsoft.AspNetCore.Authentication.JwtBearer` package and this:

```csharp
builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.Authority = "https://localhost:7201";
        options.MapInboundClaims = false;
        options.TokenValidationParameters.ValidAudiences = ["api-resource"];
    });
```

To use names of your own, create them under **API Resources** and **API Scopes** in the admin console.

### Sign in on a device without a browser

A TV or a command-line tool can let its user sign in on a phone or computer instead:

1. In the admin console, create a client for it. Then choose **Manage flows & URIs** on the client's page, select only the `device_code` grant type, and clear **Require Client Secret**, because a device can't keep a secret.
2. The device sends its client ID and scopes to `/connect/deviceauthorization`. The answer contains a code, the address of the `/device` page, and a link to that page with the code filled in.
3. The device shows the code and the address, or the link as a QR code. The user opens it, signs in, and chooses **Allow** or **Deny**.
4. Meanwhile, the device asks `/connect/token` for its tokens every 5 seconds. The code works for 5 minutes.

<!-- samples:begin -->
### Learn from the samples

| To see how to | Look at |
|---|---|
| Sign in from a server-rendered app and call an API as the user | `src/Sales.Web`, `src/Shared/OidcClientAuthenticationExtensions.cs` |
| Keep tokens out of the browser for a React app | `src/Sales.Tablet`, `src/Sales.Tablet.Core` | Sample Android app, and its screens and rules <!-- samples:line --> |
| `src/Sales.Spa.Bff`, `src/Sales.Spa.Client` |
| Protect an API with scopes and roles | `src/Sales.Api/Program.cs`, `src/Sales.Api/Auth` |
| Give an API its own database | `src/Sales.Api/Data`, and `AddSalesSample` in `src/AppHost/AppHost.cs` |
| Page through results and handle duplicates | `CatalogStore.cs` and `OrderStore.cs` in `src/Sales.Api/Features` |
| Test an API on SQLite and SQL Server | `tests/unit/Sales.Api.UnitTests`, `tests/integration/Sales.Platform.IntegrationTests` |

---

## Remove the sample applications

This deletes the sample projects with their tests, settings and documentation. It works before or after the rename. Commit your work first:

```pwsh
pwsh -File ./scripts/remove-samples.ps1 -Preview
pwsh -File ./scripts/remove-samples.ps1
```

If you have already run the samples locally, their clients and test user stay in your development database. Delete them in the admin console.

<!-- samples:end -->
---

## Change the database

In Development, the server applies new migrations when it starts. After you change an entity, add a migration. The identity server has three database contexts, so name the one you changed:

```pwsh
dotnet tool restore
dotnet restore
dotnet ef migrations add <Name> --project src/IdentityServerProject --context ApplicationDbContext --output-dir Migrations/Application
```

| Context | Database | Folder | Holds |
|---|---|---|---|
| `ApplicationDbContext` | `IdentityDb` | `Migrations/Application` | Users, roles, audit log, Data Protection keys |
| `ConfigurationDbContext` | `IdentityConfigDb` | `Migrations/Configuration` | Clients, API resources, scopes |
| `PersistedGrantDbContext` | `IdentityOperationalDb` | `Migrations/Operational` | Authorization codes, refresh tokens, consent, signing keys |

Duende owns the last two, so they usually change only when you upgrade Duende.

<!-- samples:begin -->
The sample API has a single context, so its command is shorter:

```pwsh
dotnet ef migrations add <Name> --project src/Sales.Api
```

<!-- samples:end -->
> [!NOTE]
> **The database has to be SQL Server.** The registrations, the migrations and the local container are all specific to it. To use another database, you would change all three registrations and recreate every migration. Decide this before you build on the project.

---

## Deploy

Outside Development, the server doesn't create databases, accounts or clients, and it won't start until the required settings are in place. Follow these steps in order for a new environment.

### 1. Publish

```pwsh
dotnet publish src/IdentityServerProject -c Release -o artifacts/publish
```

### 2. Provide the settings

Use environment variables or your platform's secret store. **User secrets are not read outside Development.** In an environment variable, write `__` in place of `:`, as in `IdentityServer__IssuerUri`.

| Setting | Value |
|---|---|
| `ConnectionStrings:IdentityDb`<br>`ConnectionStrings:IdentityConfigDb`<br>`ConnectionStrings:IdentityOperationalDb` | One connection string for each database |
| `AllowedHosts` | Your public host name, such as `auth.example.com`. `*` is refused |
| `IdentityServer:IssuerUri` | Your public address, such as `https://auth.example.com` |
| `IdentityServer:SigningCertificatePath`<br>`IdentityServer:SigningCertificatePassword` | A `.pfx` certificate that signs tokens |
| `DataProtection:CertificatePath`<br>`DataProtection:CertificatePassword` | A second `.pfx` certificate, which encrypts stored keys |

Other settings are optional. See [Settings](#settings).

### 3. Create the databases

Build one migration program for each database, then run them against your server:

```pwsh
pwsh -File ./scripts/Create-MigrationBundles.ps1

./artifacts/migrations/identity      --connection "<IdentityDb connection string>"
./artifacts/migrations/configuration --connection "<IdentityConfigDb connection string>"
./artifacts/migrations/operational   --connection "<IdentityOperationalDb connection string>"
```

<!-- samples:begin -->
If you deploy the sample API, also run `./artifacts/migrations/ordering` with the `OrderingDb` connection string.

<!-- samples:end -->
- They run on the kind of system that built them. To build them for another kind, name it, for example `-RuntimeIdentifier linux-x64`.
- For Windows, their names end in `.exe`.
- The machine that runs them needs the .NET 11 runtime.
- Running them again is safe. Do so for each release, before you start the new version.

### 4. Create the first administrator

Run the published server once with `--bootstrap-admin`. It needs all the settings from step 2, plus these two:

```pwsh
$env:AdminBootstrap__Email    = "admin@your-company.example"
$env:AdminBootstrap__Password = "<a strong password>"

cd artifacts/publish
dotnet IdentityServerProject.dll --bootstrap-admin
```

The log says `Administrator account '…' successfully created`, and the program exits. Remove both settings afterwards.

If the account already exists, the command changes nothing. It can't be used to restore an administrator who was demoted.

### 5. Start the server and finish the setup

Start the server the usual way for your platform, sign in at `/Admin`, then:

1. Under **Identity Resources**, create `profile`, `email` and any others your applications ask for. `openid`, which every application needs, is already there.
2. Under **API Scopes** and **API Resources**, create the ones your APIs need.
3. Under **Clients**, register your applications.

### Behind a proxy or load balancer

If HTTPS ends at a proxy, set `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true` and have the proxy send `X-Forwarded-Proto` and `X-Forwarded-For`. Otherwise the server publishes `http://` addresses, and applications can't sign in. This setting trusts those headers from any sender, so make sure the server can be reached only through the proxy.

### Health checks

`/health` and `/alive` exist only in Development. Elsewhere, check that `/.well-known/openid-configuration` returns 200. Send your public host name in the `Host` header, because other names are refused.

### Before you go live

- [ ] Run one instance. The caches and the email queue are kept in memory, so changes made on one instance would reach the others late.
- [ ] Set your Duende license key as `options.LicenseKey` in `AddIdentityServer` in `Program.cs`. Read it from configuration rather than writing it in the code.
- [ ] Set up [email](#accounts-email-and-external-sign-in) if people should be able to reset a forgotten password.
- [ ] If registration is on, limit requests per visitor to `/Account/Register` and `/Account/ForgotPassword` at your proxy. The server limits only the number of emails to each address.
- [ ] If an application's back-channel logout address is on a private network, add its host to `IdentityServer:BackChannelLogout:AllowedHosts`.

---

## Test

```pwsh
# Everything
dotnet test Sales.slnx

# Unit tests only: fast, and no Docker needed
dotnet test tests/unit/IdentityServerProject.Admin.UnitTests

# Integration tests: the whole server, some of them on SQL Server in Docker
dotnet test tests/integration/IdentityServerProject.Admin.IntegrationTests
```

Without Docker running, the SQL Server tests fail rather than being skipped.

**Admin console scripts and components:**

```pwsh
cd src/IdentityServerProject
npm ci
npm run test:admin-ui
```

The console uses two components in `wwwroot/lib` that contain local accessibility fixes. If you upgrade one, keep the changes listed at the top of its file and run these tests.

<!-- samples:begin -->
**Sample applications:**

```pwsh
dotnet test tests/unit/Sales.Api.UnitTests
dotnet test tests/unit/Sales.Tablet.UnitTests
dotnet test tests/integration/Sales.Platform.IntegrationTests

cd src/Sales.Spa.Client
npm ci
npm run typecheck
npm test
npm run build
```

<!-- samples:end -->
**Browser tests** run against the started application. See [tests/e2e](tests/e2e/README.md).

CI runs all of these on each pull request, and also checks colour contrast. If a browser test fails, the run's **browser-tests** download contains a recording to open with `npx playwright show-trace`.

<!-- template:begin -->
### Test the template itself

Two scripts check that a new project made from the template works. Both use temporary copies of your latest commit, so commit your changes first.

```pwsh
# Renames copies, removes the samples and builds the results. CI runs this too.
pwsh -File scripts/tests/test-rename.ps1 -SkipTests

# Renames a copy, starts it and runs the browser tests.
pwsh -File scripts/tests/test-first-run.ps1
```

`test-first-run.ps1` also needs PowerShell 7.3 or later, Node.js, the default ports free, and the Aspire CLI 17.0.1 or later on your `PATH`. If yours is older, run `aspire update --self`.
<!-- samples:begin -->
Add `-IdentityOnly` to run it without the sample applications.
<!-- samples:end -->

<!-- template:end -->
---

## Settings

The identity server reads these from `src/IdentityServerProject/appsettings.json`, environment variables, and user secrets in Development. [Deploy](#deploy) lists the ones you must set outside Development.

### Accounts, email and external sign-in

```json
{
  "Accounts": {
    "ApplicationName": "Contoso",
    "AllowRegistration": true
  },
  "Email": {
    "Host": "smtp.example.com",
    "Port": 587,
    "Security": "StartTls",
    "Username": "<user name>",
    "Password": "<password>",
    "FromAddress": "accounts@example.com"
  },
  "ExternalProviders": {
    "contoso": {
      "DisplayName": "Contoso",
      "Authority": "https://login.contoso.example",
      "ClientId": "<client id>",
      "ClientSecret": "<client secret>"
    }
  }
}
```

- **`Accounts:AllowRegistration`** is off by default and needs an email server. The server won't start with registration on and no `Email:Host`. The AppHost turns it on locally and sends email to the local mailbox.
- **`Email:Security`** is `StartTls`, `Tls` or `None`. `None` is refused when there is a user name, because the password would be sent unencrypted.
- **Emails wait in memory** and are tried three times. Any still waiting when the server stops are lost, and the user has to ask for another.
- **External providers** can be any OpenID Connect provider. Give each one the redirect address `https://<your-host>/signin-<name>`, for example `https://auth.example.com/signin-contoso`.
- **External accounts are never linked by matching email address.** The user signs in first and links the account from `/Account/Manage`. A new account is created only when registration is on and the provider sends `email_verified` as true.

Keep passwords and client secrets in user secrets or your secret store, not in `appsettings.json`.

### Other settings

| Setting | Default | Purpose |
|---|---|---|
| `AdminConsole:DefaultPageSize` | 10 | Rows on each page of the admin lists |
| `IdentityServer:Caching:ClientStoreExpirationSeconds`<br>`…:ResourceStoreExpirationSeconds`<br>`…:CorsExpirationSeconds` | 900 | How long client, scope and CORS lookups are cached. Changes made in the console apply at once; changes made directly in the database wait for this |
| `IdentityServer:Caching:SecurityStampExpirationSeconds` | 60 | The same, for the check that ends a user's sessions |
| `IdentityServer:BackChannelLogout:TimeoutSeconds` | 10 | Time allowed for each sign-out notification, from 1 to 60 |
| `IdentityServer:BackChannelLogout:MaxConcurrency` | 8 | Sign-out notifications sent at once, from 1 to 32 |
| `IdentityServer:BackChannelLogout:AllowedHosts` | none | Private or local hosts that may receive sign-out notifications |
| `IdentityServer:TokenLifetimes:*` | 3600, 300, 300 | Access token, identity token and authorization code lifetimes in seconds, for clients the server adds in Development. Set other clients' lifetimes in the console |
| `RoleDirectories:0:Role`<br>`RoleDirectories:0:ReadableBy` | none | Lets the current members of one role read the names and email addresses of another's through `/api/role-members`. Number further pairs from 1 |
| `Seed:*` | | Accounts and clients to add. Development only, and usually set by the AppHost |

The AppHost also reads `SqlServer:Port`, which gives the local SQL Server a fixed port so that you can connect other tools to it.

---

## How it is built

<!-- samples:begin -->
```text
                      +----------------------------------------+
                      |              .NET Aspire               |
                      |                (AppHost)               |
                      +---+---------------+---------------+----+
                          |               |               |
        +-----------------+               v               +------------------+
        v                       +--------------------+                       v
+---------------+               | IdentityServerHost |               +---------------+
|   Sales.Web   | -- OIDC --->  |  Duende IS8 +      | <--- OIDC --  | Sales.Spa.Bff |
| (Razor Pages) |               |  ASP.NET Identity  |               | (YARP + React)|
+-------+-------+               +---------+----------+               +-------+-------+
        |                                 |                                  |
        | Bearer                          |                                  | Bearer
        +------------------>  +-----------+------------+  <------------------+
                              |       Sales.Api        |
                              | (Modular Monolith API) |
                              |  Catalog  |   Orders   |
                              +-----------+------------+
                                          |
                                          v
                                    [ OrderingDb ]
```

<!-- samples:end -->
| Path | Contents |
|---|---|
| `src/IdentityServerProject` | The server: IdentityServer, the account pages and the admin console |
| `src/IdentityServerProject.Admin.Services` | The rules behind the admin console: validation, changes and audit. It doesn't reference the server's database context or user type; the server supplies adapters |
| `src/AppHost` | Starts everything locally with .NET Aspire |
| `src/ServiceDefaults` | Shared telemetry, health checks and security headers |
| `src/Sales.Api` | Sample API, with a folder for each feature: `Catalog` and `Orders` <!-- samples:line --> |
| `src/Sales.Web` | Sample Razor Pages app <!-- samples:line --> |
| `src/Sales.Tablet`, `src/Sales.Tablet.Core` | Sample Android app, and its screens and rules <!-- samples:line --> |
| `src/Sales.Spa.Bff`, `src/Sales.Spa.Client` | Sample React app and its backend <!-- samples:line --> |
| `src/Shared` | Sign-in setup shared by the sample apps <!-- samples:line --> |
| `tests/unit` | Tests that need no web server or database server |
| `tests/integration` | Tests that start the server or use SQL Server |
| `tests/e2e` | Browser tests |
| `scripts` | Migration programs and checks |

Package versions are set in `Directory.Packages.props`, and the SDK version in `global.json`.

---

## Features

### Account pages

- **Registration** (`/Account/Register`): a new user must open a link sent by email before they can sign in. The page answers the same way whether or not the address already has an account.
- **Forgotten password** (`/Account/ForgotPassword`): a reset link works once, for up to 3 hours, and ends the user's other sessions.
- **Two-factor sign-in** (`/Account/Manage`): any authenticator app, plus 10 single-use recovery codes. An administrator can turn it off for someone who has lost both, from **Users → Details**.
- **Consent** (`/consent`): users choose what an application may use. To ask them, open the client, choose **Configure token lifetimes**, and select **Require Consent**. The **Required** and **Emphasize** settings of each scope apply here.
- **Device sign-in** (`/device`): a user approves a TV or command-line tool by entering the code it shows. See [Sign in on a device without a browser](#sign-in-on-a-device-without-a-browser).

### Admin console

Only users in the `SysAdmin` role can open `/Admin`.

| Section | What you can do |
|---|---|
| **Clients** | Create, copy and edit applications: addresses, scopes, token lifetimes and secrets |
| **API Resources**, **API Scopes** | Define your APIs and the access that applications can ask for |
| **Identity Resources** | Define which user details applications can ask for. `openid` is protected |
| **Users**, **Roles** | Create users, reset passwords, assign roles and claims |
| **Persisted Grants** | Find and revoke refresh tokens, codes and consent |
| **Audit Log** | See who changed what, including failed attempts |
| **Diagnostics**, **Signing Keys** | Check the databases, signing keys and settings |

### Security

- **Closed by default.** A new page needs a signed-in user unless it says otherwise.
- **Changes apply at once.** When you reset a password or remove a role, the user's existing sessions end on their next request.
- **The last administrator is protected.** The console won't delete or demote them. A deleted or demoted administrator isn't recreated at startup outside Development.
- **No silent fallbacks.** Outside Development, the server won't start without its certificates, host name and issuer address, or with database migrations missing.
- **Sign-out reaches every application** that registered a front-channel or back-channel logout address. Back-channel notifications can't be sent to private addresses unless you allow them.
- **Expired tokens are deleted** every hour.

---

## License

The code in this repository is under the [MIT License](LICENSE).

**Duende IdentityServer is not covered by it.** It is a commercial product with its own license. It is free for development and testing, and for qualifying companies and open-source projects. Other production use needs a paid license. Read the [Duende licensing terms](https://duendesoftware.com/products/identityserver) before you deploy.
