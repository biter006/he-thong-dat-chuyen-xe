using Shared;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Identity;

var builder=WebApplication.CreateBuilder(args);
builder.Services.AddHostedService<OutboxPublisher>();
builder.Services.AddRideBookingAuth();
builder.Services.AddScoped<IPasswordHasher<LocalAccount>, PasswordHasher<LocalAccount>>();
builder.Services.AddRateLimiter(options =>
{
 options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
 options.AddPolicy("auth", context => RateLimitPartition.GetFixedWindowLimiter(context.Connection.RemoteIpAddress?.ToString() ?? "unknown", _ => new FixedWindowRateLimiterOptions { PermitLimit=10, Window=TimeSpan.FromMinutes(5), QueueLimit=0 }));
});
var app=builder.Build();
Store.Init();
ManagementStore.EnsureBootstrapAdmin(app.Services.GetRequiredService<IPasswordHasher<LocalAccount>>(), app.Logger);
app.UseDefaultFiles(); app.UseStaticFiles();
app.UseAuthentication(); app.UseAuthorization(); app.UseAntiforgery(); app.UseRateLimiter();
app.MapRideBookingAdmin(app.Services.GetRequiredService<Microsoft.AspNetCore.DataProtection.IDataProtectionProvider>());
app.MapGet("/health",()=>Results.Ok(new { status="ok" }));
app.MapPost("/trips",(CreateTrip input)=> {
 if(input.UserId<=0 || string.IsNullOrWhiteSpace(input.Pickup) || string.IsNullOrWhiteSpace(input.Destination) || input.Pickup.Length>200 || input.Destination.Length>200) return Results.BadRequest(new { error="Vui lòng nhập hành khách, điểm đi và điểm đến hợp lệ (tối đa 200 ký tự)." });
 if(!Store.UserExists(input.UserId)) return Results.NotFound(new { error="Không tìm thấy hành khách." });
 var t=Store.Create(input.UserId,input.Pickup.Trim(),input.Destination.Trim()); return Results.Created($"/trips/{t.Id}",t);
});
app.MapGet("/trips/{id:long}",(long id)=>Store.Get(id) is { } t ? Results.Ok(t) : Results.NotFound(new {error="Không tìm thấy chuyến xe."}));
app.MapGet("/users/{userId:long}/trips",(long userId)=>!Store.UserExists(userId) ? Results.NotFound(new {error="Không tìm thấy hành khách."}) : Results.Ok(Store.History(userId)));
app.MapGet("/drivers/available",()=>Results.Ok(Store.Drivers()));
app.MapGet("/drivers",()=>Results.Ok(Store.AllDrivers())).RequireAuthorization(AuthSecurity.Operations);
app.MapGet("/users",()=>Results.Ok(Store.Users())).RequireAuthorization(AuthSecurity.Operations);
app.MapGet("/trips",()=>Results.Ok(Store.AllTrips())).RequireAuthorization(AuthSecurity.Operations);
app.MapGet("/drivers/{driverId:long}/trips",(long driverId)=>Results.Ok(Store.AllTrips(driverId))).RequireAuthorization(AuthSecurity.Operations);
app.MapPost("/trips/{id:long}/assign",(long id,AssignDriver input)=> { var (trip,error)=Store.Assign(id,input.DriverId); if(trip is null) return Results.NotFound(new {error}); return error is null ? Results.Ok(trip) : Results.Conflict(new {error}); }).RequireAuthorization(AuthSecurity.Dispatch).AddEndpointFilter<AntiforgeryEndpointFilter>();
app.MapPost("/trips/{id:long}/retry",(long id)=>Store.Retry(id) ? Results.Accepted() : Results.Conflict(new {error="Chuyến không tồn tại hoặc không còn chờ tài xế."})).RequireAuthorization(AuthSecurity.Dispatch).AddEndpointFilter<AntiforgeryEndpointFilter>();
app.MapPatch("/trips/{id:long}/status",(long id,ChangeStatus input)=> { var (trip,error)=Store.Change(id,input.Status ?? ""); if(trip is null) return Results.NotFound(new {error}); return error is null ? Results.Ok(trip) : Results.Conflict(new {error}); });
app.Run();
record CreateTrip(long UserId,string Pickup,string Destination);
record ChangeStatus(string Status);
record AssignDriver(long DriverId);
