# UC-10 Mapbox Element Log Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Ghi một dòng log cho mỗi request Matrix mà backend gửi tới Mapbox, để đo được số element theo từng thao tác.

**Architecture:** Toàn bộ thay đổi nằm trong `MapboxRouteDurationProvider`, nơi duy nhất gửi request Matrix. Logger và
`IHttpContextAccessor` được thêm thành tham số tùy chọn của constructor, nên code và test đang dựng provider với 2 tham
số vẫn biên dịch; DI (typed `HttpClient`) tự truyền vào.

**Tech Stack:** .NET 10, `Microsoft.Extensions.Logging`, ASP.NET Core `IHttpContextAccessor`, xUnit, FluentAssertions.

**Spec:** `specs/UC-10-mapbox-element-log-spec.md` (duyệt 13/12/2026)

## Global Constraints

- Câu log bắt đầu bằng `Mapbox matrix call`, mức `Information`.
- `Elements` = số điểm của request đó bình phương.
- Không ghi token, URL, tọa độ, tên địa điểm, thông tin người dùng, hay đường dẫn thật của request.
- Kết quả xếp lịch, timeout, loại lỗi trả ra giữ nguyên. Lỗi khi lấy thông tin để ghi log không làm hỏng request.
- Không migration, không đổi contract API, không đổi `DependencyInjection.cs` nếu test DI đã qua.
- File `.cs` dùng LF, không có dòng trống cuối file.
- Commit cục bộ sau mỗi task, không thêm dòng ghi công; **push và mở PR phải hỏi trước**.

## Review Focus

1. Người gọi đã hủy trước khi gửi: không có request nên không ghi dòng nào.
2. Ma trận tách nhiều request, một request lỗi: mỗi request đã gửi vẫn có đúng một dòng.
3. Mapbox trả 200 nhưng nội dung không dùng được: `succeeded=False`.
4. Request không khớp endpoint nào: ghi `unknown`, không ghi đường dẫn thật (có thể chứa id).
5. `HttpContext` đã bị hủy khi đọc: vẫn trả ma trận, dòng log ghi `background`.

---

### Task 1: Ghi số element cho mỗi request

**Files:**
- Modify: `src/TripMate.Infrastructure/Routing/MapboxRouteDurationProvider.cs`
- Test: `tests/TripMate.Infrastructure.UnitTests/Routing/MapboxRouteDurationProviderTests.cs`

**Interfaces:**
- Produces: `MapboxRouteDurationProvider(HttpClient httpClient, IOptions<MapboxRoutingOptions> options, ILogger<MapboxRouteDurationProvider>? logger = null)`
- Produces (test): `CapturingLogger<T> : ILogger<T>` có `ConcurrentQueue<string> Messages`; `CreateLoggingProvider(HttpClient, CapturingLogger<MapboxRouteDurationProvider>)`; `const string TwoPointReply`

- [ ] **Step 1: Lấy baseline**

Run: `dotnet test tests/TripMate.Infrastructure.UnitTests`
Expected: PASS (1502 pass, 5 skip)

- [ ] **Step 2: Viết test (thêm vào file test hiện có, dùng lại `Token`, `ValidPoints`, `Grid`, `CreateClient` và các handler)**

