using Microsoft.Data.Sqlite;

namespace Shared;

public sealed record FareQuote(long Fare, long Discount, string? PromoCode);
public sealed record RoutePlan(long Id, string Name, string Pickup, string Destination, string Stops, string Schedule, long FixedFare);
public sealed record Promotion(string Code, int Percent, string Expires, bool Active);
public sealed record DriverShift(long Id, long DriverId, string Date, string Start, string End, string? CheckedIn, string? CheckedOut);
public sealed record DriverFeedback(long Id, long DriverId, int? Rating, string Kind, string Note, string CreatedAt);
public sealed record DriverLocation(long DriverId, double Latitude, double Longitude, string UpdatedAt);
public sealed record DriverPayout(long Id, long DriverId, long Amount, string PaidAt, string Note);
public sealed record DriverSummary(long DriverId, long Trips, double Kilometers, double? Rating, long Earned, long Paid);

public static partial class Store
{
    private static List<T> Query<T>(SqliteConnection connection, string sql, Func<SqliteDataReader, T> map,
        params (string Name, object? Value)[] values)
    {
        using var command = Command(connection, sql, values);
        using var reader = command.ExecuteReader();
        var result = new List<T>();
        while (reader.Read()) result.Add(map(reader));
        return result;
    }

    public static List<RoutePlan> Routes()
    {
        using var connection = Open();
        return Query(connection, "SELECT id,name,pickup,destination,stops,schedule,fixed_fare FROM routes ORDER BY id",
            r => new RoutePlan(r.GetInt64(0),r.GetString(1),r.GetString(2),r.GetString(3),r.GetString(4),r.GetString(5),r.GetInt64(6)));
    }

    public static RoutePlan? SaveRoute(long? id, string name, string pickup, string destination, string stops, string schedule, long fare)
    {
        using var connection = Open();
        if (id.HasValue)
        {
            using var update = Command(connection, "UPDATE routes SET name=$name,pickup=$pickup,destination=$destination,stops=$stops,schedule=$schedule,fixed_fare=$fare WHERE id=$id",
                ("$name",name),("$pickup",pickup),("$destination",destination),("$stops",stops),("$schedule",schedule),("$fare",fare),("$id",id));
            if (update.ExecuteNonQuery() == 0) return null;
        }
        else
        {
            using var command = Command(connection, """
                INSERT INTO routes(name,pickup,destination,stops,schedule,fixed_fare) VALUES($name,$pickup,$destination,$stops,$schedule,$fare);
                SELECT last_insert_rowid();
                """, ("$name",name),("$pickup",pickup),("$destination",destination),("$stops",stops),("$schedule",schedule),("$fare",fare));
            id = Convert.ToInt64(command.ExecuteScalar());
        }
        return new(id.Value,name,pickup,destination,stops,schedule,fare);
    }

    public static List<Promotion> Promotions()
    {
        using var connection = Open();
        return Query(connection, "SELECT code,percent,expires,active FROM promotions ORDER BY code",
            r => new Promotion(r.GetString(0),r.GetInt32(1),r.GetString(2),r.GetInt32(3)==1));
    }

    public static void SavePromotion(string code, int percent, DateOnly expires, bool active)
    {
        using var connection = Open();
        Execute(connection, """
            INSERT INTO promotions(code,percent,expires,active) VALUES($code,$percent,$expires,$active)
            ON CONFLICT(code) DO UPDATE SET percent=excluded.percent,expires=excluded.expires,active=excluded.active
            """, ("$code",code),("$percent",percent),("$expires",expires.ToString("yyyy-MM-dd")),("$active",active ? 1 : 0));
    }

    public static OperationResult<Passenger> UpdatePassenger(long id, string segment, string? agency)
    {
        using var connection = Open();
        using var command = Command(connection, "UPDATE passengers SET segment=$segment,agency=$agency WHERE id=$id",
            ("$segment",segment),("$agency",agency),("$id",id));
        if (command.ExecuteNonQuery()==0) return new(null,"Không tìm thấy hành khách.");
        return new(Passengers().Single(p => p.Id==id),null);
    }

