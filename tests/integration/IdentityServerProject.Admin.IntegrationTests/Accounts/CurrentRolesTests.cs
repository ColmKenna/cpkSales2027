using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.Models;
using IdentityServerProject.Data;
using IdentityServerProject.Services.Roles;
using IdentityServerProject.Services.Users;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace IdentityServerProject.Admin.IntegrationTests.Accounts;

public sealed class CurrentRolesTests
{
    private const string Email = "staff@example.com";
    private const string Role = "Sales Manager";
    private const string RedirectUri = "https://localhost/Account/Manage";

    [Fact]
    public async Task Should_RecheckMembershipAndSuspension_When_ReusingOneAccessToken()
    {
        using var site = new AccountSite();
        string id = await site.CreateUserAsync(Email);
        await using (AsyncServiceScope scope = site.Services.CreateAsyncScope())
        {
            IServiceProvider services = scope.ServiceProvider;
            await SeedData.SeedClientsAndResourcesAsync(
                services.GetRequiredService<ConfigurationDbContext>(), [], TokenLifetimes.Default);
            var roles = services.GetRequiredService<RoleManager<IdentityRole>>();
            Assert.True((await roles.CreateAsync(new IdentityRole(Role))).Succeeded);
        }

        await site.AddClientAsync(new Client
        {
            ClientId = "staff",
            AllowedGrantTypes = GrantTypes.Code,
            RequirePkce = false,
            RequireClientSecret = false,
            RedirectUris = { RedirectUri },
            AllowedScopes = { "openid", "roles", "api" }
        });
        Assert.True((await site.WithUsersAsync(async users =>
            await users.AddToRoleAsync((await users.FindByIdAsync(id))!, Role))).Succeeded);

        using Browser browser = site.OpenBrowser();
        await browser.SignInAsync(Email);
        Assert.Equal(HttpStatusCode.Unauthorized, await browser.StatusOfAsync("/api/me/roles"));
        using HttpClient withoutRoles = site.CreateClient();
        withoutRoles.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", await IssueTokenAsync(browser, withoutRoles, "openid api"));
        using HttpResponseMessage refused = await withoutRoles.GetAsync("/api/me/roles");
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);

        using HttpClient client = site.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", await IssueTokenAsync(browser, client, "openid api roles"));

        using HttpResponseMessage initial = await client.GetAsync("/api/me/roles");
        initial.EnsureSuccessStatusCode();
        Assert.True(initial.Headers.CacheControl?.NoStore);
        JsonElement profile = await initial.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(id, profile.GetProperty("sub").GetString());
        Assert.Equal(Email, profile.GetProperty("email").GetString());
        Assert.True(profile.TryGetProperty("name", out _));
        Assert.Equal(Role, Assert.Single(profile.GetProperty("roles").EnumerateArray()).GetString());

        Assert.True((await site.WithUsersAsync(async users =>
            await users.RemoveFromRoleAsync((await users.FindByIdAsync(id))!, Role))).Succeeded);
        JsonElement changed = await client.GetFromJsonAsync<JsonElement>("/api/me/roles");
        Assert.Empty(changed.GetProperty("roles").EnumerateArray());

