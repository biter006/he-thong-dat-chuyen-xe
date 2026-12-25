using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Channels;

var api = Environment.GetEnvironmentVariable("RIDE_API_URL") ?? "http://localhost:5050";
var hub = Environment.GetEnvironmentVariable("RIDE_HUB_URL") ?? "http://localhost:5051/hubs/trips";
var adminEmail = Environment.GetEnvironmentVariable("RIDE_ADMIN_EMAIL") ?? "admin@ridebooking.local";
var adminPassword = Environment.GetEnvironmentVariable("RIDE_ADMIN_PASSWORD") ?? "DemoAdmin-Change-Me";
var suffix = Guid.NewGuid().ToString("N")[..10];
const string password = "Smoke-Password-123!";

try
{
    using var anonymous = new Actor(api);
    using var admin = new Actor(api);
    using var passenger = new Actor(api);
    using var other = new Actor(api);
    await anonymous.Expect(HttpMethod.Get, "/health", HttpStatusCode.OK);
    await anonymous.Expect(HttpMethod.Get, "/drivers/available", HttpStatusCode.Unauthorized);
    await admin.Call(HttpMethod.Post, "/auth/login", new { email = adminEmail, password = adminPassword });
    var account = await passenger.Call(HttpMethod.Post, "/auth/register",
        new { name = "Hành khách kiểm tra", email = $"passenger-{suffix}@example.test", password });
    var second = await other.Call(HttpMethod.Post, "/auth/register",
        new { name = "Hành khách khác", email = $"other-{suffix}@example.test", password });
    var passengerId = account["passengerId"]!.GetValue<long>();
    var otherId = second["passengerId"]!.GetValue<long>();
    await other.Expect(HttpMethod.Get, $"/users/{passengerId}/trips", HttpStatusCode.Forbidden);
    await passenger.Expect(HttpMethod.Get, "/trips", HttpStatusCode.Forbidden);
    await admin.Call(HttpMethod.Patch, $"/passengers/{passengerId}", new { segment = "VIP" });
    var today = DateTimeOffset.UtcNow.AddHours(7).ToString("yyyy-MM-dd");
    var expires = DateTimeOffset.UtcNow.AddDays(30).ToString("yyyy-MM-dd");
    var code = "TEST-" + suffix.ToUpperInvariant();
    await admin.Call(HttpMethod.Put, "/promotions/" + code, new { percent = 10, expires, active = true });
    var pickup = "Điểm đi " + suffix;
    var destination = "Điểm đến " + suffix;
    await admin.Call(HttpMethod.Post, "/routes", new { name = "Tuyến " + suffix, pickup, destination,
        stops = "Trạm A", schedule = "08:00", fixedFare = 100000 });
    var quote = await passenger.Call(HttpMethod.Post, "/fare/quote", new {
        userId = passengerId, pickup, destination, distanceKm = 5, promoCode = code });
    if (quote["fare"]!.GetValue<long>() != 85000) throw new Exception("Cước tuyến hoặc giảm giá sai.");
    Console.WriteLine("PASS đăng ký, đăng nhập và phân quyền");

    var driver = await admin.Call(HttpMethod.Post, "/drivers",
        new { name = "Tài xế kiểm tra " + suffix, phone = "0900000000", licenseNumber = "TEST-" + suffix, licenseExpiry = "2030-12-31" });
    var vehicle = await admin.Call(HttpMethod.Post, "/vehicles",
        new { plate = "TEST-" + suffix, model = "Xe kiểm tra", seats = 5 });
    await admin.Call(HttpMethod.Put, $"/drivers/{driver["id"]}/vehicle", new { vehicleId = vehicle["id"]!.GetValue<long>() });
    var driverId = driver["id"]!.GetValue<long>();
    await admin.Call(HttpMethod.Patch, $"/vehicles/{vehicle["id"]}/maintenance", new { date = expires });
    var shift = await admin.Call(HttpMethod.Post, $"/drivers/{driverId}/shifts", new { date = today, start = "08:00", end = "16:00" });
    await admin.Call(HttpMethod.Patch, $"/shifts/{shift["id"]}/attendance", new { checkIn = true });
    await admin.Call(HttpMethod.Patch, $"/shifts/{shift["id"]}/attendance", new { checkIn = false });
    await admin.Call(HttpMethod.Post, $"/drivers/{driverId}/feedback", new { kind = "Rating", rating = 5, note = "Kiểm tra" });
    await admin.Call(HttpMethod.Put, $"/drivers/{driverId}/location", new { latitude = 21.59, longitude = 105.85 });
    var available = await admin.Call(HttpMethod.Get, "/drivers/available");
    if (available.AsArray().Count == 0) throw new Exception("Không có tài xế khả dụng.");
    Console.WriteLine("PASS tạo tài xế, xe và gán xe");

    await using var passengerHub = await SignalRProbe.Connect(passenger, hub);
    await passengerHub.Invoke("JoinUser", [passengerId]);
    await passengerHub.Invoke("JoinUser", [otherId], expectError: true);
    await using var adminHub = await SignalRProbe.Connect(admin, hub);
    await adminHub.Invoke("JoinOperations", []);
    var trip = await passenger.Call(HttpMethod.Post, "/trips",
        new { userId = passengerId, pickup, destination, distanceKm = 5, promoCode = code });
    var tripId = trip["id"]!.GetValue<long>();
    await passengerHub.WaitForTrip(tripId, "Matched");
    await adminHub.WaitForTrip(tripId, "Matched");
    var matched = await passenger.Call(HttpMethod.Get, $"/trips/{tripId}");
    if (matched["status"]!.GetValue<string>() != "Matched" || matched["driverId"] is null)
        throw new Exception("Chuyến chưa được ghép tài xế.");
    await other.Expect(HttpMethod.Get, $"/trips/{tripId}", HttpStatusCode.Forbidden);
    await admin.Expect(HttpMethod.Patch, $"/trips/{tripId}/status", HttpStatusCode.Conflict, new { status = "Completed" });
    await admin.Call(HttpMethod.Patch, $"/trips/{tripId}/status", new { status = "InProgress" });
    await passengerHub.WaitForTrip(tripId, "InProgress");
    await admin.Call(HttpMethod.Patch, $"/trips/{tripId}/status", new { status = "Completed" });
    await passengerHub.WaitForTrip(tripId, "Completed");
    await admin.Call(HttpMethod.Patch, $"/trips/{tripId}/payment", new { method = "Cash" });
    await admin.Call(HttpMethod.Post, "/expenses", new { category = "Fuel", amount = 10000, date = today, note = "Kiểm tra " + suffix });
    var finance = await admin.Call(HttpMethod.Get, $"/reports/finance?from={today}&to={today}");
    if (finance["revenue"]!.GetValue<long>() < 85000) throw new Exception("Báo cáo thiếu doanh thu.");
    await admin.Call(HttpMethod.Get, "/operations/dashboard");
    await admin.Call(HttpMethod.Get, "/operations/fleet");
    var matchedDriver = matched["driverId"]!.GetValue<long>();
    var commission = 85000 * finance["commissionPercent"]!.GetValue<int>() / 100;
    if (commission > 0)
        await admin.Call(HttpMethod.Post, $"/drivers/{matchedDriver}/payouts", new { amount = commission, note = "Đối soát " + suffix });
    var cancelled = await passenger.Call(HttpMethod.Post, "/trips",
        new { userId = passengerId, pickup = "Điểm A", destination = "Điểm B", distanceKm = 2 });
    await admin.Call(HttpMethod.Patch, $"/trips/{cancelled["id"]}/status", new { status = "Cancelled" });
    var history = await passenger.Call(HttpMethod.Get, $"/users/{passengerId}/trips");
    if (!history.AsArray().Any(item => item!["id"]!.GetValue<long>() == tripId))
        throw new Exception("Lịch sử không chứa chuyến vừa tạo.");
    Console.WriteLine("PASS RabbitMQ, SignalR, trạng thái, lịch sử, cước và báo cáo");
    Console.WriteLine("Tất cả kiểm tra hoàn tất. Mã chuyến " + tripId);
}
catch (Exception exception)
{
    Console.Error.WriteLine("FAIL " + exception.Message);
    Environment.ExitCode = 1;
}

