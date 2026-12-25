using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using System.Security.Claims;
using Shared;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddHostedService<OutboxPublisher>();
builder.Services.AddSingleton<IPasswordHasher<LocalAccount>, PasswordHasher<LocalAccount>>();
builder.Services.AddRideSecurity();
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("auth", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 10,
            Window = TimeSpan.FromMinutes(5),
            QueueLimit = 0,
            AutoReplenishment = true
        }));
});
var app = builder.Build();

Store.Init();
var adminEmail = builder.Configuration["ADMIN_EMAIL"]?.Trim();
var adminPassword = builder.Configuration["ADMIN_PASSWORD"];
if (!string.IsNullOrWhiteSpace(adminEmail) && !string.IsNullOrEmpty(adminPassword) && adminPassword.Length >= 12)
{
    var admin = new LocalAccount(0, "Quản trị viên", adminEmail, "", "Admin", "Active");
    Store.EnsureAdmin(adminEmail, new PasswordHasher<LocalAccount>().HashPassword(admin, adminPassword));
}
app.UseDefaultFiles();
app.UseStaticFiles();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();

app.MapGet("/health", () => Results.Ok(new { status = "ok" }));
app.MapGet("/client-config", (IConfiguration config) => Results.Ok(new
{
    hubUrl = config["SIGNALR_PUBLIC_URL"] ?? "http://localhost:5051/hubs/trips"
}));
app.MapAuthEndpoints();
app.MapOperationsEndpoints();
app.MapFleetEndpoints();
app.MapGet("/fare-config", () => Results.Ok(Store.FareConfiguration()));
app.MapGet("/passengers", () => Results.Ok(Store.Passengers())).RequireAuthorization("Operations");
app.MapGet("/drivers", () => Results.Ok(Store.Drivers())).RequireAuthorization("Operations");
app.MapGet("/drivers/available", () => Results.Ok(Store.Drivers().Where(driver => driver.Available)))
    .RequireAuthorization("Operations");
app.MapGet("/drivers/{id:long}", (long id) => Store.GetDriver(id) is { } driver
    ? Results.Ok(driver) : Results.NotFound(new { error = "Không tìm thấy tài xế." })).RequireAuthorization("Operations");
app.MapGet("/vehicles", () => Results.Ok(Store.Vehicles())).RequireAuthorization("Operations");
app.MapGet("/vehicles/{id:long}", (long id) => Store.GetVehicle(id) is { } vehicle
    ? Results.Ok(vehicle) : Results.NotFound(new { error = "Không tìm thấy xe." })).RequireAuthorization("Operations");