        Assert.True((await site.WithUsersAsync(async users =>
            await users.SetLockoutEndDateAsync((await users.FindByIdAsync(id))!, DateTimeOffset.MaxValue))).Succeeded);
        using HttpResponseMessage suspended = await client.GetAsync("/api/me/roles");
        Assert.Equal(HttpStatusCode.Forbidden, suspended.StatusCode);
        Assert.DoesNotContain(Role, await suspended.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Should_GiveSameLoginError_When_UnknownIncorrectOrSuspended()
    {
        using var site = new AccountSite();
        string id = await site.CreateUserAsync(Email);
        using Browser browser = site.OpenBrowser();
        await browser.SignInAsync("unknown@example.com");
        string expected = browser.Page.QuerySelector("[role=alert]")!.TextContent;
        Assert.Contains("Invalid username or password", expected);
        await browser.SignInAsync(Email, "Incorrect1!");
        Assert.Equal(expected, browser.Page.QuerySelector("[role=alert]")!.TextContent);
        Assert.True((await site.WithUsersAsync(async users =>
            await users.SetLockoutEndDateAsync((await users.FindByIdAsync(id))!, DateTimeOffset.MaxValue))).Succeeded);
        await browser.SignInAsync(Email);
        Assert.Equal(expected, browser.Page.QuerySelector("[role=alert]")!.TextContent);
        Assert.Equal(HttpStatusCode.Redirect, await browser.StatusOfAsync("/Account/Manage"));
    }

    [Fact]
    public async Task Should_ExecuteOnlyOneIdentityDbSelect_When_ServingTenSequentialCurrentRolesRequests()
    {
        using var site = new AccountSite();
        (string id, HttpClient client) = await CreateAuthenticatedStaffClientAsync(site);
        using (client)
        {
            site.IdentityCommands.Reset();

            for (int i = 0; i < 10; i++)
            {
                using HttpResponseMessage response = await client.GetAsync("/api/me/roles");
                response.EnsureSuccessStatusCode();
                Assert.True(response.Headers.CacheControl?.NoStore);
                JsonElement profile = await response.Content.ReadFromJsonAsync<JsonElement>();
                Assert.Equal(id, profile.GetProperty("sub").GetString());
                Assert.Equal(Role, Assert.Single(profile.GetProperty("roles").EnumerateArray()).GetString());
            }

            Assert.Equal(1, CountCurrentRolesQueries(site.IdentityCommands));
        }
    }

    [Fact]
    public async Task Should_ImmediatelyReflectSuspendAndUnlock_When_AdminMutatesUser()
    {
        using var site = new AccountSite();
        (string id, HttpClient client) = await CreateAuthenticatedStaffClientAsync(site);
        using (client)
        {
            // Warm cache.
            using (HttpResponseMessage initial = await client.GetAsync("/api/me/roles"))
                initial.EnsureSuccessStatusCode();

            await using (AsyncServiceScope scope = site.Services.CreateAsyncScope())
            {
                var userStore = scope.ServiceProvider.GetRequiredService<IIdentityUserAdministrationStore>();
                UserActionOutcome suspended = await userStore.SuspendUserAsync(
                    new UserActionContext(UserId.Create(id), UserId.Create("acting-admin-id")));
                Assert.Equal(UserActionStatus.Succeeded, suspended.Status);
            }

            using (HttpResponseMessage denied = await client.GetAsync("/api/me/roles"))
                Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);

            await using (AsyncServiceScope scope = site.Services.CreateAsyncScope())
            {
                var userStore = scope.ServiceProvider.GetRequiredService<IIdentityUserAdministrationStore>();
                UserUnlockOutcome unlocked = await userStore.UnlockUserAsync(UserId.Create(id));
                Assert.Equal(UserUnlockStatus.Succeeded, unlocked.Result.Status);
            }

            using HttpResponseMessage restored = await client.GetAsync("/api/me/roles");
            restored.EnsureSuccessStatusCode();
            JsonElement profile = await restored.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(Role, Assert.Single(profile.GetProperty("roles").EnumerateArray()).GetString());
        }
    }

    [Fact]
    public async Task Should_ImmediatelyReflectRoleDeletion_When_AdminDeletesRole()
    {
        using var site = new AccountSite();
        (string id, HttpClient client) = await CreateAuthenticatedStaffClientAsync(site);
        using (client)
        {
            // Warm cache.
            JsonElement initial = await client.GetFromJsonAsync<JsonElement>("/api/me/roles");
            Assert.Equal(Role, Assert.Single(initial.GetProperty("roles").EnumerateArray()).GetString());

            await using (AsyncServiceScope scope = site.Services.CreateAsyncScope())
            {
                var roleManager = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
                IdentityRole? roleEntity = await roleManager.FindByNameAsync(Role);
                Assert.NotNull(roleEntity);

                var roleStore = scope.ServiceProvider.GetRequiredService<IRoleAdministrationStore>();
                (RoleDeleteOutcome status, _, _) = await roleStore.DeleteRoleAsync(
                    RoleId.Create(roleEntity.Id),
                    Config.SysAdminRole);
                Assert.Equal(RoleDeleteOutcome.Succeeded, status);
            }

            JsonElement afterDelete = await client.GetFromJsonAsync<JsonElement>("/api/me/roles");
            Assert.Equal(id, afterDelete.GetProperty("sub").GetString());
            Assert.Empty(afterDelete.GetProperty("roles").EnumerateArray());
        }
    }

    [Fact]
    public async Task Should_ImmediatelyReflectFailedLoginLockout_When_UserLocksOutViaLogin()
    {
        using var site = new AccountSite();
        (_, HttpClient client) = await CreateAuthenticatedStaffClientAsync(site);
        using (client)
        {
            // Warm cache.
            using (HttpResponseMessage initial = await client.GetAsync("/api/me/roles"))
                initial.EnsureSuccessStatusCode();

            using Browser browser = site.OpenBrowser();
            for (int attempt = 0; attempt < 5; attempt++)
                await browser.SignInAsync(Email, "WrongPassword1!");

            using HttpResponseMessage lockedOut = await client.GetAsync("/api/me/roles");
            Assert.Equal(HttpStatusCode.Forbidden, lockedOut.StatusCode);
        }
    }