    public static OperationResult<FareQuote> Quote(long userId, string pickup, string destination, double distance, string? promo)
    {
        using var connection = Open();
        return Quote(connection,userId,pickup,destination,distance,promo);
    }

    private static OperationResult<FareQuote> Quote(SqliteConnection connection, long userId, string pickup,
        string destination, double distance, string? promo)
    {
        using var segmentCommand = Command(connection,"SELECT segment FROM passengers WHERE id=$id",("$id",userId));
        var segment = segmentCommand.ExecuteScalar() as string;
        if (segment is null) return new(null,"Không tìm thấy hành khách.");
        using var route = Command(connection, """
            SELECT fixed_fare FROM routes WHERE pickup=$pickup COLLATE NOCASE AND destination=$destination COLLATE NOCASE
            ORDER BY id LIMIT 1
            """, ("$pickup",pickup),("$destination",destination));
        var fixedFare = route.ExecuteScalar();
        var fare = fixedFare is not null ? Convert.ToInt64(fixedFare) : CalculateFare(distance);
        var percent = segment == "VIP" ? 5 : 0;
        promo = string.IsNullOrWhiteSpace(promo) ? null : promo.Trim().ToUpperInvariant();
        if (promo is not null)
        {
            using var command = Command(connection,
                "SELECT percent FROM promotions WHERE code=$code AND active=1 AND expires >= $today",
                ("$code",promo),("$today",Today.ToString("yyyy-MM-dd")));
            var value = command.ExecuteScalar();
            if (value is null) return new(null,"Mã ưu đãi không hợp lệ hoặc đã hết hạn.");
            percent += Convert.ToInt32(value);
        }
        var discount = fare * Math.Min(percent,100) / 100;
        return new(new(fare-discount,discount,promo),null);
    }

    public static List<DriverShift> Shifts()
    {
        using var connection = Open();
        return Query(connection, "SELECT id,driver_id,work_date,start_time,end_time,checked_in_at,checked_out_at FROM driver_shifts ORDER BY work_date DESC,id DESC LIMIT 200",
            r => new DriverShift(r.GetInt64(0),r.GetInt64(1),r.GetString(2),r.GetString(3),r.GetString(4),NullableString(r,5),NullableString(r,6)));
    }

    public static DriverShift AddShift(long driverId, DateOnly date, string start, string end)
    {
        using var connection = Open();
        using var command = Command(connection, """
            INSERT INTO driver_shifts(driver_id,work_date,start_time,end_time) VALUES($driver,$date,$start,$end);
            SELECT last_insert_rowid();
            """, ("$driver",driverId),("$date",date.ToString("yyyy-MM-dd")),("$start",start),("$end",end));
        return new(Convert.ToInt64(command.ExecuteScalar()),driverId,date.ToString("yyyy-MM-dd"),start,end,null,null);
    }

    public static bool SetShiftAttendance(long id, bool checkIn)
    {
        using var connection = Open();
        var sql = checkIn
            ? "UPDATE driver_shifts SET checked_in_at=$now WHERE id=$id AND checked_in_at IS NULL"
            : "UPDATE driver_shifts SET checked_out_at=$now WHERE id=$id AND checked_in_at IS NOT NULL AND checked_out_at IS NULL";
        using var command = Command(connection,sql,("$now",DateTimeOffset.UtcNow.ToString("O")),("$id",id));
        return command.ExecuteNonQuery()==1;
    }

    public static List<DriverFeedback> Feedback()
    {
        using var connection = Open();
        return Query(connection, "SELECT id,driver_id,rating,kind,note,created_at FROM driver_feedback ORDER BY id DESC LIMIT 200",
            r => new DriverFeedback(r.GetInt64(0),r.GetInt64(1),r.IsDBNull(2)?null:r.GetInt32(2),r.GetString(3),r.GetString(4),r.GetString(5)));
    }