```csharp
private const string TwoPointReply = """
    { "code": "Ok", "durations": [[0, 600], [600, 0]], "distances": [[0, 900], [900, 0]] }
    """;

[Fact]
public async Task GetMatrixAsync_LogsTheElementCountOfTheRequest()
{
    var logger = new CapturingLogger<MapboxRouteDurationProvider>();
    using var handler = new StubHttpMessageHandler(TwoPointReply);
    using var client = CreateClient(handler);

    await CreateLoggingProvider(client, logger).GetMatrixAsync(ValidPoints(), TransportMode.Car, CancellationToken.None);

    logger.Messages.Should().ContainSingle()
        .Which.Should().StartWith("Mapbox matrix call: elements=4 points=2 profile=driving")
        .And.EndWith("succeeded=True");
}

[Fact]
public async Task GetMatrixAsync_LogsOneLinePerRequestOfASplitMatrix()
{
    var logger = new CapturingLogger<MapboxRouteDurationProvider>();
    var points = Grid(42);
    using var handler = new GroundTruthHandler(points);
    using var client = CreateClient(handler);

    await CreateLoggingProvider(client, logger).GetMatrixAsync(points, TransportMode.Car, CancellationToken.None);

    logger.Messages
        .Select(message => int.Parse(message.Split("elements=")[1].Split(' ')[0], CultureInfo.InvariantCulture))
        .Should().BeEquivalentTo([484, 441, 441, 441, 441, 400]);
}

[Theory]
[InlineData(HttpStatusCode.TooManyRequests, "{}")]
[InlineData(HttpStatusCode.OK, """{ "code": "InvalidInput" }""")]
public async Task GetMatrixAsync_WhenTheRequestIsNotUsable_LogsItAsFailed(HttpStatusCode status, string body)
{
    var logger = new CapturingLogger<MapboxRouteDurationProvider>();
    using var handler = new DelegateHttpMessageHandler((_, _) => Task.FromResult(new HttpResponseMessage(status)
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json"),
    }));
    using var client = CreateClient(handler);

    Func<Task> act = () => CreateLoggingProvider(client, logger)
        .GetMatrixAsync(ValidPoints(), TransportMode.Car, CancellationToken.None);

    await act.Should().ThrowAsync<RouteDurationProviderException>();
    logger.Messages.Should().ContainSingle().Which.Should().EndWith("succeeded=False");
}

[Fact]
public async Task GetMatrixAsync_WhenOneChunkFails_LogsEveryRequestThatWasSent()
{
    var logger = new CapturingLogger<MapboxRouteDurationProvider>();
    var sent = 0;
    using var handler = new DelegateHttpMessageHandler((_, _) =>
    {
        Interlocked.Increment(ref sent);
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests));
    });
    using var client = CreateClient(handler);

    Func<Task> act = () => CreateLoggingProvider(client, logger)
        .GetMatrixAsync(Grid(42), TransportMode.Car, CancellationToken.None);

    await act.Should().ThrowAsync<RouteDurationProviderException>();
    logger.Messages.Should().HaveCount(sent);
}

[Fact]
public async Task GetMatrixAsync_WhenTheCallerHasAlreadyCancelled_LogsNothing()
{
    var logger = new CapturingLogger<MapboxRouteDurationProvider>();
    using var handler = new StubHttpMessageHandler(TwoPointReply);
    using var client = CreateClient(handler);

    Func<Task> act = () => CreateLoggingProvider(client, logger)
        .GetMatrixAsync(ValidPoints(), TransportMode.Car, new CancellationToken(canceled: true));

    await act.Should().ThrowAsync<OperationCanceledException>();
    logger.Messages.Should().BeEmpty();
}

[Fact]
public async Task GetMatrixAsync_NeverLogsTheTokenOrTheCoordinates()
{
    var logger = new CapturingLogger<MapboxRouteDurationProvider>();
    var points = ValidPoints();
    using var handler = new StubHttpMessageHandler(TwoPointReply);
    using var client = CreateClient(handler);

    await CreateLoggingProvider(client, logger).GetMatrixAsync(points, TransportMode.Car, CancellationToken.None);

    logger.Messages.Should().NotBeEmpty().And.OnlyContain(message =>
        !message.Contains(Token) && !message.Contains(points[0].Longitude.ToString(CultureInfo.InvariantCulture)));
}
```

- [ ] **Step 3: Chạy để thấy test lỗi**

Run: `dotnet test tests/TripMate.Infrastructure.UnitTests --filter "FullyQualifiedName~MapboxRouteDurationProviderTests"`
Expected: lỗi biên dịch (constructor chưa nhận logger). Thêm riêng tham số logger rồi chạy lại: các test log FAIL vì
`Messages` rỗng.

- [ ] **Step 4: Ghi log trong `FetchAsync`**

`cancellationToken.ThrowIfCancellationRequested()` đặt trước khi gửi. Sau đó bọc phần gửi và đọc response bằng
`try/finally` với cờ `succeeded` (chỉ `true` sau khi payload qua kiểm tra); trong `finally` ghi:

`Mapbox matrix call: elements={Elements} points={Points} profile={Profile} succeeded={Succeeded}`

Không có logger thì dùng `NullLogger<MapboxRouteDurationProvider>.Instance`.

- [ ] **Step 5: Chạy lại**

Run: lệnh ở Step 3
Expected: PASS, gồm cả các test cũ của provider

- [ ] **Step 6: Commit**

```bash
git add specs/UC-10-mapbox-element-log-spec.md plans/UC-10-mapbox-element-log-plan.md src/TripMate.Infrastructure/Routing/MapboxRouteDurationProvider.cs tests/TripMate.Infrastructure.UnitTests/Routing/MapboxRouteDurationProviderTests.cs
git commit -m "feat(routing): log Mapbox matrix elements per request (UC-10)"
```

---

### Task 2: Ghi thao tác và mã request

**Files:**
- Modify: `src/TripMate.Infrastructure/Routing/MapboxRouteDurationProvider.cs`
- Test: `tests/TripMate.Infrastructure.UnitTests/Routing/MapboxRouteDurationProviderTests.cs`
- Test: `tests/TripMate.Infrastructure.UnitTests/Routing/MapboxRoutingDependencyInjectionTests.cs`

**Interfaces:**
- Consumes: `CapturingLogger<T>`, `CreateLoggingProvider`, `TwoPointReply` (Task 1)
- Produces: constructor thêm `IHttpContextAccessor? httpContextAccessor = null`; `private (string Operation, string RequestId) DescribeCaller()`
- Câu log cuối cùng:
  `Mapbox matrix call: elements={Elements} points={Points} profile={Profile} operation={Operation} requestId={RequestId} succeeded={Succeeded}`

