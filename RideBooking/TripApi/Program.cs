using Shared;

var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();

Store.Init();
app.UseDefaultFiles();
app.UseStaticFiles();

app.MapGet("/health", () => Results.Ok(new { status = "ok" }));
app.MapGet("/passengers", () => Results.Ok(Store.Passengers()));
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

app.Run();

record CreateTrip(long UserId, string Pickup, string Destination);
