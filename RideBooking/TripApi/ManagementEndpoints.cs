using System.Net.Mail;
using System.Security.Claims;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Shared;

public static class ManagementEndpoints
{
    sealed record RegisterRequest(string Name, string Email, string Password);
    sealed record LoginRequest(string Email, string Password, bool RememberMe);
    sealed record AccountUpdate(string Role, string Status, long? DriverId);
    sealed record CustomerUpdate(string Name, string? Phone, string? Email, string CustomerType, string? DiscountCode);
    sealed record TripFinanceUpdate(decimal? FareAmount, string PaymentStatus);
    sealed record DriverAssignment(long DriverId);

    static readonly string[] Roles = ["Admin", "Dispatcher", "Accountant", "Driver", "PendingApproval"];
    static readonly string[] AccountStatuses = ["Active", "Suspended"];
    static readonly string[] DriverStatuses = ["Active", "OnLeave", "Suspended"];
    static readonly string[] VehicleStatuses = ["Active", "Maintenance", "Retired"];
    static readonly string[] PaymentStatuses = ["Unknown", "Pending", "Paid", "Refunded"];

    public static void MapRideBookingAdmin(this WebApplication app, IDataProtectionProvider dataProtection)
    {
        var protector = dataProtection.CreateProtector("RideBooking.DriverPii.v1");
        var auth = app.MapGroup("/auth");

        auth.MapGet("/csrf", (IAntiforgery antiforgery, HttpContext context) =>
        {
            var tokens = antiforgery.GetAndStoreTokens(context);
            return Results.Ok(new { token = tokens.RequestToken });
        }).AllowAnonymous();

        auth.MapPost("/register", (RegisterRequest input, IPasswordHasher<LocalAccount> hasher) =>
        {
            var name = input.Name?.Trim() ?? "";
            var email = input.Email?.Trim() ?? "";
            var password = input.Password ?? "";
            if (name.Length is < 2 or > 100 || !ValidEmail(email) || password.Length < 12 || password.Length > 200)
                return Results.BadRequest(new { error = "Nhập họ tên, email hợp lệ và mật khẩu tối thiểu 12 ký tự." });
            if (!password.Any(char.IsUpper) || !password.Any(char.IsLower) || !password.Any(char.IsDigit))
                return Results.BadRequest(new { error = "Mật khẩu cần có chữ hoa, chữ thường và chữ số." });
            var account = new LocalAccount(Guid.NewGuid().ToString("N"), name, email.ToLowerInvariant(), "", "PendingApproval", "Active", 0, null, null, DateTimeOffset.UtcNow.ToString("O"));
            var hash = hasher.HashPassword(account, password);
            return ManagementStore.CreatePendingAccount(name, email, hash)
                ? Results.Created("/auth/me", new { message = "Đã gửi yêu cầu đăng ký. Quản trị viên cần duyệt vai trò trước khi bạn sử dụng trang quản lý." })
                : Results.Conflict(new { error = "Email này đã được đăng ký." });
        }).AllowAnonymous().AddEndpointFilter<AntiforgeryEndpointFilter>().RequireRateLimiting("auth");

        auth.MapPost("/login", async (LoginRequest input, HttpContext context, IPasswordHasher<LocalAccount> hasher) =>
        {
            var account = ManagementStore.FindAccount(input.Email?.Trim() ?? "");
            if (account is null) return Results.Unauthorized();
            if (DateTimeOffset.TryParse(account.LockedUntil, out var lockUntil) && lockUntil > DateTimeOffset.UtcNow)
                return Results.Json(new { error = "Tài khoản tạm khóa do đăng nhập sai nhiều lần. Hãy thử lại sau 15 phút." }, statusCode: StatusCodes.Status429TooManyRequests);
            if (account.Status != "Active") return Results.Json(new { error = "Tài khoản đang bị khóa. Hãy liên hệ quản trị viên." }, statusCode: StatusCodes.Status403Forbidden);
            var verification = hasher.VerifyHashedPassword(account, account.PasswordHash, input.Password ?? "");
            if (verification == PasswordVerificationResult.Failed)
            {
                var result = ManagementStore.RecordFailedLogin(account.Id);
                return result.LockedUntil is null ? Results.Unauthorized() : Results.Json(new { error = "Tài khoản tạm khóa do đăng nhập sai nhiều lần. Hãy thử lại sau 15 phút." }, statusCode: StatusCodes.Status429TooManyRequests);
            }
            ManagementStore.RecordSuccessfulLogin(account.Id);
            var claims = new List<Claim>
            {
                new(ClaimTypes.NameIdentifier, account.Id), new(ClaimTypes.Name, account.Name),
                new(ClaimTypes.Email, account.Email), new(ClaimTypes.Role, account.Role)
            };
            if (account.DriverId.HasValue) claims.Add(new Claim("driver_id", account.DriverId.Value.ToString()));
            var identity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
            var properties = new AuthenticationProperties
            {
                IsPersistent = input.RememberMe,
                AllowRefresh = true,
                ExpiresUtc = DateTimeOffset.UtcNow.AddHours(input.RememberMe ? 24 * 14 : 10)
            };
            await context.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity), properties);
            return Results.Ok(ToView(account));
        }).AllowAnonymous().AddEndpointFilter<AntiforgeryEndpointFilter>().RequireRateLimiting("auth");

        auth.MapGet("/me", (ClaimsPrincipal user) => user.Identity?.IsAuthenticated == true
            ? Results.Ok(new { id = user.FindFirstValue(ClaimTypes.NameIdentifier), name = user.Identity.Name, email = user.FindFirstValue(ClaimTypes.Email), role = user.FindFirstValue(ClaimTypes.Role), driverId = user.FindFirstValue("driver_id") })
            : Results.Unauthorized()).AllowAnonymous();

        auth.MapPost("/logout", async (HttpContext context) =>
        {
            await context.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return Results.Ok(new { message = "Đã đăng xuất." });
        }).RequireAuthorization().AddEndpointFilter<AntiforgeryEndpointFilter>();

        var admin = app.MapGroup("/admin").RequireAuthorization();
        admin.MapGet("/dashboard", () => Results.Ok(ManagementStore.Dashboard())).RequireAuthorization(AuthSecurity.Operations);

        admin.MapGet("/drivers", (string? search, string? status, int? page, int? pageSize, ClaimsPrincipal user) =>
        {
            var actualPage = Math.Clamp(page ?? 1, 1, 10000);
            var actualSize = Math.Clamp(pageSize ?? 50, 1, 100);
            var includeSensitive = user.IsInRole("Admin");
            var items = ManagementStore.Drivers(search, status, actualPage, actualSize, includeSensitive, protector);
            if (user.IsInRole("Driver"))
            {
                var driverId = user.FindFirstValue("driver_id");
                items = items.Where(item => Convert.ToString(item.GetType().GetProperty("id")?.GetValue(item)) == driverId).ToList();
            }
            return Results.Ok(new { items, page = actualPage, pageSize = actualSize });
        }).RequireAuthorization(AuthSecurity.Operations);

        admin.MapPost("/drivers", (DriverInput input) =>
        {
            var error = ValidateDriver(input);
            if (error is not null) return Results.BadRequest(new { error });
            try { return Results.Created("/admin/drivers", new { id = ManagementStore.CreateDriver(input, protector) }); }
            catch (InvalidOperationException ex) { return Results.Conflict(new { error = ex.Message }); }
            catch (Microsoft.Data.Sqlite.SqliteException ex) when (ex.SqliteErrorCode == 19) { return Results.Conflict(new { error = "Email hoặc thông tin xe đã được sử dụng." }); }
        }).RequireAuthorization(AuthSecurity.Dispatch).AddEndpointFilter<AntiforgeryEndpointFilter>();

        admin.MapPut("/drivers/{id:long}", (long id, DriverInput input) =>
        {
            var error = ValidateDriver(input);
            if (error is not null) return Results.BadRequest(new { error });
            try { return ManagementStore.UpdateDriver(id, input, protector) ? Results.NoContent() : Results.NotFound(new { error = "Không tìm thấy tài xế." }); }
            catch (InvalidOperationException ex) { return Results.Conflict(new { error = ex.Message }); }
            catch (Microsoft.Data.Sqlite.SqliteException ex) when (ex.SqliteErrorCode == 19) { return Results.Conflict(new { error = "Email hoặc thông tin xe đã được sử dụng." }); }
        }).RequireAuthorization(AuthSecurity.Dispatch).AddEndpointFilter<AntiforgeryEndpointFilter>();

        admin.MapDelete("/drivers/{id:long}", (long id, HttpContext context) =>
        {
            var actor = context.User.Identity?.Name ?? "Admin";
            var removed = ManagementStore.RemoveDriver(id);
            return removed ? Results.Ok(new { message = "Đã khóa tài xế và giữ lại lịch sử chuyến." }) : Results.Conflict(new { error = "Không thể khóa tài xế đang có chuyến hoạt động hoặc không tìm thấy tài xế." });
        }).RequireAuthorization(AuthSecurity.Admin).AddEndpointFilter<AntiforgeryEndpointFilter>();

        admin.MapGet("/drivers/{id:long}/shifts", (long id, ClaimsPrincipal user) => CanAccessDriver(user, id)
            ? Results.Ok(ManagementStore.Shifts(id)) : Results.Forbid()).RequireAuthorization(AuthSecurity.Operations);
        admin.MapPost("/drivers/{id:long}/shifts", (long id, ShiftInput input) =>
        {
            if (!DateTimeOffset.TryParse(input.StartsAt, out var start) || !DateTimeOffset.TryParse(input.EndsAt, out var end) || end <= start || end - start > TimeSpan.FromHours(24))
                return Results.BadRequest(new { error = "Khung ca làm không hợp lệ." });
            try { return Results.Created($"/admin/drivers/{id}/shifts", new { id = ManagementStore.AddShift(id, input) }); }
            catch (KeyNotFoundException ex) { return Results.NotFound(new { error = ex.Message }); }
        }).RequireAuthorization(AuthSecurity.Dispatch).AddEndpointFilter<AntiforgeryEndpointFilter>();

        admin.MapPost("/drivers/{id:long}/attendance", (long id, AttendanceInput input, ClaimsPrincipal user) =>
        {
            if (!CanAccessDriver(user, id)) return Results.Forbid();
            try
            {
                var item = ManagementStore.RecordAttendance(id, input);
                return item is null ? Results.NotFound(new { error = "Không tìm thấy tài xế." }) : Results.Ok(item);
            }
            catch (ArgumentException ex) { return Results.BadRequest(new { error = ex.Message }); }
        }).RequireAuthorization(AuthSecurity.Operations).AddEndpointFilter<AntiforgeryEndpointFilter>();

        admin.MapGet("/drivers/{id:long}/notes", (long id) => Results.Ok(ManagementStore.DriverNotes(id))).RequireAuthorization(AuthSecurity.Dispatch);
        admin.MapPost("/drivers/{id:long}/reviews", (long id, ReviewInput input) =>
        {
            if (input.Rating is < 1 or > 5) return Results.BadRequest(new { error = "Điểm đánh giá phải từ 1 đến 5." });
            try { ManagementStore.AddReview(id, input); return Results.Created($"/admin/drivers/{id}/reviews", new { message = "Đã lưu đánh giá." }); }
            catch (KeyNotFoundException ex) { return Results.NotFound(new { error = ex.Message }); }
        }).RequireAuthorization(AuthSecurity.Dispatch).AddEndpointFilter<AntiforgeryEndpointFilter>();
        admin.MapPost("/drivers/{id:long}/violations", (long id, DriverNoteInput input) =>
        {
            if (string.IsNullOrWhiteSpace(input.Category) || string.IsNullOrWhiteSpace(input.Note) || input.Note.Length > 1000) return Results.BadRequest(new { error = "Nhập loại và mô tả vi phạm (tối đa 1000 ký tự)." });
            try { ManagementStore.AddViolation(id, input); return Results.Created($"/admin/drivers/{id}/violations", new { message = "Đã ghi nhận vi phạm." }); }
            catch (KeyNotFoundException ex) { return Results.NotFound(new { error = ex.Message }); }
        }).RequireAuthorization(AuthSecurity.Dispatch).AddEndpointFilter<AntiforgeryEndpointFilter>();
        admin.MapGet("/drivers/{id:long}/payments", (long id, ClaimsPrincipal user) => user.IsInRole("Admin") || user.IsInRole("Accountant") ? Results.Ok(ManagementStore.Payments(id)) : Results.Forbid()).RequireAuthorization(AuthSecurity.Finance);
        admin.MapPost("/drivers/{id:long}/payments", (long id, PaymentInput input) =>
        {
            if (input.GrossAmount < 0 || input.CommissionAmount < 0 || input.BonusAmount < 0 || string.IsNullOrWhiteSpace(input.Period)) return Results.BadRequest(new { error = "Số tiền và kỳ đối soát không hợp lệ." });
            try { ManagementStore.AddPayment(id, input); return Results.Created($"/admin/drivers/{id}/payments", new { message = "Đã lưu đối soát." }); }
            catch (KeyNotFoundException ex) { return Results.NotFound(new { error = ex.Message }); }
        }).RequireAuthorization(AuthSecurity.Finance).AddEndpointFilter<AntiforgeryEndpointFilter>();

        admin.MapGet("/vehicles", (string? search) => Results.Ok(ManagementStore.Vehicles(search))).RequireAuthorization(AuthSecurity.Dispatch);
        admin.MapPost("/vehicles", (VehicleInput input) =>
        {
            var error = ValidateVehicle(input);
            if (error is not null) return Results.BadRequest(new { error });
            try { return Results.Created("/admin/vehicles", new { id = ManagementStore.CreateVehicle(input) }); }
            catch (Microsoft.Data.Sqlite.SqliteException ex) when (ex.SqliteErrorCode == 19) { return Results.Conflict(new { error = "Biển số xe đã tồn tại." }); }
        }).RequireAuthorization(AuthSecurity.Dispatch).AddEndpointFilter<AntiforgeryEndpointFilter>();
        admin.MapPut("/vehicles/{id:long}", (long id, VehicleInput input) =>
        {
            var error = ValidateVehicle(input);
            if (error is not null) return Results.BadRequest(new { error });
            try { return ManagementStore.UpdateVehicle(id, input) ? Results.NoContent() : Results.NotFound(new { error = "Không tìm thấy xe." }); }
            catch (Microsoft.Data.Sqlite.SqliteException ex) when (ex.SqliteErrorCode == 19) { return Results.Conflict(new { error = "Biển số xe đã tồn tại." }); }
        }).RequireAuthorization(AuthSecurity.Dispatch).AddEndpointFilter<AntiforgeryEndpointFilter>();
        admin.MapDelete("/vehicles/{id:long}", (long id) => ManagementStore.RetireVehicle(id)
            ? Results.Ok(new { message = "Đã ngừng khai thác xe." }) : Results.Conflict(new { error = "Xe đang gán cho tài xế hoặc đang chạy chuyến." })).RequireAuthorization(AuthSecurity.Admin).AddEndpointFilter<AntiforgeryEndpointFilter>();

        admin.MapGet("/trips", (string? status, string? search, ClaimsPrincipal user) =>
        {
            var isDriver = user.IsInRole("Driver");
            var driverId = long.TryParse(user.FindFirstValue("driver_id"), out var parsed) ? parsed : (long?)null;
            return Results.Ok(ManagementStore.Trips(status, search, driverId, isDriver));
        }).RequireAuthorization(AuthSecurity.Operations);
        admin.MapGet("/trips/{id:long}/history", (long id, ClaimsPrincipal user) =>
        {
            if (user.IsInRole("Driver") && (!long.TryParse(user.FindFirstValue("driver_id"), out var driverId) || !ManagementStore.TripBelongsToDriver(id, driverId))) return Results.Forbid();
            return Results.Ok(ManagementStore.TripHistory(id));
        }).RequireAuthorization(AuthSecurity.Operations);
        admin.MapPost("/trips/{id:long}/assign", (long id, DriverAssignment input, HttpContext context) =>
        {
            var result = ManagementStore.AssignTrip(id, input.DriverId, context.User.Identity?.Name ?? "Dispatcher");
            return result.Ok ? Results.Ok(new { message = "Đã phân công tài xế." }) : Results.Conflict(new { error = result.Error });
        }).RequireAuthorization(AuthSecurity.Dispatch).AddEndpointFilter<AntiforgeryEndpointFilter>();
        admin.MapPost("/trips/{id:long}/retry", (long id) => Store.Retry(id) ? Results.Accepted() : Results.Conflict(new { error = "Chuyến không còn chờ tài xế." })).RequireAuthorization(AuthSecurity.Dispatch).AddEndpointFilter<AntiforgeryEndpointFilter>();
        admin.MapPatch("/trips/{id:long}/status", (long id, ChangeStatus input) =>
        {
            var result = Store.Change(id, input.Status ?? "");
            return result.Trip is null ? Results.NotFound(new { error = result.Error }) : result.Error is null ? Results.Ok(result.Trip) : Results.Conflict(new { error = result.Error });
        }).RequireAuthorization(AuthSecurity.Dispatch).AddEndpointFilter<AntiforgeryEndpointFilter>();
        admin.MapPut("/trips/{id:long}/finance", (long id, TripFinanceUpdate input) =>
        {
            if (input.FareAmount < 0 || !PaymentStatuses.Contains(input.PaymentStatus)) return Results.BadRequest(new { error = "Cước hoặc trạng thái thanh toán không hợp lệ." });
            return ManagementStore.UpdateTripFinance(id, input.FareAmount, input.PaymentStatus) ? Results.NoContent() : Results.NotFound(new { error = "Không tìm thấy chuyến." });
        }).RequireAuthorization(AuthSecurity.Finance).AddEndpointFilter<AntiforgeryEndpointFilter>();

        admin.MapGet("/customers", (string? search) => Results.Ok(ManagementStore.Customers(search))).RequireAuthorization(AuthSecurity.Dispatch);
        admin.MapPut("/customers/{id:long}", (long id, CustomerUpdate input) =>
        {
            if (string.IsNullOrWhiteSpace(input.Name) || input.Name.Length > 100 || !new[] { "Regular", "VIP", "Agency" }.Contains(input.CustomerType)) return Results.BadRequest(new { error = "Thông tin khách hàng không hợp lệ." });
            return ManagementStore.UpdateCustomer(id, input.Name, input.Phone, input.Email, input.CustomerType, input.DiscountCode) ? Results.NoContent() : Results.NotFound(new { error = "Không tìm thấy khách hàng." });
        }).RequireAuthorization(AuthSecurity.Dispatch).AddEndpointFilter<AntiforgeryEndpointFilter>();

        admin.MapGet("/reports/finance", (string? from, string? to) =>
        {
            var today = DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM-dd");
            return Results.Ok(new { report = ManagementStore.FinanceReport(from ?? today, to ?? today), costs = ManagementStore.Costs(from ?? today, to ?? today) });
        }).RequireAuthorization(AuthSecurity.Finance);
        admin.MapPost("/costs", (CostInput input) =>
        {
            if (string.IsNullOrWhiteSpace(input.Category) || input.Category.Length > 80 || input.Amount < 0) return Results.BadRequest(new { error = "Loại và số tiền chi phí không hợp lệ." });
            return Results.Created("/admin/costs", new { id = ManagementStore.AddCost(input) });
        }).RequireAuthorization(AuthSecurity.Finance).AddEndpointFilter<AntiforgeryEndpointFilter>();

        admin.MapGet("/accounts", () => Results.Ok(ManagementStore.Accounts())).RequireAuthorization(AuthSecurity.Admin);
        admin.MapPatch("/accounts/{id}", (string id, AccountUpdate input) =>
        {
            if (!Roles.Contains(input.Role) || !AccountStatuses.Contains(input.Status)) return Results.BadRequest(new { error = "Vai trò hoặc trạng thái tài khoản không hợp lệ." });
            try { return ManagementStore.UpdateAccount(id, input.Role, input.Status, input.DriverId) ? Results.NoContent() : Results.NotFound(new { error = "Không tìm thấy tài khoản." }); }
            catch (InvalidOperationException ex) { return Results.Conflict(new { error = ex.Message }); }
        }).RequireAuthorization(AuthSecurity.Admin).AddEndpointFilter<AntiforgeryEndpointFilter>();
    }

    static AccountView ToView(LocalAccount account) => new(account.Id, account.Name, account.Email, account.Role, account.Status, account.DriverId, account.CreatedAt);

    static bool ValidEmail(string email)
    {
        if (email.Length is < 5 or > 254) return false;
        try { return new MailAddress(email).Address.Equals(email, StringComparison.OrdinalIgnoreCase); }
        catch (FormatException) { return false; }
    }

    static string? ValidateDriver(DriverInput input)
    {
        if (string.IsNullOrWhiteSpace(input.Name) || input.Name.Trim().Length > 100) return "Họ tên tài xế không hợp lệ.";
        if (!DriverStatuses.Contains(input.Status)) return "Trạng thái tài xế không hợp lệ.";
        if (input.Phone?.Length > 30 || input.Email?.Length > 254 || input.NationalId?.Length > 50 || input.LicenseNumber?.Length > 50 || input.Zone?.Length > 100) return "Một trường thông tin vượt quá độ dài cho phép.";
        if (input.TotalDistanceKm < 0 || input.WorkHours < 0) return "Quãng đường và giờ làm không được âm.";
        if ((input.LicenseExpiry is not null && !DateOnly.TryParse(input.LicenseExpiry, out _)) || (input.HealthExpiry is not null && !DateOnly.TryParse(input.HealthExpiry, out _))) return "Ngày hết hạn giấy tờ không hợp lệ.";
        return null;
    }

    static string? ValidateVehicle(VehicleInput input)
    {
        if (string.IsNullOrWhiteSpace(input.Plate) || input.Plate.Length > 20 || string.IsNullOrWhiteSpace(input.Model) || input.Model.Length > 100) return "Biển số hoặc dòng xe không hợp lệ.";
        if (input.Seats is < 1 or > 60 || !VehicleStatuses.Contains(input.Status)) return "Số ghế hoặc trạng thái xe không hợp lệ.";
        if ((input.InspectionExpiry is not null && !DateOnly.TryParse(input.InspectionExpiry, out _)) || (input.MaintenanceDue is not null && !DateOnly.TryParse(input.MaintenanceDue, out _))) return "Ngày đăng kiểm/bảo dưỡng không hợp lệ.";
        return null;
    }

    static bool CanAccessDriver(ClaimsPrincipal user, long driverId) => user.IsInRole("Admin") || user.IsInRole("Dispatcher") || user.FindFirstValue("driver_id") == driverId.ToString();
}