    [Fact]
    public async Task Should_ImmediatelyReflectEmailConfirmation_When_UserConfirmsEmail()
    {
        using var site = new AccountSite();
        (string id, HttpClient client) = await CreateAuthenticatedStaffClientAsync(site);
        using (client)
        {
            // Mark user unconfirmed and warm cache with EmailConfirmed = false.
            await using (AsyncServiceScope scope = site.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                ApplicationUser user = await db.Users.SingleAsync(u => u.Id == id);
                user.EmailConfirmed = false;
                await db.SaveChangesAsync();
            }

            using (HttpResponseMessage unconfirmed = await client.GetAsync("/api/me/roles"))
                Assert.Equal(HttpStatusCode.Forbidden, unconfirmed.StatusCode);

            // Confirm email via UserManager.ConfirmEmailAsync and verify immediate cache eviction.
            Assert.True((await site.WithUsersAsync(async users =>
            {
                ApplicationUser user = (await users.FindByIdAsync(id))!;
                string token = await users.GenerateEmailConfirmationTokenAsync(user);
                return await users.ConfirmEmailAsync(user, token);
            })).Succeeded);

            using HttpResponseMessage confirmed = await client.GetAsync("/api/me/roles");
            confirmed.EnsureSuccessStatusCode();
            JsonElement profile = await confirmed.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(Role, Assert.Single(profile.GetProperty("roles").EnumerateArray()).GetString());
        }
    }

    [Fact]
    public async Task Should_DeferEvictionUntilCommitAndDiscardOnRollback_When_ExplicitTransactionIsUsed()
    {
        using var site = new AccountSite();
        (string id, HttpClient client) = await CreateAuthenticatedStaffClientAsync(site);
        using (client)
        {
            // Warm cache.
            JsonElement initial = await client.GetFromJsonAsync<JsonElement>("/api/me/roles");
            Assert.Equal(Role, Assert.Single(initial.GetProperty("roles").EnumerateArray()).GetString());

            site.IdentityCommands.Reset();

            // Remove role inside an explicit transaction and roll back.
            await using (AsyncServiceScope scope = site.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                await using IDbContextTransaction transaction = await db.Database.BeginTransactionAsync();

                IdentityUserRole<string> membership = await db.UserRoles.SingleAsync(ur => ur.UserId == id);
                db.UserRoles.Remove(membership);
                await db.SaveChangesAsync();

                // Before commit, cache must not have been evicted prematurely.
                int roleQueriesBeforeCheck = CountCurrentRolesQueries(site.IdentityCommands);
                JsonElement midTx = await client.GetFromJsonAsync<JsonElement>("/api/me/roles");
                Assert.Equal(Role, Assert.Single(midTx.GetProperty("roles").EnumerateArray()).GetString());
                Assert.Equal(roleQueriesBeforeCheck, CountCurrentRolesQueries(site.IdentityCommands));

                await transaction.RollbackAsync();
            }

            // After rollback, pending eviction must be discarded and cached state stays intact.
            int roleQueriesAfterRollback = CountCurrentRolesQueries(site.IdentityCommands);
            JsonElement afterRollback = await client.GetFromJsonAsync<JsonElement>("/api/me/roles");
            Assert.Equal(Role, Assert.Single(afterRollback.GetProperty("roles").EnumerateArray()).GetString());
            Assert.Equal(roleQueriesAfterRollback, CountCurrentRolesQueries(site.IdentityCommands));

            // Now remove role inside a committed explicit transaction.
            await using (AsyncServiceScope scope = site.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                await using IDbContextTransaction transaction = await db.Database.BeginTransactionAsync();

                IdentityUserRole<string> membership = await db.UserRoles.SingleAsync(ur => ur.UserId == id);
                db.UserRoles.Remove(membership);
                await db.SaveChangesAsync();
                await transaction.CommitAsync();
            }

            int roleQueriesBeforeCommitRead = CountCurrentRolesQueries(site.IdentityCommands);
            JsonElement afterCommit = await client.GetFromJsonAsync<JsonElement>("/api/me/roles");
            Assert.Empty(afterCommit.GetProperty("roles").EnumerateArray());
            Assert.Equal(roleQueriesBeforeCommitRead + 1, CountCurrentRolesQueries(site.IdentityCommands));
        }
    }

