using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Shared;

public static class RideSecurity
{
    public const string PassengerIdClaim = "ridebooking:passenger_id";

    public static void AddRideSecurity(this IServiceCollection services)
    {
        var keys = Environment.GetEnvironmentVariable("DATA_PROTECTION_KEYS") ?? Path.GetFullPath("data/keys");
        Directory.CreateDirectory(keys);
        services.AddDataProtection().SetApplicationName("RideBooking")
            .PersistKeysToFileSystem(new DirectoryInfo(keys));
        services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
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
        services.AddAuthorization(options =>
            options.AddPolicy("Operations", policy => policy.RequireRole("Admin", "Dispatcher")));
    }

    public static bool CanAccessPassenger(ClaimsPrincipal user, long passengerId) =>
        user.IsInRole("Admin") || user.IsInRole("Dispatcher") ||
        (user.IsInRole("Passenger") && user.FindFirstValue(PassengerIdClaim) == passengerId.ToString());
}
