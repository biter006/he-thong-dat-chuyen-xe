using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using Shared;

public static class AuthEndpoints
{
    public static void MapAuthEndpoints(this WebApplication app)
    {
        app.MapPost("/auth/register", (RegisterRequest request, HttpContext context,
            IPasswordHasher<LocalAccount> passwordHasher) => Register(request, context, passwordHasher, "Passenger"))
            .RequireRateLimiting("auth");
        app.MapPost("/auth/register-dispatcher", (RegisterRequest request, HttpContext context,
            IPasswordHasher<LocalAccount> passwordHasher, IConfiguration config) =>
        {
            var expected = config["DISPATCHER_INVITE_CODE"];
            if (string.IsNullOrWhiteSpace(expected) || expected.Length < 12 ||
                !CodesMatch(expected, request.InviteCode ?? ""))
                return Task.FromResult<IResult>(Results.BadRequest(new { error = "Mã mời điều phối không hợp lệ." }));
            return Register(request, context, passwordHasher, "Dispatcher");
        })
            .RequireRateLimiting("auth");
        app.MapPost("/auth/login", (LoginRequest request, HttpContext context,
            IPasswordHasher<LocalAccount> passwordHasher) => Login(request, context, passwordHasher))
            .RequireRateLimiting("auth");
        app.MapPost("/auth/logout", (Delegate)(Func<HttpContext, Task<IResult>>)Logout)
            .RequireAuthorization();
        app.MapGet("/auth/me", (ClaimsPrincipal user) => Results.Ok(new
        {
            id = user.FindFirstValue(ClaimTypes.NameIdentifier),
            name = user.Identity?.Name,
            email = user.FindFirstValue(ClaimTypes.Email),
            role = user.FindFirstValue(ClaimTypes.Role),
            passengerId = user.FindFirstValue(RideSecurity.PassengerIdClaim)
        })).RequireAuthorization();
    }

    private static async Task<IResult> Register(
        RegisterRequest request,
        HttpContext context,
        IPasswordHasher<LocalAccount> passwordHasher, string role)
    {
        var name = request.Name?.Trim() ?? "";
        var email = request.Email?.Trim() ?? "";
        var password = request.Password ?? "";
        if (name.Length is < 2 or > 100 || !new EmailAddressAttribute().IsValid(email)
            || email.Length > 254 || password.Length < 12 || password.Length > 200)
            return Results.BadRequest(new { error = "Nhập họ tên, email hợp lệ và mật khẩu từ 12 ký tự." });

        var accountForHash = new LocalAccount(0, name, email, "", role, "Active");
        var passwordHash = passwordHasher.HashPassword(accountForHash, password);
        var account = Store.CreateAccount(name, email, passwordHash, role);
        if (account is null)
            return Results.Conflict(new { error = "Email này đã được đăng ký." });

        await SignIn(context, account);
        return Results.Created("/auth/me", SafeAccount(account));
    }

    private static async Task<IResult> Login(
        LoginRequest request,
        HttpContext context,
        IPasswordHasher<LocalAccount> passwordHasher)
    {
        var email = request.Email?.Trim() ?? "";
        var account = Store.FindAccountByEmail(email);
        if (account is null || account.Status != "Active"
            || passwordHasher.VerifyHashedPassword(account, account.PasswordHash, request.Password ?? "")
                == PasswordVerificationResult.Failed)
            return Results.Unauthorized();

        await SignIn(context, account);
        return Results.Ok(SafeAccount(account));
    }

    private static async Task<IResult> Logout(HttpContext context)
    {
        await context.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        return Results.NoContent();
    }

    private static async Task SignIn(HttpContext context, LocalAccount account)
    {
        var claims = new List<Claim>
        {
            new Claim(ClaimTypes.NameIdentifier, account.Id.ToString()),
            new Claim(ClaimTypes.Name, account.Name),
            new Claim(ClaimTypes.Email, account.Email),
            new Claim(ClaimTypes.Role, account.Role)
        };
        if (account.PassengerId is { } passengerId)
            claims.Add(new Claim(RideSecurity.PassengerIdClaim, passengerId.ToString()));
        var identity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
        await context.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme,
            new ClaimsPrincipal(identity),
            new AuthenticationProperties { IsPersistent = true, ExpiresUtc = DateTimeOffset.UtcNow.AddHours(8) });
    }

    private static object SafeAccount(LocalAccount account) => new
    {
        id = account.Id,
        name = account.Name,
        email = account.Email,
        role = account.Role,
        passengerId = account.PassengerId
    };

    private static bool CodesMatch(string expected, string actual) =>
        CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(expected)),
            SHA256.HashData(Encoding.UTF8.GetBytes(actual)));

    public sealed record RegisterRequest(string? Name, string? Email, string? Password, string? InviteCode);
    public sealed record LoginRequest(string? Email, string? Password);
}
