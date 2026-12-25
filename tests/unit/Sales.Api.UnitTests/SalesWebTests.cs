using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Internal;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Sales.Web.Pages.Account;
using Sales.Web.Pages.Staff.HeadOffice;
using Sales.Web.Services;

namespace Sales.Api.UnitTests;

public class SalesWebTests
{
    [Theory]
    [InlineData("/Orders", "/Orders")]
    [InlineData(null, "/")]
    [InlineData("https://example.com", "/")]
    [InlineData("//example.com", "/")]
    public void Should_ChallengeWithLocalRedirect_When_Login(string? url, string expected)
    {
        var model = new LoginModel { Url = new UrlHelper(new ActionContext { RouteData = new Microsoft.AspNetCore.Routing.RouteData() }) };
        var result = Assert.IsType<ChallengeResult>(model.OnGet(url));
        Assert.Equal("OpenIdConnect", Assert.Single(result.AuthenticationSchemes));
        Assert.Equal(expected, result.Properties!.RedirectUri);
    }

    [Fact]
    public void Should_SignOutBothSchemesAndReturnHome_When_Logout()
    {
        var result = Assert.IsType<SignOutResult>(new LogoutModel().OnPost());
        Assert.Equal(["Cookies", "OpenIdConnect"], result.AuthenticationSchemes);
        Assert.Equal("/", result.Properties!.RedirectUri);
    }

    [Theory]
    [InlineData("unreachable", "Sales.Api is currently unreachable.")]
    [InlineData("timeout", "Timed out contacting Sales.Api.")]
    [InlineData("status", "HTTP 503")]
    [InlineData("malformed", "Sales.Api sent a response that could not be read.")]
    public async Task Should_ReturnUsefulErrorsWithoutData_When_ApiFailures(string failure, string message)
    {
        using var http = Client(failure);
        var catalog = PublicClient(http);
        var orders = AuthorizedClient(http);
        Assert.Null(await catalog.GetApiInfoAsync(default));
        var page = await catalog.GetCatalogPageAsync(cancellationToken: default);
        Assert.False(page.Succeeded);
        Assert.Empty(page.Value!.Items);
        Assert.Null(page.Value.NextCursor);
        Assert.Contains(message, page.ErrorMessage);
        var list = await orders.GetOrdersAsync(CancellationToken.None);
        Assert.False(list.Succeeded);
        Assert.Empty(list.Value!);
        Assert.Contains(message, list.ErrorMessage);
        var created = await orders.CreateOrderAsync(new CreateOrderDto(Guid.NewGuid(), 1), default);
        Assert.False(created.Succeeded);
        Assert.Null(created.Value);
        Assert.Contains(message, created.ErrorMessage);
    }

    [Theory]
    [InlineData("unreachable", LogLevel.Warning, "could not be reached")]
    [InlineData("timeout", LogLevel.Warning, "did not answer")]
    [InlineData("status", LogLevel.Warning, "HTTP 503")]
    [InlineData("malformed", LogLevel.Error, "could not be read")]
    public async Task Should_LogWhatWentWrongWithoutTheQuery_When_ApiFails(string failure, LogLevel level, string text)
    {
        using var http = Client(failure);
        var logger = new RecordingLogger<SalesPublicApiClient>();

        await new SalesPublicApiClient(http, logger, NewCache()).GetCatalogPageAsync(cursor: "private-cursor");

        (LogLevel Level, string Message, Exception? Exception) entry = Assert.Single(logger.Entries);
        Assert.Equal(level, entry.Level);
        Assert.Contains(text, entry.Message);
        Assert.Contains("GET /api/v1/catalog/items", entry.Message);
        Assert.DoesNotContain("private-cursor", entry.Message);
        Assert.Equal(failure == "status", entry.Exception is null);
    }

    [Fact]
    public async Task Should_NotLog_When_ApiRefusesTheCaller()
    {
        using var http = new HttpClient(new DelegateHandler(_ => new HttpResponseMessage(HttpStatusCode.Forbidden)))
        {
            BaseAddress = new Uri("https://sales.test")
        };
        var logger = new RecordingLogger<SalesPublicApiClient>();

        Assert.False((await new SalesPublicApiClient(http, logger, NewCache()).GetCatalogPageAsync()).Succeeded);

        Assert.Empty(logger.Entries);
    }

