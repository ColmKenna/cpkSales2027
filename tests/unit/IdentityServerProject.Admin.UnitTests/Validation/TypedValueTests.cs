using System.Text.Json;
using IdentityServerProject.Services.AuditLogs;
using IdentityServerProject.Services.Clients;
using IdentityServerProject.Services.Grants;
using IdentityServerProject.Services.Roles;
using IdentityServerProject.Services.Scopes;
using IdentityServerProject.Services.SecretReveals;
using IdentityServerProject.Services.Users;
using IdentityServerProject.Services.Validation;

namespace IdentityServerProject.Admin.UnitTests.Validation;

public sealed class TypedValueTests
{
    [Fact]
    public void Should_HoldTheSameCleanValue_When_CreatedInAnyWay()
    {
        AssertClean(value => new ClientId(value!), ClientId.Create, value => value.Value, ClientId.Empty);
        AssertClean(value => new ScopeName(value!), ScopeName.Create, value => value.Value, ScopeName.Empty);
        AssertClean(value => new UserId(value!), UserId.Create, value => value.Value, UserId.Empty);
        AssertClean(value => new RoleId(value!), RoleId.Create, value => value.Value, RoleId.Empty);
        AssertClean(value => new GrantKey(value!), GrantKey.Create, value => value.Value, GrantKey.Empty);
        AssertClean(value => new ClaimType(value!), ClaimType.Create, value => value.Value, ClaimType.Empty);
        AssertClean(value => new AuditAction(value!), AuditAction.From, value => value.Value, AuditAction.Empty);
        AssertClean(value => new AuditCategory(value!), AuditCategory.Create, value => value.Value, AuditCategory.Empty);
        AssertClean(value => new AuditReasonCode(value!), AuditReasonCode.From, value => value.Value, AuditReasonCode.Empty);
        AssertClean(value => new SecretRevealHandle(value!), SecretRevealHandle.Create, value => value.Value,
            SecretRevealHandle.Create(null));
    }

    [Fact]
    public void Should_KeepTheCleanValue_When_SentAsJson()
    {
        AssertJson(ClientId.Create("a"));
        AssertJson(ScopeName.Create("a"));
        AssertJson(UserId.Create("a"));
        AssertJson(RoleId.Create("a"));
        AssertJson(GrantKey.Create("a"));
        AssertJson(AuditAction.From("a"));
        AssertJson(AuditCategory.Create("a"));
        AssertJson(AuditReasonCode.From("a"));
    }

    private static void AssertClean<T>(
        Func<string?, T> construct,
        Func<string?, T> create,
        Func<T, string> read,
        T empty)
        where T : struct
    {
        foreach (Func<string?, T> make in new[] { construct, create })
        {
            Assert.Equal("Name", read(make(" Name\t")));
            Assert.Equal(make("Name"), make(" Name "));
            Assert.NotEqual(make("Name"), make("name"));
            AssertEmpty(make(null));
            AssertEmpty(make("  "));
        }

        AssertEmpty(default);

        void AssertEmpty(T value)
        {
            Assert.Equal(string.Empty, read(value));
            Assert.Equal(string.Empty, value.ToString());
            Assert.Equal(empty, value);
            Assert.Equal(empty.GetHashCode(), value.GetHashCode());
        }
    }

    private static void AssertJson<T>(T expected)
        where T : struct
    {
        Assert.Equal("\"a\"", JsonSerializer.Serialize(expected));
        Assert.Equal(expected, JsonSerializer.Deserialize<T>("\" a \""));
        Assert.Equal("\"\"", JsonSerializer.Serialize(default(T)));
        Assert.Equal(default, JsonSerializer.Deserialize<T>("null"));
    }
}
