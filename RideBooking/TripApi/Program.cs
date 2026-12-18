using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using Shared;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddHostedService<OutboxPublisher>();
builder.Services.AddSingleton<IPasswordHasher<LocalAccount>, PasswordHasher<LocalAccount>>();
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.Cookie.Name = "ridebooking.session";
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Strict;
        options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
        options.ExpireTimeSpan = TimeSpan.FromHours(8);
        options.SlidingExpiration = true;
        options.Events.OnRedirectToLogin = context =>
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return Task.CompletedTask;
        };
        options.Events.OnRedirectToAccessDenied = context =>
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return Task.CompletedTask;
        };
    });
builder.Services.AddAuthorization(options =>
    options.AddPolicy("Operations", policy => policy.RequireRole("Admin", "Dispatcher")));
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
app.MapAuthEndpoints();
app.MapGet("/passengers", () => Results.Ok(Store.Passengers()));
app.MapGet("/drivers", () => Results.Ok(Store.Drivers())).RequireAuthorization("Operations");
app.MapGet("/drivers/{id:long}", (long id) => Store.GetDriver(id) is { } driver
    ? Results.Ok(driver) : Results.NotFound(new { error = "Không tìm thấy tài xế." })).RequireAuthorization("Operations");
app.MapGet("/vehicles", () => Results.Ok(Store.Vehicles())).RequireAuthorization("Operations");
app.MapGet("/vehicles/{id:long}", (long id) => Store.GetVehicle(id) is { } vehicle
    ? Results.Ok(vehicle) : Results.NotFound(new { error = "Không tìm thấy xe." })).RequireAuthorization("Operations");
app.MapGet("/trips", () => Results.Ok(Store.AllTrips())).RequireAuthorization("Operations");
app.MapPost("/trips", (CreateTrip input) =>
{
    if (input.UserId <= 0 || string.IsNullOrWhiteSpace(input.Pickup) || string.IsNullOrWhiteSpace(input.Destination)
        || input.Pickup.Length > 200 || input.Destination.Length > 200)
    {
        return Results.BadRequest(new { error = "Hãy chọn hành khách và nhập điểm đón, điểm đến (tối đa 200 ký tự)." });
    }

    if (!Store.PassengerExists(input.UserId))
        return Results.NotFound(new { error = "Không tìm thấy hành khách." });

    var trip = Store.Create(input.UserId, input.Pickup.Trim(), input.Destination.Trim());
    return Results.Created($"/trips/{trip.Id}", trip);
});
app.MapGet("/trips/{id:long}", (long id) =>
    Store.Get(id) is { } trip ? Results.Ok(trip) : Results.NotFound(new { error = "Không tìm thấy chuyến xe." }));
app.MapGet("/users/{userId:long}/trips", (long userId) =>
    !Store.PassengerExists(userId)
        ? Results.NotFound(new { error = "Không tìm thấy hành khách." })
        : Results.Ok(Store.History(userId)));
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

record CreateTrip(long UserId, string Pickup, string Destination);
record CreateDriver(string Name, string? Phone, string? LicenseNumber, string? LicenseExpiry);
record CreateVehicle(string Plate, string Model, int Seats);
record SetDriverVehicle(long? VehicleId);
record ChangeDriverStatus(string? Status);
record AssignDriver(long DriverId);
record ChangeTripStatus(string? Status);
