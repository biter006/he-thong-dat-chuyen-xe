namespace Shared;

public sealed record OperationalAlert(string Type, string Message);
public sealed record DashboardSummary(string Date, long Requested, long NewTrips, long Running, long Matched,
    long AvailableDrivers, long BusyDrivers, long Revenue, double CancellationRate, List<OperationalAlert> Alerts);
public sealed record Expense(long Id, string Category, long Amount, string Date, string Note);
public sealed record FinanceReport(string From, string To, long Revenue, long Expenses, long Commission,
    long Net, int CommissionPercent, List<Expense> Items);
public sealed record FareSettings(long BaseFare, long PerKm);

public static partial class Store
{
    public static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow.AddHours(7));

    private static long Setting(string name, long fallback, long maximum)
        => long.TryParse(Environment.GetEnvironmentVariable(name), out var value) && value >= 0 && value <= maximum
            ? value : fallback;

    public static FareSettings FareConfiguration() => new(
        Setting("FARE_BASE_VND", 10000, 10000000), Setting("FARE_PER_KM_VND", 12000, 1000000));

    private static long CalculateFare(double distanceKm)
    {
        var settings = FareConfiguration();
        return checked(settings.BaseFare + (long)Math.Round(distanceKm * settings.PerKm, MidpointRounding.AwayFromZero));
    }

    private static long Scalar(Microsoft.Data.Sqlite.SqliteConnection connection, string sql,
        params (string Name, object? Value)[] values)
    {
        using var command = Command(connection, sql, values);
        return Convert.ToInt64(command.ExecuteScalar() ?? 0);
    }

    public static DashboardSummary Dashboard()
    {
        using var connection = Open();
        var today = Today.ToString("yyyy-MM-dd");
        var soon = Today.AddDays(30).ToString("yyyy-MM-dd");
        var newTrips = Scalar(connection, "SELECT COUNT(*) FROM trips WHERE date(created_at, '+7 hours') = $day", ("$day", today));
        var cancelled = Scalar(connection, "SELECT COUNT(*) FROM trips WHERE status = 'Cancelled' AND date(created_at, '+7 hours') = $day", ("$day", today));
        var requested = Scalar(connection, "SELECT COUNT(*) FROM trips WHERE status = 'Requested'");
        var running = Scalar(connection, "SELECT COUNT(*) FROM trips WHERE status = 'InProgress'");
        var matched = Scalar(connection, "SELECT COUNT(*) FROM trips WHERE status = 'Matched'");
        var drivers = Drivers();
        var available = drivers.LongCount(driver => driver.Available);
        var busy = Scalar(connection, "SELECT COUNT(DISTINCT driver_id) FROM trips WHERE status IN ('Matched','InProgress')");
        var revenue = Scalar(connection, "SELECT COALESCE(SUM(fare),0) FROM trips WHERE payment_status = 'Paid' AND date(paid_at, '+7 hours') = $day", ("$day", today));
        var alerts = new List<OperationalAlert>();
        if (requested > 0) alerts.Add(new("Waiting", $"{requested} chuyến đang chờ điều phối."));
        foreach (var driver in drivers.Where(d => d.Status == "Active"))
        {
            if (string.IsNullOrWhiteSpace(driver.LicenseNumber) || string.IsNullOrWhiteSpace(driver.LicenseExpiry))
                alerts.Add(new("License", $"{driver.Name} thiếu thông tin giấy phép."));
            else if (string.CompareOrdinal(driver.LicenseExpiry, soon) <= 0)
                alerts.Add(new("License", $"Giấy phép của {driver.Name} hết hạn ngày {driver.LicenseExpiry}."));
        }
        foreach (var vehicle in Vehicles())
        {
            if (string.IsNullOrWhiteSpace(vehicle.NextMaintenance))
                alerts.Add(new("Maintenance", $"Xe {vehicle.Plate} chưa có lịch bảo dưỡng."));
            else if (string.CompareOrdinal(vehicle.NextMaintenance, soon) <= 0)
                alerts.Add(new("Maintenance", $"Xe {vehicle.Plate} cần bảo dưỡng ngày {vehicle.NextMaintenance}."));
        }
        return new(today, requested, newTrips, running, matched, available, busy, revenue,
            newTrips == 0 ? 0 : Math.Round(100.0 * cancelled / newTrips, 1), alerts);
    }

    public static FinanceReport Finance(DateOnly from, DateOnly to)
    {
        using var connection = Open();
        var start = from.ToString("yyyy-MM-dd");
        var end = to.ToString("yyyy-MM-dd");
        var revenue = Scalar(connection, """
            SELECT COALESCE(SUM(fare),0) FROM trips
            WHERE payment_status = 'Paid' AND date(paid_at, '+7 hours') BETWEEN $from AND $to
            """, ("$from", start), ("$to", end));
        using var command = Command(connection, """
            SELECT id, category, amount, expense_date, note FROM expenses
            WHERE expense_date BETWEEN $from AND $to ORDER BY expense_date DESC, id DESC
            """, ("$from", start), ("$to", end));
        using var reader = command.ExecuteReader();
        var items = new List<Expense>();
        while (reader.Read()) items.Add(new(reader.GetInt64(0), reader.GetString(1), reader.GetInt64(2),
            reader.GetString(3), reader.GetString(4)));
        var expenses = items.Sum(item => item.Amount);
        var percent = (int)Setting("COMMISSION_PERCENT", 15, 100);
        var commission = revenue * percent / 100;
        return new(start, end, revenue, expenses, commission, revenue - expenses - commission, percent, items);
    }

    public static OperationResult<Expense> AddExpense(string category, long amount, DateOnly date, string note)
    {
        using var connection = Open();
        using var command = Command(connection, """
            INSERT INTO expenses(category, amount, expense_date, note) VALUES ($category, $amount, $date, $note);
            SELECT last_insert_rowid();
            """, ("$category", category), ("$amount", amount), ("$date", date.ToString("yyyy-MM-dd")), ("$note", note));
        var id = Convert.ToInt64(command.ExecuteScalar());
        return new(new(id, category, amount, date.ToString("yyyy-MM-dd"), note), null);
    }

    public static OperationResult<Trip> MarkPaid(long tripId, string method)
    {
        using var connection = Open();
        Execute(connection, "BEGIN IMMEDIATE");
        try
        {
            var trip = ReadTrip(connection, tripId);
            if (trip is null || trip.Status != "Completed" || trip.Fare <= 0)
            {
                Execute(connection, "COMMIT");
                return new(null, "Chỉ đối soát chuyến đã hoàn tất và có cước.");
            }
            if (trip.PaymentStatus != "Paid")
                Execute(connection, """
                    UPDATE trips SET payment_status = 'Paid', paid_at = $now, payment_method = $method WHERE id = $id
                    """, ("$now", DateTimeOffset.UtcNow.ToString("O")), ("$method", method), ("$id", tripId));
            var updated = ReadTrip(connection, tripId);
            Execute(connection, "COMMIT");
            return new(updated, null);
        }
        catch
        {
            Execute(connection, "ROLLBACK");
            throw;
        }
    }

    public static OperationResult<Driver> UpdateDriverProfile(long id, string name, string? phone,
        string? license, string? expiry)
    {
        using var connection = Open();
        using var command = Command(connection, """
            UPDATE drivers SET name = $name, phone = $phone, license_number = $license, license_expiry = $expiry WHERE id = $id
            """, ("$name", name), ("$phone", phone), ("$license", license), ("$expiry", expiry), ("$id", id));
        if (command.ExecuteNonQuery() == 0) return new(null, "Không tìm thấy tài xế.");
        return new(GetDriver(id), null);
    }

    public static OperationResult<Vehicle> SetMaintenance(long id, string? date)
    {
        using var connection = Open();
        using var command = Command(connection, "UPDATE vehicles SET next_maintenance = $date WHERE id = $id",
            ("$date", date), ("$id", id));
        if (command.ExecuteNonQuery() == 0) return new(null, "Không tìm thấy xe.");
        return new(GetVehicle(id), null);
    }
}
