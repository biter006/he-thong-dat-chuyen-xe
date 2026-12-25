using System.Security.Claims;
using System.Text.RegularExpressions;
using Shared;

public static class FleetEndpoints
{
    public static void MapFleetEndpoints(this WebApplication app)
    {
        app.MapGet("/routes", () => Results.Ok(Store.Routes()));
        app.MapPost("/fare/quote", (QuoteInput input, ClaimsPrincipal user) =>
        {
            if (!RideSecurity.CanAccessPassenger(user, input.UserId)) return Results.Forbid();
            if (string.IsNullOrWhiteSpace(input.Pickup) || string.IsNullOrWhiteSpace(input.Destination) ||
                input.Pickup.Length > 200 || input.Destination.Length > 200 || !double.IsFinite(input.DistanceKm) ||
                input.DistanceKm is < 0 or > 2000 || input.PromoCode?.Length > 40)
                return Results.BadRequest(new { error = "Thông tin tính cước không hợp lệ." });
            var result = Store.Quote(input.UserId,input.Pickup.Trim(),input.Destination.Trim(),input.DistanceKm,input.PromoCode);
            return result.Value is null ? Results.BadRequest(new { error = result.Error }) : Results.Ok(result.Value);
        }).RequireAuthorization();

        var group = app.MapGroup("").RequireAuthorization("Operations");
        group.MapGet("/operations/locations", () => Results.Ok(Store.Locations()));
        group.MapGet("/operations/fleet", () => Results.Ok(new
        {
            customers = Store.Passengers(), routes = Store.Routes(), promotions = Store.Promotions(),
            shifts = Store.Shifts(), feedback = Store.Feedback(), locations = Store.Locations(),
            summaries = Store.DriverSummaries(), payouts = Store.Payouts()
        }));
        group.MapPatch("/passengers/{id:long}", (long id, CustomerInput input) =>
        {
            if (input.Segment is not ("Regular" or "VIP" or "Agency") || input.Agency?.Length > 120 ||
                (input.Segment == "Agency" && string.IsNullOrWhiteSpace(input.Agency)))
                return Results.BadRequest(new { error = "Thông tin khách hàng không hợp lệ." });
            var result = Store.UpdatePassenger(id,input.Segment,input.Agency?.Trim());
            return result.Value is null ? Results.NotFound(new { error = result.Error }) : Results.Ok(result.Value);
        });
        group.MapPost("/routes", (RouteInput input) => SaveRoute(null,input));
        group.MapPut("/routes/{id:long}", (long id, RouteInput input) => SaveRoute(id,input));
        group.MapPut("/promotions/{code}", (string code, PromotionInput input) =>
        {
            code = code.Trim().ToUpperInvariant();
            if (!Regex.IsMatch(code, "^[A-Z0-9-]{3,40}$") || input.Percent is < 1 or > 100 ||
                !DateOnly.TryParseExact(input.Expires,"yyyy-MM-dd",out var expires))
                return Results.BadRequest(new { error = "Mã ưu đãi không hợp lệ." });
            Store.SavePromotion(code,input.Percent,expires,input.Active);
            return Results.Ok(new Promotion(code,input.Percent,expires.ToString("yyyy-MM-dd"),input.Active));
        });
        group.MapPost("/drivers/{id:long}/shifts", (long id, ShiftInput input) =>
        {
            if (Store.GetDriver(id) is null) return Results.NotFound();
            if (!DateOnly.TryParseExact(input.Date,"yyyy-MM-dd",out var date) ||
                !TimeOnly.TryParseExact(input.Start,"HH:mm",out var start) ||
                !TimeOnly.TryParseExact(input.End,"HH:mm",out var end) || start >= end)
                return Results.BadRequest(new { error = "Khung giờ ca không hợp lệ." });
            return Results.Created("/operations/fleet",Store.AddShift(id,date,input.Start,input.End));
        });
        group.MapPatch("/shifts/{id:long}/attendance", (long id, AttendanceInput input) =>
            Store.SetShiftAttendance(id,input.CheckIn) ? Results.NoContent() :
            Results.Conflict(new { error = "Không thể chấm công cho ca này." }));
        group.MapPost("/drivers/{id:long}/feedback", (long id, FeedbackInput input) =>
        {
            if (Store.GetDriver(id) is null) return Results.NotFound();
            if (input.Kind is not ("Rating" or "Complaint" or "Violation") ||
                (input.Kind == "Rating" && input.Rating is not (>= 1 and <= 5)) ||
                string.IsNullOrWhiteSpace(input.Note) || input.Note.Length > 500)
                return Results.BadRequest(new { error = "Đánh giá hoặc ghi nhận không hợp lệ." });
            Store.AddFeedback(id,input.Kind == "Rating" ? input.Rating : null,input.Kind,input.Note.Trim());
            return Results.NoContent();
        });
        group.MapPut("/drivers/{id:long}/location", (long id, LocationInput input) =>
        {
            if (Store.GetDriver(id) is null) return Results.NotFound();
            if (!double.IsFinite(input.Latitude) || !double.IsFinite(input.Longitude) ||
                input.Latitude is < -90 or > 90 || input.Longitude is < -180 or > 180)
                return Results.BadRequest(new { error = "Tọa độ không hợp lệ." });
            Store.SetLocation(id,input.Latitude,input.Longitude);
            return Results.NoContent();
        });
        group.MapPost("/drivers/{id:long}/payouts", (long id, PayoutInput input) =>
        {
            if (Store.GetDriver(id) is null) return Results.NotFound();
            if (input.Amount is < 1 or > 1000000000 || string.IsNullOrWhiteSpace(input.Note) || input.Note.Length > 200)
                return Results.BadRequest(new { error = "Thông tin thanh toán không hợp lệ." });
            return Store.AddPayout(id,input.Amount,input.Note.Trim()) ? Results.NoContent() :
                Results.Conflict(new { error = "Số tiền vượt hoa hồng còn phải trả." });
        });
    }

    private static IResult SaveRoute(long? id, RouteInput input)
    {
        if (string.IsNullOrWhiteSpace(input.Name) || input.Name.Length > 100 ||
            string.IsNullOrWhiteSpace(input.Pickup) || input.Pickup.Length > 200 ||
            string.IsNullOrWhiteSpace(input.Destination) || input.Destination.Length > 200 ||
            input.Stops?.Length > 1000 || !TimeOnly.TryParseExact(input.Schedule,"HH:mm",out _) ||
            input.FixedFare is < 1 or > 100000000)
            return Results.BadRequest(new { error = "Thông tin tuyến không hợp lệ." });
        var route = Store.SaveRoute(id,input.Name.Trim(),input.Pickup.Trim(),input.Destination.Trim(),
            input.Stops?.Trim() ?? "",input.Schedule,input.FixedFare);
        return route is null ? Results.NotFound() : Results.Ok(route);
    }

    public sealed record QuoteInput(long UserId,string Pickup,string Destination,double DistanceKm,string? PromoCode);
    public sealed record CustomerInput(string Segment,string? Agency);
    public sealed record RouteInput(string Name,string Pickup,string Destination,string? Stops,string Schedule,long FixedFare);
    public sealed record PromotionInput(int Percent,string Expires,bool Active);
    public sealed record ShiftInput(string Date,string Start,string End);
    public sealed record AttendanceInput(bool CheckIn);
    public sealed record FeedbackInput(string Kind,int? Rating,string Note);
    public sealed record LocationInput(double Latitude,double Longitude);
    public sealed record PayoutInput(long Amount,string Note);
}