app.MapGet("/trips", () => Results.Ok(Store.AllTrips())).RequireAuthorization("Operations");
app.MapPost("/trips", (CreateTrip input, ClaimsPrincipal user) =>
{
    if (input.UserId <= 0 || string.IsNullOrWhiteSpace(input.Pickup) || string.IsNullOrWhiteSpace(input.Destination)
        || input.Pickup.Length > 200 || input.Destination.Length > 200 ||
        !double.IsFinite(input.DistanceKm ?? 0) || input.DistanceKm is < 0 or > 2000 || input.PromoCode?.Length > 40)
    {
        return Results.BadRequest(new { error = "Hãy chọn hành khách và nhập điểm đón, điểm đến (tối đa 200 ký tự)." });
    }

    if (!RideSecurity.CanAccessPassenger(user, input.UserId))
        return Results.Forbid();
    if (!Store.PassengerExists(input.UserId))
        return Results.NotFound(new { error = "Không tìm thấy hành khách." });

    var result = Store.Create(input.UserId, input.Pickup.Trim(), input.Destination.Trim(), input.DistanceKm ?? 0, input.PromoCode);
    return result.Value is null ? Results.BadRequest(new { error = result.Error })
        : Results.Created($"/trips/{result.Value.Id}", result.Value);
}).RequireAuthorization();
app.MapGet("/trips/{id:long}", (long id, ClaimsPrincipal user) =>
{
    var trip = Store.Get(id);
    if (trip is null) return Results.NotFound(new { error = "Không tìm thấy chuyến xe." });
    return RideSecurity.CanAccessPassenger(user, trip.UserId) ? Results.Ok(trip) : Results.Forbid();
}).RequireAuthorization();
app.MapGet("/users/{userId:long}/trips", (long userId, ClaimsPrincipal user) =>
{
    if (!RideSecurity.CanAccessPassenger(user, userId)) return Results.Forbid();
    return !Store.PassengerExists(userId)
        ? Results.NotFound(new { error = "Không tìm thấy hành khách." })
        : Results.Ok(Store.History(userId));
}).RequireAuthorization();
app.MapPost("/drivers", (CreateDriver input) =>
{
    if (string.IsNullOrWhiteSpace(input.Name) || input.Name.Length > 120
        || input.Phone?.Length > 30 || input.LicenseNumber?.Length > 40
        || !ValidOptionalDate(input.LicenseExpiry))
        return Results.BadRequest(new { error = "Hãy nhập tên, số điện thoại, bằng lái và ngày hết hạn hợp lệ." });

    var result = Store.CreateDriver(input.Name.Trim(), EmptyToNull(input.Phone),
        EmptyToNull(input.LicenseNumber), EmptyToNull(input.LicenseExpiry));
    return Results.Created($"/drivers/{result.Value!.Id}", result.Value);
}).RequireAuthorization("Operations");
app.MapPost("/vehicles", (CreateVehicle input) =>
{
    if (string.IsNullOrWhiteSpace(input.Plate) || input.Plate.Length > 20
        || string.IsNullOrWhiteSpace(input.Model) || input.Model.Length > 100
        || input.Seats is < 1 or > 60)
        return Results.BadRequest(new { error = "Hãy nhập biển số, dòng xe và số ghế hợp lệ." });

    var result = Store.CreateVehicle(input.Plate.Trim().ToUpperInvariant(), input.Model.Trim(), input.Seats);
    return result.Value is null
        ? Results.Conflict(new { error = result.Error })
        : Results.Created($"/vehicles/{result.Value.Id}", result.Value);
}).RequireAuthorization("Operations");
app.MapPut("/drivers/{id:long}/vehicle", (long id, SetDriverVehicle input) =>
{
    var result = Store.SetDriverVehicle(id, input.VehicleId);
    return result.Value is null
        ? Results.Conflict(new { error = result.Error })
        : Results.Ok(result.Value);
}).RequireAuthorization("Operations");
app.MapPatch("/drivers/{id:long}/status", (long id, ChangeDriverStatus input) =>
{
    var result = Store.SetDriverStatus(id, input.Status ?? "");
    return result.Value is null
        ? Results.Conflict(new { error = result.Error })
        : Results.Ok(result.Value);
}).RequireAuthorization("Operations");
app.MapPost("/trips/{id:long}/assign", (long id, AssignDriver input) =>
{
    var result = Store.Assign(id, input.DriverId);
    return result.Value is null
        ? result.Error == "Không tìm thấy chuyến xe." || result.Error == "Không tìm thấy tài xế."
            ? Results.NotFound(new { error = result.Error })
            : Results.Conflict(new { error = result.Error })
        : Results.Ok(result.Value);
}).RequireAuthorization("Operations");
app.MapPatch("/trips/{id:long}/status", (long id, ChangeTripStatus input) =>
{
    var result = Store.ChangeTripStatus(id, input.Status ?? "");
    return result.Value is null
        ? result.Error == "Không tìm thấy chuyến xe."
            ? Results.NotFound(new { error = result.Error })
            : Results.Conflict(new { error = result.Error })
        : Results.Ok(result.Value);
}).RequireAuthorization("Operations");

static string? EmptyToNull(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
static bool ValidOptionalDate(string? value) => string.IsNullOrWhiteSpace(value)
    || DateOnly.TryParseExact(value, "yyyy-MM-dd", out _);

app.Run();

record CreateTrip(long UserId, string Pickup, string Destination, double? DistanceKm, string? PromoCode);
record CreateDriver(string Name, string? Phone, string? LicenseNumber, string? LicenseExpiry);
record CreateVehicle(string Plate, string Model, int Seats);
record SetDriverVehicle(long? VehicleId);
record ChangeDriverStatus(string? Status);
record AssignDriver(long DriverId);
record ChangeTripStatus(string? Status);
