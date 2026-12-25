using NotificationService;
using Shared;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddRideSecurity();
builder.Services.AddSignalR();
builder.Services.AddCors(options => options.AddPolicy("RideBookingSignalR", policy =>
    policy.WithOrigins(builder.Configuration["SIGNALR_ALLOWED_ORIGIN"] ?? "http://localhost:5050")
        .WithMethods("GET", "POST", "DELETE")
        .AllowAnyHeader()
        .AllowCredentials()));
builder.Services.AddHostedService<TripEventSubscriber>();

var app = builder.Build();
app.UseCors("RideBookingSignalR");
app.UseAuthentication();
app.UseAuthorization();
app.MapGet("/health", () => Results.Ok(new { status = "ok" }));
app.MapHub<TripHub>("/hubs/trips").RequireCors("RideBookingSignalR");
app.Run();
