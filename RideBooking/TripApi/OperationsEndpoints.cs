using Shared;

public static class OperationsEndpoints
{
    public static void MapOperationsEndpoints(this WebApplication app)
    {
        var operations = app.MapGroup("").RequireAuthorization("Operations");
        operations.MapGet("/operations/dashboard", () => Results.Ok(Store.Dashboard()));
        operations.MapGet("/reports/finance", (string? from, string? to) =>
        {
            var start = Store.Today;
            var end = start;
            if ((from is not null && !DateOnly.TryParseExact(from, "yyyy-MM-dd", out start)) ||
                (to is not null && !DateOnly.TryParseExact(to, "yyyy-MM-dd", out end)) ||
                start > end || end.DayNumber - start.DayNumber > 366)
                return Results.BadRequest(new { error = "Khoảng ngày không hợp lệ hoặc dài quá 367 ngày." });
            return Results.Ok(Store.Finance(start, end));
        });
        operations.MapPost("/expenses", (CreateExpense input) =>
        {
            if (input.Category is not ("Fuel" or "Toll" or "Maintenance" or "Other") ||
                input.Amount is < 1 or > 1000000000 || !DateOnly.TryParseExact(input.Date, "yyyy-MM-dd", out var date) ||
                string.IsNullOrWhiteSpace(input.Note) || input.Note.Length > 200)
                return Results.BadRequest(new { error = "Thông tin chi phí không hợp lệ." });
            var result = Store.AddExpense(input.Category, input.Amount, date, input.Note.Trim());
            return Results.Created("/reports/finance", result.Value);
        });
        operations.MapPatch("/trips/{id:long}/payment", (long id, PaymentInput input) =>
        {
            if (input.Method is not ("Cash" or "Transfer"))
                return Results.BadRequest(new { error = "Phương thức thanh toán không hợp lệ." });
            var result = Store.MarkPaid(id, input.Method);
            return result.Value is null ? Results.Conflict(new { error = result.Error }) : Results.Ok(result.Value);
        });
        operations.MapPut("/drivers/{id:long}/profile", (long id, DriverProfile input) =>
        {
            if (string.IsNullOrWhiteSpace(input.Name) || input.Name.Length > 120 || input.Phone?.Length > 30 ||
                input.LicenseNumber?.Length > 40 || (!string.IsNullOrEmpty(input.LicenseExpiry) &&
                !DateOnly.TryParseExact(input.LicenseExpiry, "yyyy-MM-dd", out _)))
                return Results.BadRequest(new { error = "Hồ sơ tài xế không hợp lệ." });
            var result = Store.UpdateDriverProfile(id, input.Name.Trim(), Clean(input.Phone),
                Clean(input.LicenseNumber), Clean(input.LicenseExpiry));
            return result.Value is null ? Results.NotFound(new { error = result.Error }) : Results.Ok(result.Value);
        });
        operations.MapPatch("/vehicles/{id:long}/maintenance", (long id, MaintenanceInput input) =>
        {
            if (!string.IsNullOrEmpty(input.Date) && !DateOnly.TryParseExact(input.Date, "yyyy-MM-dd", out _))
                return Results.BadRequest(new { error = "Ngày bảo dưỡng không hợp lệ." });
            var result = Store.SetMaintenance(id, Clean(input.Date));
            return result.Value is null ? Results.NotFound(new { error = result.Error }) : Results.Ok(result.Value);
        });
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    public sealed record CreateExpense(string Category, long Amount, string Date, string Note);
    public sealed record PaymentInput(string Method);
    public sealed record DriverProfile(string Name, string? Phone, string? LicenseNumber, string? LicenseExpiry);
    public sealed record MaintenanceInput(string? Date);
}