    public static void AddFeedback(long driverId, int? rating, string kind, string note)
    {
        using var connection = Open();
        Execute(connection,"INSERT INTO driver_feedback(driver_id,rating,kind,note,created_at) VALUES($driver,$rating,$kind,$note,$now)",
            ("$driver",driverId),("$rating",rating),("$kind",kind),("$note",note),("$now",DateTimeOffset.UtcNow.ToString("O")));
    }

    public static List<DriverLocation> Locations()
    {
        using var connection = Open();
        return Query(connection,"SELECT driver_id,latitude,longitude,updated_at FROM driver_locations",
            r => new DriverLocation(r.GetInt64(0),r.GetDouble(1),r.GetDouble(2),r.GetString(3)));
    }

    public static void SetLocation(long driverId, double latitude, double longitude)
    {
        using var connection = Open();
        Execute(connection, """
            INSERT INTO driver_locations(driver_id,latitude,longitude,updated_at) VALUES($driver,$lat,$lon,$now)
            ON CONFLICT(driver_id) DO UPDATE SET latitude=excluded.latitude,longitude=excluded.longitude,updated_at=excluded.updated_at
            """, ("$driver",driverId),("$lat",latitude),("$lon",longitude),("$now",DateTimeOffset.UtcNow.ToString("O")));
    }

    public static List<DriverSummary> DriverSummaries()
    {
        using var connection = Open();
        var percent = Setting("COMMISSION_PERCENT",15,100);
        return Query(connection, """
            SELECT d.id,
              (SELECT COUNT(*) FROM trips t WHERE t.driver_id=d.id AND t.status='Completed'),
              COALESCE((SELECT SUM(distance_km) FROM trips t WHERE t.driver_id=d.id AND t.status='Completed'),0),
              (SELECT AVG(rating) FROM driver_feedback f WHERE f.driver_id=d.id AND f.kind='Rating'),
              COALESCE((SELECT SUM(fare) FROM trips t WHERE t.driver_id=d.id AND t.payment_status='Paid'),0),
              COALESCE((SELECT SUM(amount) FROM driver_payouts p WHERE p.driver_id=d.id),0)
            FROM drivers d ORDER BY d.id
            """, r => new DriverSummary(r.GetInt64(0),r.GetInt64(1),r.GetDouble(2),
                r.IsDBNull(3)?null:r.GetDouble(3),r.GetInt64(4)*percent/100,r.GetInt64(5)));
    }

    public static List<DriverPayout> Payouts()
    {
        using var connection = Open();
        return Query(connection,"SELECT id,driver_id,amount,paid_at,note FROM driver_payouts ORDER BY id DESC LIMIT 200",
            r => new DriverPayout(r.GetInt64(0),r.GetInt64(1),r.GetInt64(2),r.GetString(3),r.GetString(4)));
    }

    public static bool AddPayout(long driverId, long amount, string note)
    {
        using var connection = Open();
        Execute(connection,"BEGIN IMMEDIATE");
        try
        {
            var percent = Setting("COMMISSION_PERCENT",15,100);
            var earned = Scalar(connection,"SELECT COALESCE(SUM(fare),0) FROM trips WHERE driver_id=$id AND payment_status='Paid'",("$id",driverId))*percent/100;
            var paid = Scalar(connection,"SELECT COALESCE(SUM(amount),0) FROM driver_payouts WHERE driver_id=$id",("$id",driverId));
            if (amount > earned-paid) { Execute(connection,"COMMIT"); return false; }
            Execute(connection,"INSERT INTO driver_payouts(driver_id,amount,paid_at,note) VALUES($id,$amount,$now,$note)",
                ("$id",driverId),("$amount",amount),("$now",DateTimeOffset.UtcNow.ToString("O")),("$note",note));
            Execute(connection,"COMMIT");
            return true;
        }
        catch { Execute(connection,"ROLLBACK"); throw; }
    }
}