    [Fact]
    public async Task Should_ProduceEmptyListsAndNotConfirmAnOrder_When_NullPayload()
    {
        using var http = Client("null");
        var orders = AuthorizedClient(http);
        Assert.Empty((await PublicClient(http).GetCatalogPageAsync(cancellationToken: default)).Value!.Items);
        Assert.Empty((await orders.GetOrdersAsync(CancellationToken.None)).Value!);
        var created = await orders.CreateOrderAsync(new CreateOrderDto(Guid.NewGuid(), 1), default);
        Assert.False(created.Succeeded);
        Assert.Equal("Sales.Api returned an empty order response.", created.ErrorMessage);
    }

    [Fact]
    public async Task Should_ReadNextCursorAndForwardQueryParameters_When_GetCatalogPageAsync()
    {
        string? capturedUri = null;
        using var http = new HttpClient(new DelegateHandler(request =>
        {
            capturedUri = request.RequestUri?.PathAndQuery;
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """[{"id":"11111111-1111-1111-1111-111111111101","sku":"SKU-100","name":"Starter","unitPrice":49.00,"measure":{"unit":"Each","minimum":1,"step":1}}]""",
                    System.Text.Encoding.UTF8,
                    "application/json")
            };
            response.Headers.Add(SalesPublicApiClient.NextCursorHeaderName, "cursor-token-2");
            return response;
        }))
        {
            BaseAddress = new Uri("https://sales.test")
        };

        var client = PublicClient(http);
        ApiCallResult<CatalogPageDto> result = await client.GetCatalogPageAsync(limit: 25, cursor: "cursor-token-1", CancellationToken.None);

        Assert.True(result.Succeeded);
        Assert.Equal("/api/v1/catalog/items?limit=25&cursor=cursor-token-1", capturedUri);
        Assert.Single(result.Value!.Items);
        Assert.Equal("cursor-token-2", result.Value.NextCursor);
    }

    [Fact]
    public async Task Should_ReadNextCursorAndForwardQueryParameters_When_GetOrdersPageAsync()
    {
        string? capturedUri = null;
        using var http = new HttpClient(new DelegateHandler(request =>
        {
            capturedUri = request.RequestUri?.PathAndQuery;
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """[{"id":"22222222-2222-2222-2222-222222222201","customerSubjectId":"sub-1","catalogItemId":"11111111-1111-1111-1111-111111111101","itemName":"Starter","quantity":2,"unit":"Each","unitPrice":49.00,"totalPrice":98.00,"createdAtUtc":"2026-01-01T00:00:00Z"}]""",
                    System.Text.Encoding.UTF8,
                    "application/json")
            };
            response.Headers.Add(SalesAuthorizedApiClient.NextCursorHeaderName, "orders-cursor-2");
            return response;
        }))
        {
            BaseAddress = new Uri("https://sales.test")
        };

        var client = AuthorizedClient(http);
        ApiCallResult<OrderPageDto> result = await client.GetOrdersPageAsync(limit: 25, cursor: "orders-cursor-1", CancellationToken.None);

        Assert.True(result.Succeeded);
        Assert.Equal("/api/v1/orders?limit=25&cursor=orders-cursor-1", capturedUri);
        Assert.Single(result.Value!.Items);
        Assert.Equal("orders-cursor-2", result.Value.NextCursor);
    }

    [Fact]
    public async Task Should_FormatIdsInvariantly_When_CurrentCultureUsesAnotherMinusSign()
    {
        string? capturedUri = null;
        using var http = new HttpClient(new DelegateHandler(request =>
        {
            capturedUri = request.RequestUri?.PathAndQuery;
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }))
        {
            BaseAddress = new Uri("https://sales.test")
        };
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        culture.NumberFormat.NegativeSign = "\u2212";
        CultureInfo original = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = culture;
        try
        {
            var model = new GeographyModel(GeographyClient(http)) { RegionId = -5 };

            Assert.IsType<NotFoundResult>(await model.OnGetAsync(CancellationToken.None));
            Assert.Equal("/api/v1/staff/head-office/geography?regionId=-5", capturedUri);
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task Should_ThrowArgumentOutOfRangeException_When_PageLimitIsLessThanOne(int invalidLimit)
    {
        using var http = new HttpClient(new DelegateHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)))
        {
            BaseAddress = new Uri("https://sales.test")
        };

        var catalog = PublicClient(http);
        var orders = AuthorizedClient(http);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => catalog.GetCatalogPageAsync(limit: invalidLimit));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => orders.GetOrdersPageAsync(limit: invalidLimit));
    }

    [Fact]
    public async Task Should_ReturnNullNextCursor_When_NextCursorHeaderIsWhitespaceOnly()
    {
        using var http = new HttpClient(new DelegateHandler(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("[]", System.Text.Encoding.UTF8, "application/json")
            };
            response.Headers.TryAddWithoutValidation(SalesPublicApiClient.NextCursorHeaderName, "   ");
            return response;
        }))
        {
            BaseAddress = new Uri("https://sales.test")
        };

        var catalog = PublicClient(http);
        var orders = AuthorizedClient(http);

        ApiCallResult<CatalogPageDto> catalogResult = await catalog.GetCatalogPageAsync(limit: 10, cursor: null, CancellationToken.None);
        ApiCallResult<OrderPageDto> ordersResult = await orders.GetOrdersPageAsync(limit: 10, cursor: null, CancellationToken.None);

        Assert.True(catalogResult.Succeeded);
        Assert.Null(catalogResult.Value!.NextCursor);
        Assert.True(ordersResult.Succeeded);
        Assert.Null(ordersResult.Value!.NextCursor);
    }

    [Fact]
    public async Task Should_PropagateCancellation_When_CallerCancelsToken()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        using var http = new HttpClient(new CancellationHandler())
        {
            BaseAddress = new Uri("https://sales.test")
        };

        var catalog = PublicClient(http);
        var orders = AuthorizedClient(http);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => catalog.GetCatalogPageAsync(limit: 10, cursor: null, cts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => orders.GetOrdersPageAsync(limit: 10, cursor: null, cts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => orders.CreateOrderAsync(new CreateOrderDto(Guid.NewGuid(), 1), cts.Token));
    }

    [Fact]
    public async Task Should_CacheApiInfoAcrossClientInstances_When_CacheIsShared()
    {
        int requestCount = 0;
        using var memory = new MemoryCache(new MemoryCacheOptions());
        var cache = new ApiInfoCache(memory);
        using var http = new HttpClient(new DelegateHandler(_ =>
        {
            Interlocked.Increment(ref requestCount);
            return ApiInfoResponse(["Catalog", "Orders"]);
        }))
        {
            BaseAddress = new Uri("https://sales.test")
        };

        ApiInfoDto? first = await PublicClient(http, cache).GetApiInfoAsync(CancellationToken.None);
        ApiInfoDto? second = await PublicClient(http, cache).GetApiInfoAsync(CancellationToken.None);

        Assert.NotNull(first);
        Assert.Same(first, second);
        Assert.Equal(["Catalog", "Orders"], first.Modules);
        Assert.Equal(1, Volatile.Read(ref requestCount));
    }

    [Fact]
    public async Task Should_RefreshCachedApiInfo_When_FiveMinuteTtlExpires()
    {
        var clock = new FakeSystemClock(new DateTimeOffset(2026, 12, 21, 12, 0, 0, TimeSpan.Zero));
        using var memory = new MemoryCache(new MemoryCacheOptions { Clock = clock });
        var cache = new ApiInfoCache(memory);
        int requestCount = 0;
        using var http = new HttpClient(new DelegateHandler(_ =>
        {
            int count = Interlocked.Increment(ref requestCount);
            return ApiInfoResponse(count == 1 ? ["Catalog", "Orders"] : ["Catalog", "Orders", "Reporting"]);
        }))
        {
            BaseAddress = new Uri("https://sales.test")
        };

        var client = PublicClient(http, cache);

        ApiInfoDto? initial = await client.GetApiInfoAsync(CancellationToken.None);
        Assert.NotNull(initial);
        Assert.Equal(["Catalog", "Orders"], initial.Modules);
        Assert.Equal(1, Volatile.Read(ref requestCount));

        clock.UtcNow = clock.UtcNow.Add(ApiInfoCache.Duration - TimeSpan.FromSeconds(1));
        ApiInfoDto? beforeExpiry = await client.GetApiInfoAsync(CancellationToken.None);
        Assert.Same(initial, beforeExpiry);
        Assert.Equal(1, Volatile.Read(ref requestCount));

        clock.UtcNow = clock.UtcNow.AddSeconds(2);
        ApiInfoDto? afterExpiry = await client.GetApiInfoAsync(CancellationToken.None);
        Assert.NotNull(afterExpiry);
        Assert.Equal(["Catalog", "Orders", "Reporting"], afterExpiry.Modules);
        Assert.Equal(2, Volatile.Read(ref requestCount));

        ApiInfoDto? cachedAfterRefresh = await client.GetApiInfoAsync(CancellationToken.None);
        Assert.Same(afterExpiry, cachedAfterRefresh);
        Assert.Equal(2, Volatile.Read(ref requestCount));
    }

    [Fact]
    public async Task Should_CoalesceConcurrentApiInfoMissesIntoSingleRequest_When_CacheIsShared()
    {
        int requestCount = 0;
        var requestStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseResponse = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var memory = new MemoryCache(new MemoryCacheOptions());
        var cache = new ApiInfoCache(memory);
        using var http = new HttpClient(new AsyncDelegateHandler(async (_, cancellationToken) =>
        {
            Interlocked.Increment(ref requestCount);
            requestStarted.TrySetResult();
            await releaseResponse.Task.WaitAsync(cancellationToken);
            return ApiInfoResponse(["Catalog", "Orders"]);
        }))
        {
            BaseAddress = new Uri("https://sales.test")
        };

        Task<ApiInfoDto?>[] calls = Enumerable.Range(0, 8)
            .Select(_ => PublicClient(http, cache).GetApiInfoAsync(CancellationToken.None))
            .ToArray();

        await requestStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        releaseResponse.TrySetResult();

        ApiInfoDto?[] results = await Task.WhenAll(calls);

        Assert.Equal(1, Volatile.Read(ref requestCount));
        Assert.All(results, result =>
        {
            Assert.NotNull(result);
            Assert.Same(results[0], result);
            Assert.Equal(["Catalog", "Orders"], result.Modules);
        });
    }

    [Fact]
    public async Task Should_ShareOneFailedApiInfoRequest_When_CallersWaitTogether()
    {
        int requestCount = 0;
        var releaseResponse = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var memory = new MemoryCache(new MemoryCacheOptions());
        var cache = new ApiInfoCache(memory);
        using var http = new HttpClient(new AsyncDelegateHandler(async (_, cancellationToken) =>
        {
            Interlocked.Increment(ref requestCount);
            await releaseResponse.Task.WaitAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        }))
        {
            BaseAddress = new Uri("https://sales.test")
        };

        Task<ApiInfoDto?>[] calls = Enumerable.Range(0, 8)
            .Select(_ => PublicClient(http, cache).GetApiInfoAsync(CancellationToken.None))
            .ToArray();
        releaseResponse.SetResult();

        Assert.All(await Task.WhenAll(calls), Assert.Null);
        Assert.Equal(1, Volatile.Read(ref requestCount));
    }

    [Fact]
    public async Task Should_KeepSharedApiInfoRequestForOthers_When_FirstCallerLeaves()
    {
        var releaseResponse = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var memory = new MemoryCache(new MemoryCacheOptions());
        var cache = new ApiInfoCache(memory);
        using var http = new HttpClient(new AsyncDelegateHandler(async (_, cancellationToken) =>
        {
            await releaseResponse.Task.WaitAsync(cancellationToken);
            return ApiInfoResponse(["Catalog"]);
        }))
        {
            BaseAddress = new Uri("https://sales.test")
        };
        using var leaving = new CancellationTokenSource();
        Task<ApiInfoDto?> first = PublicClient(http, cache).GetApiInfoAsync(leaving.Token);
        Task<ApiInfoDto?> second = PublicClient(http, cache).GetApiInfoAsync(CancellationToken.None);

        await leaving.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        releaseResponse.SetResult();

        Assert.Equal(["Catalog"], (await second)!.Modules);
    }

    [Theory]
    [InlineData("unreachable")]
    [InlineData("timeout")]
    [InlineData("status")]
    [InlineData("null")]
    [InlineData("malformed")]
    public async Task Should_NotCacheFailedOrNullApiInfoAndRecoverImmediately_When_ApiRecovers(string failure)
    {
        int requestCount = 0;
        using var memory = new MemoryCache(new MemoryCacheOptions());
        var cache = new ApiInfoCache(memory);
        using var http = new HttpClient(new DelegateHandler(_ =>
        {
            if (Interlocked.Increment(ref requestCount) == 1)
            {
                return failure switch
                {
                    "unreachable" => throw new HttpRequestException(),
                    "timeout" => throw new TaskCanceledException(),
                    "status" => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable),
                    "malformed" => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{", Encoding.UTF8, "application/json") },
                    _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("null", Encoding.UTF8, "application/json") }
                };
            }

            return ApiInfoResponse(["Catalog", "Orders"]);
        }))
        {
            BaseAddress = new Uri("https://sales.test")
        };

        var client = PublicClient(http, cache);

        Assert.Null(await client.GetApiInfoAsync(CancellationToken.None));
        Assert.Equal(1, Volatile.Read(ref requestCount));

        ApiInfoDto? recovered = await client.GetApiInfoAsync(CancellationToken.None);
        Assert.NotNull(recovered);
        Assert.Equal(["Catalog", "Orders"], recovered.Modules);
        Assert.Equal(2, Volatile.Read(ref requestCount));

        ApiInfoDto? cached = await client.GetApiInfoAsync(CancellationToken.None);
        Assert.Same(recovered, cached);
        Assert.Equal(2, Volatile.Read(ref requestCount));
    }

    [Fact]
    public async Task Should_KeepApiInfoApart_When_CachesAreDistinct()
    {
        int requestCount = 0;
        using var memoryA = new MemoryCache(new MemoryCacheOptions());
        var cacheA = new ApiInfoCache(memoryA);
        using var memoryB = new MemoryCache(new MemoryCacheOptions());
        var cacheB = new ApiInfoCache(memoryB);
        using var http = new HttpClient(new DelegateHandler(_ =>
        {
            Interlocked.Increment(ref requestCount);
            return ApiInfoResponse(["Catalog", "Orders"]);
        }))
        {
            BaseAddress = new Uri("https://sales.test")
        };

        ApiInfoDto? firstA = await PublicClient(http, cacheA).GetApiInfoAsync(CancellationToken.None);
        ApiInfoDto? firstB = await PublicClient(http, cacheB).GetApiInfoAsync(CancellationToken.None);
        ApiInfoDto? secondA = await PublicClient(http, cacheA).GetApiInfoAsync(CancellationToken.None);
        ApiInfoDto? secondB = await PublicClient(http, cacheB).GetApiInfoAsync(CancellationToken.None);

        Assert.NotNull(firstA);
        Assert.NotNull(firstB);
        Assert.Same(firstA, secondA);
        Assert.Same(firstB, secondB);
        Assert.NotSame(firstA, firstB);
        Assert.Equal(2, Volatile.Read(ref requestCount));
    }

    [Fact]
    public async Task Should_OmitAfterWhenNullAndEncodeWhenProvided_When_GetAfterAsync()
    {
        List<string?> capturedUris = [];
        using var http = new HttpClient(new DelegateHandler(request =>
        {
            capturedUris.Add(request.RequestUri?.PathAndQuery);
            return JsonResponse("""{"items":[],"next":null}""");
        }))
        {
            BaseAddress = new Uri("https://sales.test")
        };

        HeadOfficeCustomerClient client = CustomerClient(http);

        ApiCallResult<CustomerListDto> withoutAfter = await client.GetCustomersAsync(after: null, CancellationToken.None);
        ApiCallResult<CustomerListDto> withAfter = await client.GetCustomersAsync(after: "Acme & Sons+1", CancellationToken.None);

        Assert.True(withoutAfter.Succeeded);
        Assert.True(withAfter.Succeeded);
        Assert.Equal(
            [
                "/api/v1/staff/head-office/customers",
                "/api/v1/staff/head-office/customers?after=Acme%20%26%20Sons%2B1"
            ],
            capturedUris);
    }

    [Fact]
    public async Task Should_SendBodylessPut_When_LinkContactAsync()
    {
        HttpMethod? method = null;
        string? pathAndQuery = null;
        bool hadContent = true;
        using var http = new HttpClient(new DelegateHandler(request =>
        {
            method = request.Method;
            pathAndQuery = request.RequestUri?.PathAndQuery;
            hadContent = request.Content is not null;
            return JsonResponse("""{"id":34,"name":"Pat"}""");
        }))
        {
            BaseAddress = new Uri("https://sales.test")
        };

        ApiCallResult<ContactDto> result = await CustomerClient(http).LinkContactAsync(7, 12, 34, CancellationToken.None);

        Assert.True(result.Succeeded);
        Assert.Equal(HttpMethod.Put, method);
        Assert.Equal("/api/v1/staff/head-office/customers/7/locations/12/contacts/34", pathAndQuery);
        Assert.False(hadContent);
        Assert.Equal(34, result.Value!.Id);
    }

    [Theory]
    [InlineData(true, null)]
    [InlineData(false, null)]
    [InlineData(false, 35)]
    public async Task Should_SendJsonPut_When_SetContactActiveAsync(bool isActive, int? newMainContactId)
    {
        (HttpMethod? Method, string? Path, string? Body) captured = default;
        using var http = new HttpClient(new AsyncDelegateHandler(async (request, cancellationToken) =>
        {
            captured = (request.Method, request.RequestUri?.PathAndQuery,
                await request.Content!.ReadAsStringAsync(cancellationToken));
            return JsonResponse("""{"contact":{"id":34,"name":"Pat"},"newMainContact":null,"needReplacement":[]}""");
        }))
        {
            BaseAddress = new Uri("https://sales.test")
        };

        ApiCallResult<ContactActiveChangeDto> result = await CustomerClient(http)
            .SetContactActiveAsync(7, 12, 34, isActive, newMainContactId, CancellationToken.None);

        Assert.True(result.Succeeded);
        Assert.Equal(HttpMethod.Put, captured.Method);
        Assert.Equal("/api/v1/staff/head-office/customers/7/locations/12/contacts/34/active", captured.Path);
        using JsonDocument body = JsonDocument.Parse(captured.Body!);
        Assert.Equal(isActive, body.RootElement.GetProperty("isActive").GetBoolean());
        Assert.Equal(newMainContactId, body.RootElement.GetProperty("newMainContactId").Deserialize<int?>());
    }

    [Theory]
    [InlineData(0, "Pat is now inactive at every location they are linked to.")]
    [InlineData(1, " A new main contact is needed at Shop 1, Arklow, Wicklow.")]
    [InlineData(5, "Shop 4, Arklow, Wicklow; Shop 5, Arklow, Wicklow.")]
    [InlineData(7, "Shop 5, Arklow, Wicklow; and 2 more.")]
    public void Should_NameUpToFiveLocations_When_DescribingWhereAReplacementIsNeeded(int count, string ending)
    {
        var town = new TownDto(1, "Arklow", "Wicklow", "Leinster");
        LocationDto[] places =
            [.. Enumerable.Range(1, count).Select(number => new LocationDto(number, $"Shop {number}", town))];

        Assert.EndsWith(ending, new ContactActiveChangeDto(new ContactDto(34, "Pat"), null, places).InactiveText);
    }

    [Fact]
    public async Task Should_SendJsonPut_When_ReplaceMainContactAsyncAndChangeBasePriceAsync()
    {
        List<(HttpMethod Method, string? Path, string? Body)> captured = [];
        Guid productId = Guid.Parse("11111111-1111-1111-1111-111111111101");
        using var http = new HttpClient(new AsyncDelegateHandler(async (request, cancellationToken) =>
        {
            string? body = request.Content is null
                ? null
                : await request.Content.ReadAsStringAsync(cancellationToken);
            captured.Add((request.Method, request.RequestUri?.PathAndQuery, body));
            return request.RequestUri!.AbsolutePath.EndsWith("/main-contact", StringComparison.Ordinal)
                ? JsonResponse("""{"id":5,"name":"Alex"}""")
                : JsonResponse(
                    """{"id":"11111111-1111-1111-1111-111111111101","sku":"SKU-1","name":"Widget","unitPrice":19.50,"measure":{"unit":"Each","minimum":1,"step":1}}""");
        }))
        {
            BaseAddress = new Uri("https://sales.test")
        };

        ApiCallResult<ContactDto> mainContact = await CustomerClient(http)
            .ReplaceMainContactAsync(7, 12, contactId: 5, replacesContactId: 3, CancellationToken.None);
        ApiCallResult<CatalogItemDto> priceChange = await CatalogClient(http)
            .ChangeBasePriceAsync(productId, price: 19.50m, replacesPrice: 15.00m, CancellationToken.None);

        Assert.True(mainContact.Succeeded);
        Assert.True(priceChange.Succeeded);
        Assert.Equal(2, captured.Count);

        Assert.Equal(HttpMethod.Put, captured[0].Method);
        Assert.Equal("/api/v1/staff/head-office/customers/7/locations/12/main-contact", captured[0].Path);
        using (JsonDocument doc = JsonDocument.Parse(captured[0].Body!))
        {
            Assert.Equal(5, doc.RootElement.GetProperty("contactId").GetInt32());
            Assert.Equal(3, doc.RootElement.GetProperty("replacesContactId").GetInt32());
        }

        Assert.Equal(HttpMethod.Put, captured[1].Method);
        Assert.Equal($"/api/v1/staff/head-office/products/{productId}/base-price", captured[1].Path);
        using (JsonDocument doc = JsonDocument.Parse(captured[1].Body!))
        {
            Assert.Equal(19.50m, doc.RootElement.GetProperty("price").GetDecimal());
            Assert.Equal(15.00m, doc.RootElement.GetProperty("replacesPrice").GetDecimal());
        }
    }

    [Fact]
    public async Task Should_PreserveCustomFailureAndEmptyResponseMessages_When_CreateOrderAsync()
    {
        using var failureHttp = new HttpClient(new DelegateHandler(_ => new HttpResponseMessage(HttpStatusCode.UnprocessableEntity)))
        {
            BaseAddress = new Uri("https://sales.test")
        };
        using var emptyHttp = new HttpClient(new DelegateHandler(_ => JsonResponse("null")))
        {
            BaseAddress = new Uri("https://sales.test")
        };

        var request = new CreateOrderDto(Guid.NewGuid(), 2);
        ApiCallResult<OrderDto> failed = await AuthorizedClient(failureHttp).CreateOrderAsync(request, CancellationToken.None);
        ApiCallResult<OrderDto> empty = await AuthorizedClient(emptyHttp).CreateOrderAsync(request, CancellationToken.None);

        Assert.False(failed.Succeeded);
        Assert.Equal("Could not place order (HTTP 422).", failed.ErrorMessage);

        Assert.False(empty.Succeeded);
        Assert.Null(empty.Value);
        Assert.Equal("Sales.Api returned an empty order response.", empty.ErrorMessage);
    }

    [Fact]
    public async Task Should_ValidateGeographyLevelAndForwardRoutesAndStaffRoles_When_HeadOfficeDomainClients()
    {
        List<(HttpMethod Method, string? Path)> captured = [];
        using var http = new HttpClient(new DelegateHandler(request =>
        {
            captured.Add((request.Method, request.RequestUri?.PathAndQuery));
            HttpResponseMessage response = request.RequestUri!.AbsolutePath switch
            {
                "/api/v1/staff/head-office/geography" => JsonResponse("""{"region":null,"county":null,"items":[],"next":null}"""),
                "/api/v1/staff/head-office/geography/towns" => JsonResponse("""{"items":[],"hasMore":false}"""),
                "/api/v1/staff/head-office/customers/9" => JsonResponse(
                    """{"customer":{"id":9,"name":"Acme"},"locations":[],"next":null}"""),
                "/api/v1/staff/head-office/categories/4" => JsonResponse(
                    """{"path":[],"productsBeneath":0,"productsHere":0,"subcategories":[],"products":[],"next":null,"isArchived":false,"isParentArchived":false}"""),
                _ => JsonResponse("""{"items":[],"hasMore":false}""")
            };
            response.Headers.Add(StaffRoles.HeaderName, "Head Office, Sales Manager");
            return response;
        }))
        {
            BaseAddress = new Uri("https://sales.test")
        };

        HeadOfficeGeographyClient geography = GeographyClient(http);
        HeadOfficeCustomerClient customers = CustomerClient(http);
        HeadOfficeCatalogClient catalog = CatalogClient(http);

        ArgumentException invalid = await Assert.ThrowsAsync<ArgumentException>(() =>
            geography.AddPlaceAsync("Cork", regionId: null, countyId: 3, CancellationToken.None));
        Assert.Equal("countyId", invalid.ParamName);

        var httpContext = new DefaultHttpContext();
        var model = new GeographyModel(geography)
        {
            PageContext = new PageContext
            {
                HttpContext = httpContext,
                ActionDescriptor = new CompiledPageActionDescriptor { ViewEnginePath = "/Staff/HeadOffice/Geography" }
            }
        };
        Assert.IsType<PageResult>(await model.OnGetAsync(CancellationToken.None));
        Assert.Contains(httpContext.Features, feature => feature.Key.Name == "StaffNavigation");

        ApiCallResult<TownMatchesDto> towns = await geography.FindTownsAsync("Gal way", CancellationToken.None);
        ApiCallResult<CustomerDetailsDto> customer = await customers.GetCustomerAsync(9, afterLocationId: 15, CancellationToken.None);
        ApiCallResult<CategoryPageDto> category = await catalog.GetCategoryAsync(4, afterSku: "SKU-9", CancellationToken.None);
        ApiCallResult<CategoryMatchesDto> categories = await catalog.SearchCategoriesAsync("Tools", CancellationToken.None, includeArchived: true);

        Assert.True(towns.Succeeded);
        Assert.True(customer.Succeeded);
        Assert.True(category.Succeeded);
        Assert.True(categories.Succeeded);
        Assert.Equal(
            [
                (HttpMethod.Get, "/api/v1/staff/head-office/geography"),
                (HttpMethod.Get, "/api/v1/staff/head-office/geography/towns?startsWith=Gal%20way"),
                (HttpMethod.Get, "/api/v1/staff/head-office/customers/9?after=15"),
                (HttpMethod.Get, "/api/v1/staff/head-office/categories/4?after=SKU-9"),
                (HttpMethod.Get, "/api/v1/staff/head-office/categories/search?name=Tools&includeArchived=true")
            ],
            captured);
    }

    private static SalesPublicApiClient PublicClient(HttpClient http, ApiInfoCache? cache = null) =>
        new(http, NullLogger<SalesPublicApiClient>.Instance, cache ?? NewCache());

    private static ApiInfoCache NewCache() => new(new MemoryCache(new MemoryCacheOptions()));

    private static SalesAuthorizedApiClient AuthorizedClient(HttpClient http) =>
        new(http, NullLogger<SalesAuthorizedApiClient>.Instance);

    private static HeadOfficeGeographyClient GeographyClient(HttpClient http) =>
        new(http, NullLogger<HeadOfficeGeographyClient>.Instance);

    private static HeadOfficeCustomerClient CustomerClient(HttpClient http) =>
        new(http, NullLogger<HeadOfficeCustomerClient>.Instance);

    private static HeadOfficeCatalogClient CatalogClient(HttpClient http) =>
        new(http, NullLogger<HeadOfficeCatalogClient>.Instance);

    private static HttpResponseMessage JsonResponse(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static HttpResponseMessage ApiInfoResponse(string[] modules)
    {
        string modulesJson = string.Join(",", modules.Select(m => $"\"{m}\""));
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(
                $$"""{"service":"Sales.Api","architecture":"modular-monolith","modules":[{{modulesJson}}],"serverTimeUtc":"2026-12-21T12:00:00Z"}""",
                Encoding.UTF8,
                "application/json")
        };
    }

    private sealed class FakeSystemClock(DateTimeOffset utcNow) : ISystemClock
    {
        public DateTimeOffset UtcNow { get; set; } = utcNow;
    }

    private sealed class AsyncDelegateHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            responder(request, cancellationToken);
    }

    private static HttpClient Client(string failure) => new(new Handler(failure)) { BaseAddress = new Uri("https://sales.test") };

    private sealed class CancellationHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromCanceled<HttpResponseMessage>(cancellationToken);
    }

    private sealed class DelegateHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }

    private sealed class Handler(string failure) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            failure switch
            {
                "unreachable" => throw new HttpRequestException(),
                "timeout" => throw new TaskCanceledException(),
                "status" => Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)),
                "malformed" => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{") }),
                _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("null") })
            };
    }
}