sealed class Actor : IDisposable
{
    public CookieContainer Cookies { get; } = new();
    public HttpClient Http { get; }
    public Actor(string address)
    {
        Http = new HttpClient(new HttpClientHandler { CookieContainer = Cookies, AllowAutoRedirect = false })
        {
            BaseAddress = new Uri(address),
            Timeout = TimeSpan.FromSeconds(20)
        };
    }

    public async Task<JsonNode> Call(HttpMethod method, string path, object? body = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null) request.Content = JsonContent.Create(body);
        using var response = await Http.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        if (!response.IsSuccessStatusCode)
            throw new Exception($"{method} {path} trả {(int)response.StatusCode} {text}");
        return string.IsNullOrWhiteSpace(text) ? new JsonObject() : JsonNode.Parse(text)!;
    }

    public async Task Expect(HttpMethod method, string path, HttpStatusCode expected, object? body = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null) request.Content = JsonContent.Create(body);
        using var response = await Http.SendAsync(request);
        if (response.StatusCode != expected)
            throw new Exception($"{method} {path} trả {(int)response.StatusCode}, cần {(int)expected}.");
    }
    public void Dispose() => Http.Dispose();
}

sealed class SignalRProbe : IAsyncDisposable
{
    private readonly ClientWebSocket socket = new();
    private readonly Channel<JsonObject> events = Channel.CreateUnbounded<JsonObject>();
    private readonly CancellationTokenSource stop = new();
    private Task? reader;
    private int invocation;