    [Fact]
    public async Task Should_AllowAccessImmediatelyAfterLockoutEnd_WithoutWaitingForCacheTtlExpiry()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        using var site = new AccountSite { Clock = clock };
        (string id, HttpClient client) = await CreateAuthenticatedStaffClientAsync(site);
        using (client)
        {
            DateTimeOffset lockoutEnd = clock.GetUtcNow().AddSeconds(10);
            Assert.True((await site.WithUsersAsync(async users =>
                await users.SetLockoutEndDateAsync((await users.FindByIdAsync(id))!, lockoutEnd))).Succeeded);

            site.IdentityCommands.Reset();

            // Before LockoutEnd: fills cache with LockoutEnd and returns 403.
            using (HttpResponseMessage locked = await client.GetAsync("/api/me/roles"))
                Assert.Equal(HttpStatusCode.Forbidden, locked.StatusCode);
            Assert.Equal(1, CountCurrentRolesQueries(site.IdentityCommands));

            // Advance past LockoutEnd (11s) while still well inside the 60s cache TTL.
            clock.Advance(TimeSpan.FromSeconds(11));

            using HttpResponseMessage unlocked = await client.GetAsync("/api/me/roles");
            unlocked.EnsureSuccessStatusCode();
            JsonElement profile = await unlocked.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(id, profile.GetProperty("sub").GetString());
            Assert.Equal(Role, Assert.Single(profile.GetProperty("roles").EnumerateArray()).GetString());

            // Served directly from the cached snapshot without re-querying IdentityDb.
            Assert.Equal(1, CountCurrentRolesQueries(site.IdentityCommands));
        }
    }

    [Fact]
    public async Task Should_ImmediatelyReflectProfileChanges_When_FullNameOrEmailChanges()
    {
        using var site = new AccountSite();
        (string id, HttpClient client) = await CreateAuthenticatedStaffClientAsync(site);
        using (client)
        {
            // Warm cache.
            JsonElement initial = await client.GetFromJsonAsync<JsonElement>("/api/me/roles");
            Assert.Equal(Email, initial.GetProperty("email").GetString());

            await using (AsyncServiceScope scope = site.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                ApplicationUser user = await db.Users.SingleAsync(u => u.Id == id);
                user.FullName = "Updated Staff Name";
                user.Email = "updated-staff@example.com";
                await db.SaveChangesAsync();
            }

            JsonElement updated = await client.GetFromJsonAsync<JsonElement>("/api/me/roles");
            Assert.Equal("Updated Staff Name", updated.GetProperty("name").GetString());
            Assert.Equal("updated-staff@example.com", updated.GetProperty("email").GetString());
        }
    }

    private static int CountCurrentRolesQueries(Infrastructure.DbCommandCounter counter) =>
        counter.Commands.Count(sql =>
            sql.Contains("AspNetUserRoles", StringComparison.OrdinalIgnoreCase) &&
            sql.Contains("AspNetRoles", StringComparison.OrdinalIgnoreCase));

    private static async Task<(string UserId, HttpClient Client)> CreateAuthenticatedStaffClientAsync(AccountSite site)
    {
        string id = await site.CreateUserAsync(Email);
        await using (AsyncServiceScope scope = site.Services.CreateAsyncScope())
        {
            IServiceProvider services = scope.ServiceProvider;
            await SeedData.SeedClientsAndResourcesAsync(
                services.GetRequiredService<ConfigurationDbContext>(), [], TokenLifetimes.Default);
            var roles = services.GetRequiredService<RoleManager<IdentityRole>>();
            Assert.True((await roles.CreateAsync(new IdentityRole(Role))).Succeeded);
        }

        await site.AddClientAsync(new Client
        {
            ClientId = "staff",
            AllowedGrantTypes = GrantTypes.Code,
            RequirePkce = false,
            RequireClientSecret = false,
            RedirectUris = { RedirectUri },
            AllowedScopes = { "openid", "roles", "api" }
        });
        Assert.True((await site.WithUsersAsync(async users =>
            await users.AddToRoleAsync((await users.FindByIdAsync(id))!, Role))).Succeeded);

        using Browser browser = site.OpenBrowser();
        await browser.SignInAsync(Email);

        HttpClient client = site.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", await IssueTokenAsync(browser, client, "openid api roles"));

        return (id, client);
    }

    private static async Task<string> IssueTokenAsync(Browser browser, HttpClient client, string scopes)
    {
        await browser.OpenAsync($"/connect/authorize?client_id=staff&response_type=code&scope={Uri.EscapeDataString(scopes)}&redirect_uri={RedirectUri}");
        Assert.StartsWith("/Account/Manage?", browser.Location);
        string code = QueryHelpers.ParseQuery(browser.Location[browser.Location.IndexOf('?')..])["code"].ToString();
        using var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = GrantType.AuthorizationCode,
            ["client_id"] = "staff",
            ["code"] = code,
            ["redirect_uri"] = RedirectUri
        });
        using HttpResponseMessage response = await client.PostAsync("/connect/token", content);
        response.EnsureSuccessStatusCode();
        JsonElement tokens = await response.Content.ReadFromJsonAsync<JsonElement>();
        return tokens.GetProperty("access_token").GetString()!;
    }
}