| Tình huống | `Operation` | `RequestId` |
| --- | --- | --- |
| Có endpoint | `{Method} {RoutePattern.RawText}` | `TraceIdentifier` |
| Không khớp endpoint | `{Method} unknown` | `TraceIdentifier` |
| Không có `HttpContext`, hoặc đọc nó bị lỗi | `background` | `-` |

- [ ] **Step 1: Viết test**

`CreateLoggingProvider` nhận thêm `IHttpContextAccessor? accessor = null`. Helper `RunAsync(accessor)` dựng client với
`TwoPointReply`, gọi `GetMatrixAsync(ValidPoints(), TransportMode.Car, ...)` và trả về dòng log duy nhất.

```csharp
[Fact]
public async Task GetMatrixAsync_LogsTheRouteTemplateAndRequestIdOfTheCaller()
{
    var context = new DefaultHttpContext { TraceIdentifier = "req-1" };
    context.Request.Method = "PUT";
    context.Request.Path = "/api/v1/itineraries/1662/items";
    context.SetEndpoint(new RouteEndpoint(
        _ => Task.CompletedTask,
        RoutePatternFactory.Parse("api/v1/itineraries/{id:long}/items"),
        0, EndpointMetadataCollection.Empty, "test"));

    var line = await RunAsync(new HttpContextAccessor { HttpContext = context });

    line.Should().Contain("operation=PUT api/v1/itineraries/{id:long}/items requestId=req-1").And.NotContain("1662");
}

[Fact]
public async Task GetMatrixAsync_WithoutAnHttpRequest_LogsBackground() =>
    (await RunAsync(new HttpContextAccessor())).Should().Contain("operation=background requestId=-");

[Fact]
public async Task GetMatrixAsync_WithoutAMatchedEndpoint_NeverLogsThePath()
{
    var context = new DefaultHttpContext { TraceIdentifier = "req-2" };
    context.Request.Method = "GET";
    context.Request.Path = "/api/v1/itineraries/1662";

    var line = await RunAsync(new HttpContextAccessor { HttpContext = context });

    line.Should().Contain("operation=GET unknown requestId=req-2").And.NotContain("1662");
}

[Fact]
public async Task GetMatrixAsync_WhenReadingTheHttpContextFails_StillReturnsTheMatrix() =>
    (await RunAsync(new DisposedContextAccessor())).Should().Contain("operation=background requestId=-");

private sealed class DisposedContextAccessor : IHttpContextAccessor
{
    public HttpContext? HttpContext
    {
        get => throw new ObjectDisposedException(nameof(HttpContext));
        set { }
    }
}
```

Trong `MapboxRoutingDependencyInjectionTests`, ở `TheRealHttpClientPipeline_NeverLogsTheAccessToken`: trước khi gọi, gán
`provider.GetRequiredService<IHttpContextAccessor>().HttpContext = new DefaultHttpContext { TraceIdentifier = "req-di" };`
rồi thêm:

```csharp
logs.Messages.Should().ContainSingle(message => message.StartsWith("Mapbox matrix call: elements=4"))
    .Which.Should().Contain("requestId=req-di");
```

- [ ] **Step 2: Chạy để thấy test lỗi**

Run: `dotnet test tests/TripMate.Infrastructure.UnitTests --filter "FullyQualifiedName~MapboxRout"`
Expected: sau khi thêm riêng tham số constructor, các test mới FAIL vì dòng log chưa có `operation=`

- [ ] **Step 3: Viết `DescribeCaller()` theo bảng trên**

Gọi **một lần** trong `GetMatrixAsync` trước khi tách request rồi truyền xuống `FetchAsync`, để mọi request của cùng
một ma trận có cùng giá trị. `try/catch` chỉ bao việc đọc `HttpContext`.

- [ ] **Step 4: Chạy lại**

Run: lệnh ở Step 2
Expected: PASS

- [ ] **Step 5: Kiểm tra toàn bộ**

Run: `dotnet build TripMate.slnx` rồi `dotnet test TripMate.slnx` (khoảng 17 phút trở lên, chạy nền)
Expected: 0 lỗi build, 0 test fail
Run: `git checkout -- tests/TripMate.Application.UnitTests/Features/Scheduling/Golden` (file do test sinh ra)
Run: `git status --short` — chỉ còn các file của kế hoạch này

- [ ] **Step 6: Commit**

```bash
git add src/TripMate.Infrastructure/Routing/MapboxRouteDurationProvider.cs tests/TripMate.Infrastructure.UnitTests/Routing
git commit -m "feat(routing): record the operation behind each Mapbox matrix call (UC-10)"
```

---

## Sau khi merge: đo trên production

Không phải code, làm sau khi PR được merge và Railway deploy xong.

1. Bằng tài khoản test, chạy lần lượt: preview, tạo lịch, xếp lại; mỗi thao tác một lần với ít điểm và một lần nhiều điểm.
2. Lấy log bằng `railway logs` (service `Capstone_BE`, môi trường `production`), lọc `Mapbox matrix call`.
3. Cộng `elements` theo `requestId`, ghi bảng vào file tiến độ trong `Handoff`, đối chiếu tổng với trang Statistics của Mapbox.