    public static async Task<SignalRProbe> Connect(Actor actor, string hub)
    {
        var probe = new SignalRProbe();
        try
        {
            using var response = await actor.Http.PostAsync(hub + "/negotiate?negotiateVersion=1", null);
            response.EnsureSuccessStatusCode();
            var negotiation = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
            var token = Uri.EscapeDataString(negotiation["connectionToken"]!.GetValue<string>());
            var uri = new UriBuilder(hub) { Scheme = hub.StartsWith("https:") ? "wss" : "ws", Query = "id=" + token };
            probe.socket.Options.Cookies = actor.Cookies;
            await probe.socket.ConnectAsync(uri.Uri, CancellationToken.None);
            await probe.Send("{\"protocol\":\"json\",\"version\":1}");
            var handshake = await probe.ReadFrames(CancellationToken.None);
            if (!handshake.Any(frame => frame.Count == 0)) throw new Exception("SignalR handshake thất bại.");
            return probe;
        }
        catch { probe.socket.Dispose(); probe.stop.Dispose(); throw; }
    }

    public async Task Invoke(string target, object[] arguments, bool expectError = false)
    {
        var id = (++invocation).ToString();
        await Send(System.Text.Json.JsonSerializer.Serialize(new { type = 1, invocationId = id, target, arguments }));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (true)
        {
            foreach (var frame in await ReadFrames(timeout.Token))
            {
                if (frame["type"]?.GetValue<int>() == 3 && frame["invocationId"]?.GetValue<string>() == id)
                {
                    if ((frame["error"] is not null) != expectError)
                        throw new Exception("Kết quả gọi SignalR " + target + " không đúng.");
                    return;
                }
            }
        }
    }

    public async Task WaitForTrip(long tripId, string status)
    {
        reader ??= ReadEvents();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            await foreach (var item in events.Reader.ReadAllAsync(timeout.Token))
                if (item["tripId"]?.GetValue<long>() == tripId && item["status"]?.GetValue<string>() == status) return;
        }
        catch (OperationCanceledException) { }
        throw new Exception($"Không nhận SignalR cho chuyến {tripId}, trạng thái {status}.");
    }

    private async Task ReadEvents()
    {
        try
        {
            while (!stop.IsCancellationRequested)
                foreach (var frame in await ReadFrames(stop.Token))
                    if (frame["type"]?.GetValue<int>() == 1 && frame["target"]?.GetValue<string>() == "TripChanged")
                        await events.Writer.WriteAsync(frame["arguments"]![0]!.AsObject(), stop.Token);
        }
        catch (Exception exception) { events.Writer.TryComplete(exception); }
    }

    private Task Send(string message) =>
        socket.SendAsync(new ArraySegment<byte>(Encoding.UTF8.GetBytes(message + '\u001e')), WebSocketMessageType.Text, true, stop.Token);

    private async Task<List<JsonObject>> ReadFrames(CancellationToken token)
    {
        using var message = new MemoryStream();
        var buffer = new byte[8192];
        WebSocketReceiveResult result;
        do
        {
            result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), token);
            if (result.MessageType == WebSocketMessageType.Close) throw new Exception("SignalR đã đóng kết nối.");
            message.Write(buffer, 0, result.Count);
        } while (!result.EndOfMessage);
        return Encoding.UTF8.GetString(message.ToArray()).Split('\u001e', StringSplitOptions.RemoveEmptyEntries)
            .Select(text => JsonNode.Parse(text)!.AsObject()).ToList();
    }

    public async ValueTask DisposeAsync()
    {
        stop.Cancel();
        socket.Abort();
        if (reader is not null) await reader;
        socket.Dispose();
        stop.Dispose();
    }
}
