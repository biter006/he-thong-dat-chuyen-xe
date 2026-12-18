using Microsoft.Data.Sqlite;

namespace Shared;

public sealed record Passenger(long Id, string Name);
public sealed record Trip(long Id, long UserId, string PassengerName, string Pickup, string Destination,
    string Status, string CreatedAt, long? DriverId = null, string? DriverName = null,
    long? VehicleId = null, string? VehiclePlate = null);
public sealed record Driver(long Id, string Name, string? Phone, string? LicenseNumber,
    string? LicenseExpiry, string Status, bool Available, long? VehicleId,
    string? VehiclePlate, string? VehicleModel);
public sealed record Vehicle(long Id, string Plate, string Model, int Seats,
    string Status, bool Available, long? DriverId, string? DriverName);
public sealed record OperationResult<T>(T? Value, string? Error);
public sealed record MatchAttempt(bool TripWasWaiting, Trip? AssignedTrip);
public sealed record OutboxMessage(long Id, string RoutingKey, string Payload);
public sealed record LocalAccount(long Id, string Name, string Email, string PasswordHash, string Role, string Status);
public sealed record TripChangedMessage(long TripId, long UserId, string Status, long? DriverId,
    string? DriverName, string? VehiclePlate);

public static class Store
{
    private static string DatabasePath => Environment.GetEnvironmentVariable("DB_PATH") ?? "data/rides-week1.db";
    private static string ConnectionString => new SqliteConnectionStringBuilder
    {
        DataSource = DatabasePath,
        DefaultTimeout = 30
    }.ToString();

    private static SqliteConnection Open()
    {
        var connection = new SqliteConnection(ConnectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA foreign_keys=ON; PRAGMA busy_timeout=30000;";
        command.ExecuteNonQuery();
        return connection;
    }

    private static SqliteCommand Command(SqliteConnection connection, string sql,
        params (string Name, object? Value)[] values)
    {
        var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in values) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return command;
    }

    private static void Execute(SqliteConnection connection, string sql,
        params (string Name, object? Value)[] values)
    {
        using var command = Command(connection, sql, values);
        command.ExecuteNonQuery();
    }

    private static void EnqueueWaitingTrips(SqliteConnection connection)
    {
        using var command = Command(connection, "SELECT id FROM trips WHERE status = 'Requested' ORDER BY id");
        using var reader = command.ExecuteReader();
        var tripIds = new List<long>();
        while (reader.Read()) tripIds.Add(reader.GetInt64(0));
        reader.Close();

        foreach (var tripId in tripIds)
        {
            var payload = System.Text.Json.JsonSerializer.Serialize(new { tripId });
            Execute(connection, "INSERT INTO outbox(routing_key, payload) VALUES ('trip.match', $payload)", ("$payload", payload));
        }
    }

    private static bool HasColumn(SqliteConnection connection, string table, string column)
    {
        using var command = connection.CreateCommand();
        command.CommandText = $"PRAGMA table_info({table})";
        using var reader = command.ExecuteReader();
        while (reader.Read())
            if (string.Equals(reader.GetString(1), column, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    public static void Init()
    {
        var path = Path.GetFullPath(DatabasePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var connection = Open();
        Execute(connection, "BEGIN IMMEDIATE");

        try
        {
            Execute(connection, """
            CREATE TABLE IF NOT EXISTS passengers (
                id INTEGER PRIMARY KEY,
                name TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS vehicles (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                plate TEXT NOT NULL UNIQUE,
                model TEXT NOT NULL,
                seats INTEGER NOT NULL CHECK(seats > 0),
                status TEXT NOT NULL DEFAULT 'Available'
            );
            CREATE TABLE IF NOT EXISTS drivers (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                name TEXT NOT NULL,
                phone TEXT,
                license_number TEXT,
                license_expiry TEXT,
                status TEXT NOT NULL DEFAULT 'Active',
                vehicle_id INTEGER UNIQUE REFERENCES vehicles(id)
            );
            CREATE TABLE IF NOT EXISTS trips (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                user_id INTEGER NOT NULL REFERENCES passengers(id),
                pickup TEXT NOT NULL,
                destination TEXT NOT NULL,
                status TEXT NOT NULL,
                created_at TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS outbox (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                routing_key TEXT NOT NULL,
                payload TEXT NOT NULL,
                sent INTEGER NOT NULL DEFAULT 0
            );
            CREATE TABLE IF NOT EXISTS accounts (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                name TEXT NOT NULL,
                email TEXT NOT NULL COLLATE NOCASE UNIQUE,
                password_hash TEXT NOT NULL,
                role TEXT NOT NULL,
                status TEXT NOT NULL,
                created_at TEXT NOT NULL
            );
            INSERT OR IGNORE INTO passengers(id, name) VALUES (1, 'Nguyễn An'), (2, 'Trần Bình');
            """);

            if (!HasColumn(connection, "trips", "driver_id"))
                Execute(connection, "ALTER TABLE trips ADD COLUMN driver_id INTEGER REFERENCES drivers(id)");
            if (!HasColumn(connection, "trips", "vehicle_id"))
                Execute(connection, "ALTER TABLE trips ADD COLUMN vehicle_id INTEGER REFERENCES vehicles(id)");

            Execute(connection, """
            CREATE INDEX IF NOT EXISTS ix_trips_status_driver ON trips(status, driver_id);
            CREATE INDEX IF NOT EXISTS ix_outbox_pending ON outbox(sent, id);
            INSERT OR IGNORE INTO vehicles(id, plate, model, seats, status)
                VALUES (1, '20A-12345', 'Toyota Vios', 5, 'Assigned'),
                       (2, '20B-67890', 'Mitsubishi Xpander', 7, 'Assigned'),
                       (3, '20C-24680', 'Hyundai Accent', 5, 'Available');
            INSERT OR IGNORE INTO drivers(id, name, phone, license_number, license_expiry, status, vehicle_id)
                VALUES (1, 'Nguyễn Văn Nam', '0901000001', 'B2-001', '2028-12-31', 'Active', 1),
                       (2, 'Lê Thị Hoa', '0901000002', 'B2-002', '2028-10-31', 'Active', 2);
            """);
            Execute(connection, "COMMIT");
        }
        catch
        {
            Execute(connection, "ROLLBACK");
            throw;
        }
    }

    public static List<Passenger> Passengers()
    {
        using var connection = Open();
        using var command = Command(connection, "SELECT id, name FROM passengers ORDER BY id");
        using var reader = command.ExecuteReader();
        var passengers = new List<Passenger>();
        while (reader.Read()) passengers.Add(new(reader.GetInt64(0), reader.GetString(1)));
        return passengers;
    }

    public static bool PassengerExists(long id)
    {
        using var connection = Open();
        using var command = Command(connection, "SELECT EXISTS(SELECT 1 FROM passengers WHERE id = $id)", ("$id", id));
        return Convert.ToInt64(command.ExecuteScalar()) == 1;
    }

    private static Trip? ReadTrip(SqliteConnection connection, long id)
    {
        using var command = Command(connection, """
            SELECT t.id, t.user_id, p.name, t.pickup, t.destination, t.status, t.created_at,
                   t.driver_id, d.name, t.vehicle_id, v.plate
            FROM trips t
            JOIN passengers p ON p.id = t.user_id
            LEFT JOIN drivers d ON d.id = t.driver_id
            LEFT JOIN vehicles v ON v.id = t.vehicle_id
            WHERE t.id = $id
            """, ("$id", id));
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadTrip(reader) : null;
    }

    private static Trip ReadTrip(SqliteDataReader reader) => new(
        reader.GetInt64(0), reader.GetInt64(1), reader.GetString(2), reader.GetString(3),
        reader.GetString(4), reader.GetString(5), reader.GetString(6),
        reader.IsDBNull(7) ? null : reader.GetInt64(7),
        reader.IsDBNull(8) ? null : reader.GetString(8),
        reader.IsDBNull(9) ? null : reader.GetInt64(9),
        reader.IsDBNull(10) ? null : reader.GetString(10));

    private static string TripsQuery => """
        SELECT t.id, t.user_id, p.name, t.pickup, t.destination, t.status, t.created_at,
               t.driver_id, d.name, t.vehicle_id, v.plate
        FROM trips t
        JOIN passengers p ON p.id = t.user_id
        LEFT JOIN drivers d ON d.id = t.driver_id
        LEFT JOIN vehicles v ON v.id = t.vehicle_id
        """;

    public static Trip? Get(long id)
    {
        using var connection = Open();
        return ReadTrip(connection, id);
    }

    public static List<Trip> History(long userId)
    {
        using var connection = Open();
        using var command = Command(connection, TripsQuery + " WHERE t.user_id = $userId ORDER BY t.id DESC", ("$userId", userId));
        using var reader = command.ExecuteReader();
        var trips = new List<Trip>();
        while (reader.Read()) trips.Add(ReadTrip(reader));
        return trips;
    }

    public static List<Trip> AllTrips()
    {
        using var connection = Open();
        using var command = Command(connection, TripsQuery + " ORDER BY t.id DESC");
        using var reader = command.ExecuteReader();
        var trips = new List<Trip>();
        while (reader.Read()) trips.Add(ReadTrip(reader));
        return trips;
    }

    public static Trip Create(long userId, string pickup, string destination)
    {
        using var connection = Open();
        Execute(connection, "BEGIN IMMEDIATE");
        try
        {
            using var command = Command(connection, """
                INSERT INTO trips(user_id, pickup, destination, status, created_at)
                VALUES ($userId, $pickup, $destination, 'Requested', $createdAt);
                SELECT last_insert_rowid();
                """, ("$userId", userId), ("$pickup", pickup), ("$destination", destination),
                ("$createdAt", DateTimeOffset.UtcNow.ToString("O")));
            var id = Convert.ToInt64(command.ExecuteScalar());
            var trip = ReadTrip(connection, id)!;
            var payload = System.Text.Json.JsonSerializer.Serialize(new { tripId = id });
            Execute(connection, "INSERT INTO outbox(routing_key, payload) VALUES ('trip.match', $payload)", ("$payload", payload));
            Execute(connection, "COMMIT");
            return trip;
        }
        catch
        {
            Execute(connection, "ROLLBACK");
            throw;
        }
    }

    public static MatchAttempt TryMatch(long tripId)
    {
        using var connection = Open();
        Execute(connection, "BEGIN IMMEDIATE");
        try
        {
            var trip = ReadTrip(connection, tripId);
            if (trip is null || trip.Status != "Requested")
            {
                Execute(connection, "COMMIT");
                return new(false, null);
            }

            using var command = Command(connection, """
                SELECT d.id, d.vehicle_id
                FROM drivers d
                JOIN vehicles v ON v.id = d.vehicle_id
                WHERE d.status = 'Active'
                  AND v.status = 'Assigned'
                  AND NOT EXISTS (
                      SELECT 1 FROM trips active
                      WHERE active.driver_id = d.id AND active.status IN ('Matched', 'InProgress')
                  )
                ORDER BY d.id
                LIMIT 1
                """);
            using var reader = command.ExecuteReader();
            if (!reader.Read())
            {
                reader.Close();
                Execute(connection, "COMMIT");
                return new(true, null);
            }

            var driverId = reader.GetInt64(0);
            var vehicleId = reader.GetInt64(1);
            reader.Close();
            Execute(connection, "UPDATE trips SET status = 'Matched', driver_id = $driverId, vehicle_id = $vehicleId WHERE id = $tripId",
                ("$driverId", driverId), ("$vehicleId", vehicleId), ("$tripId", tripId));
            var assignedTrip = ReadTrip(connection, tripId)!;
            EnqueueTripChanged(connection, assignedTrip);
            Execute(connection, "COMMIT");
            return new(true, assignedTrip);
        }
        catch
        {
            Execute(connection, "ROLLBACK");
            throw;
        }
    }

    public static List<OutboxMessage> PendingMessages()
    {
        using var connection = Open();
        using var command = Command(connection, "SELECT id, routing_key, payload FROM outbox WHERE sent = 0 ORDER BY id LIMIT 100");
        using var reader = command.ExecuteReader();
        var messages = new List<OutboxMessage>();
        while (reader.Read()) messages.Add(new(reader.GetInt64(0), reader.GetString(1), reader.GetString(2)));
        return messages;
    }

    public static void MarkMessageSent(long id)
    {
        using var connection = Open();
        Execute(connection, "UPDATE outbox SET sent = 1 WHERE id = $id", ("$id", id));
    }

    public static LocalAccount? FindAccountByEmail(string email)
    {
        using var connection = Open();
        using var command = Command(connection,
            "SELECT id, name, email, password_hash, role, status FROM accounts WHERE email = $email COLLATE NOCASE",
            ("$email", email.Trim()));
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadAccount(reader) : null;
    }

    public static LocalAccount? CreateAccount(string name, string email, string passwordHash, string role)
    {
        using var connection = Open();
        try
        {
            using var command = Command(connection, """
                INSERT INTO accounts(name, email, password_hash, role, status, created_at)
                VALUES ($name, $email, $passwordHash, $role, 'Active', $createdAt);
                SELECT last_insert_rowid();
                """, ("$name", name.Trim()), ("$email", email.Trim()), ("$passwordHash", passwordHash),
                ("$role", role), ("$createdAt", DateTimeOffset.UtcNow.ToString("O")));
            var id = Convert.ToInt64(command.ExecuteScalar());
            return FindAccountById(id);
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 19)
        {
            return null;
        }
    }

    public static LocalAccount? FindAccountById(long id)
    {
        using var connection = Open();
        using var command = Command(connection,
            "SELECT id, name, email, password_hash, role, status FROM accounts WHERE id = $id", ("$id", id));
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadAccount(reader) : null;
    }

    private static LocalAccount ReadAccount(SqliteDataReader reader) => new(
        reader.GetInt64(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
        reader.GetString(4), reader.GetString(5));

    public static LocalAccount? EnsureAdmin(string email, string passwordHash)
    {
        var existing = FindAccountByEmail(email);
        return existing ?? CreateAccount("Quản trị viên", email, passwordHash, "Admin");
    }

    private static void EnqueueTripChanged(SqliteConnection connection, Trip trip)
    {
        var message = new TripChangedMessage(trip.Id, trip.UserId, trip.Status,
            trip.DriverId, trip.DriverName, trip.VehiclePlate);
        var payload = System.Text.Json.JsonSerializer.Serialize(message);
        Execute(connection, "INSERT INTO outbox(routing_key, payload) VALUES ('trip.status', $payload)", ("$payload", payload));
    }

    public static List<Driver> Drivers()
    {
        using var connection = Open();
        using var command = Command(connection, """
            SELECT d.id, d.name, d.phone, d.license_number, d.license_expiry, d.status,
                   CASE WHEN d.status = 'Active' AND d.vehicle_id IS NOT NULL AND NOT EXISTS(
                       SELECT 1 FROM trips t WHERE t.driver_id = d.id AND t.status IN ('Matched','InProgress')
                   ) THEN 1 ELSE 0 END,
                   d.vehicle_id, v.plate, v.model
            FROM drivers d LEFT JOIN vehicles v ON v.id = d.vehicle_id
            ORDER BY d.id
            """);
        using var reader = command.ExecuteReader();
        var drivers = new List<Driver>();
        while (reader.Read()) drivers.Add(new(
            reader.GetInt64(0), reader.GetString(1), NullableString(reader, 2), NullableString(reader, 3),
            NullableString(reader, 4), reader.GetString(5), reader.GetInt64(6) == 1,
            reader.IsDBNull(7) ? null : reader.GetInt64(7), NullableString(reader, 8), NullableString(reader, 9)));
        return drivers;
    }

    public static Driver? GetDriver(long id) => Drivers().SingleOrDefault(driver => driver.Id == id);

    public static List<Vehicle> Vehicles()
    {
        using var connection = Open();
        using var command = Command(connection, """
            SELECT v.id, v.plate, v.model, v.seats,
                   CASE WHEN EXISTS(SELECT 1 FROM trips t WHERE t.vehicle_id = v.id AND t.status IN ('Matched','InProgress'))
                        THEN 'Busy' ELSE v.status END,
                   CASE WHEN v.status = 'Assigned' AND d.status = 'Active' AND NOT EXISTS(
                       SELECT 1 FROM trips t WHERE t.vehicle_id = v.id AND t.status IN ('Matched','InProgress')
                   ) THEN 1 ELSE 0 END,
                   d.id, d.name
            FROM vehicles v LEFT JOIN drivers d ON d.vehicle_id = v.id
            ORDER BY v.id
            """);
        using var reader = command.ExecuteReader();
        var vehicles = new List<Vehicle>();
        while (reader.Read()) vehicles.Add(new(
            reader.GetInt64(0), reader.GetString(1), reader.GetString(2), checked((int)reader.GetInt64(3)),
            reader.GetString(4), reader.GetInt64(5) == 1,
            reader.IsDBNull(6) ? null : reader.GetInt64(6), NullableString(reader, 7)));
        return vehicles;
    }

    public static Vehicle? GetVehicle(long id) => Vehicles().SingleOrDefault(vehicle => vehicle.Id == id);

    private static string? NullableString(SqliteDataReader reader, int index) => reader.IsDBNull(index) ? null : reader.GetString(index);

    public static OperationResult<Vehicle> CreateVehicle(string plate, string model, int seats)
    {
        using var connection = Open();
        try
        {
            using var command = Command(connection,
                "INSERT INTO vehicles(plate, model, seats, status) VALUES ($plate, $model, $seats, 'Available'); SELECT last_insert_rowid();",
                ("$plate", plate), ("$model", model), ("$seats", seats));
            var id = Convert.ToInt64(command.ExecuteScalar());
            return new(Vehicles().Single(vehicle => vehicle.Id == id), null);
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 19)
        {
            return new(null, "Biển số xe đã tồn tại hoặc thông tin xe không hợp lệ.");
        }
    }

    public static OperationResult<Driver> CreateDriver(string name, string? phone, string? licenseNumber, string? licenseExpiry)
    {
        using var connection = Open();
        using var command = Command(connection, """
            INSERT INTO drivers(name, phone, license_number, license_expiry, status)
            VALUES ($name, $phone, $license, $expiry, 'Active');
            SELECT last_insert_rowid();
            """, ("$name", name), ("$phone", phone), ("$license", licenseNumber), ("$expiry", licenseExpiry));
        var id = Convert.ToInt64(command.ExecuteScalar());
        return new(Drivers().Single(driver => driver.Id == id), null);
    }

    public static OperationResult<Driver> SetDriverVehicle(long driverId, long? vehicleId)
    {
        using var connection = Open();
        Execute(connection, "BEGIN IMMEDIATE");
        try
        {
            long? previousVehicleId;
            using (var check = Command(connection, "SELECT status FROM drivers WHERE id = $id", ("$id", driverId)))
            {
                var status = check.ExecuteScalar() as string;
                if (status is null) { Execute(connection, "COMMIT"); return new(null, "Không tìm thấy tài xế."); }
                using var oldVehicle = Command(connection, "SELECT vehicle_id FROM drivers WHERE id = $id", ("$id", driverId));
                var oldValue = oldVehicle.ExecuteScalar();
                previousVehicleId = oldValue is null or DBNull ? null : Convert.ToInt64(oldValue);
                using var busy = Command(connection, "SELECT EXISTS(SELECT 1 FROM trips WHERE driver_id = $id AND status IN ('Matched','InProgress'))", ("$id", driverId));
                if (Convert.ToInt64(busy.ExecuteScalar()) == 1) { Execute(connection, "COMMIT"); return new(null, "Không thể đổi xe khi tài xế đang có chuyến."); }
            }
            if (vehicleId.HasValue)
            {
                using var vehicle = Command(connection, "SELECT status FROM vehicles WHERE id = $id", ("$id", vehicleId.Value));
                if (vehicle.ExecuteScalar() is not string vehicleStatus) { Execute(connection, "COMMIT"); return new(null, "Không tìm thấy xe."); }
                using var inUse = Command(connection, "SELECT EXISTS(SELECT 1 FROM trips WHERE vehicle_id = $id AND status IN ('Matched','InProgress'))", ("$id", vehicleId.Value));
                using var assigned = Command(connection, "SELECT EXISTS(SELECT 1 FROM drivers WHERE vehicle_id = $id AND id <> $driverId)", ("$id", vehicleId.Value), ("$driverId", driverId));
                if (vehicleStatus == "Unavailable" || Convert.ToInt64(inUse.ExecuteScalar()) == 1 || Convert.ToInt64(assigned.ExecuteScalar()) == 1)
                { Execute(connection, "COMMIT"); return new(null, "Xe đang được sử dụng hoặc đã gán cho tài xế khác."); }
            }
            Execute(connection, "UPDATE drivers SET vehicle_id = $vehicleId WHERE id = $driverId", ("$vehicleId", vehicleId), ("$driverId", driverId));
            Execute(connection, "UPDATE vehicles SET status = CASE WHEN id = $vehicleId THEN 'Assigned' ELSE 'Available' END WHERE id = $vehicleId OR id = $previousVehicleId",
                ("$vehicleId", vehicleId), ("$previousVehicleId", previousVehicleId));
            EnqueueWaitingTrips(connection);
            Execute(connection, "COMMIT");
            return new(GetDriver(driverId), null);
        }
        catch
        {
            Execute(connection, "ROLLBACK");
            throw;
        }
    }

    public static OperationResult<Driver> SetDriverStatus(long driverId, string status)
    {
        if (status is not ("Active" or "Inactive")) return new(null, "Trạng thái tài xế không hợp lệ.");
        using var connection = Open();
        Execute(connection, "BEGIN IMMEDIATE");
        try
        {
            using var exists = Command(connection, "SELECT EXISTS(SELECT 1 FROM drivers WHERE id = $id)", ("$id", driverId));
            if (Convert.ToInt64(exists.ExecuteScalar()) == 0)
            { Execute(connection, "COMMIT"); return new(null, "Không tìm thấy tài xế."); }
            using var busy = Command(connection, "SELECT EXISTS(SELECT 1 FROM trips WHERE driver_id = $id AND status IN ('Matched','InProgress'))", ("$id", driverId));
            if (Convert.ToInt64(busy.ExecuteScalar()) == 1)
            { Execute(connection, "COMMIT"); return new(null, "Tài xế đang có chuyến, hãy hoàn tất hoặc hủy chuyến trước."); }
            Execute(connection, "UPDATE drivers SET status = $status WHERE id = $id", ("$status", status), ("$id", driverId));
            if (status == "Active") EnqueueWaitingTrips(connection);
            Execute(connection, "COMMIT");
            return new(GetDriver(driverId), null);
        }
        catch
        {
            Execute(connection, "ROLLBACK");
            throw;
        }
    }

    public static OperationResult<Trip> Assign(long tripId, long driverId)
    {
        using var connection = Open();
        Execute(connection, "BEGIN IMMEDIATE");
        try
        {
            var trip = ReadTrip(connection, tripId);
            if (trip is null) { Execute(connection, "COMMIT"); return new(null, "Không tìm thấy chuyến xe."); }
            if (trip.Status != "Requested") { Execute(connection, "COMMIT"); return new(null, "Chỉ có thể phân công chuyến đang chờ."); }
            using var driverCommand = Command(connection, """
                SELECT d.vehicle_id, d.status,
                       EXISTS(SELECT 1 FROM trips t WHERE t.driver_id = d.id AND t.status IN ('Matched','InProgress'))
                FROM drivers d WHERE d.id = $driverId
                """, ("$driverId", driverId));
            using var driverReader = driverCommand.ExecuteReader();
            if (!driverReader.Read()) { driverReader.Close(); Execute(connection, "COMMIT"); return new(null, "Không tìm thấy tài xế."); }
            var vehicleId = driverReader.IsDBNull(0) ? (long?)null : driverReader.GetInt64(0);
            var active = driverReader.GetString(1) == "Active";
            var busy = driverReader.GetInt64(2) == 1;
            driverReader.Close();
            if (!active) { Execute(connection, "COMMIT"); return new(null, "Tài xế đang tạm nghỉ."); }
            if (!vehicleId.HasValue) { Execute(connection, "COMMIT"); return new(null, "Hãy gán xe cho tài xế trước khi phân công."); }
            if (busy) { Execute(connection, "COMMIT"); return new(null, "Tài xế đang có chuyến khác."); }
            using var vehicleCheck = Command(connection, "SELECT status FROM vehicles WHERE id = $id", ("$id", vehicleId.Value));
            if (vehicleCheck.ExecuteScalar() as string != "Assigned") { Execute(connection, "COMMIT"); return new(null, "Xe của tài xế chưa sẵn sàng."); }

            Execute(connection, "UPDATE trips SET status = 'Matched', driver_id = $driverId, vehicle_id = $vehicleId WHERE id = $tripId",
                ("$driverId", driverId), ("$vehicleId", vehicleId.Value), ("$tripId", tripId));
            var assignedTrip = ReadTrip(connection, tripId)!;
            EnqueueTripChanged(connection, assignedTrip);
            Execute(connection, "COMMIT");
            return new(assignedTrip, null);
        }
        catch
        {
            Execute(connection, "ROLLBACK");
            throw;
        }
    }

    public static OperationResult<Trip> ChangeTripStatus(long tripId, string status)
    {
        using var connection = Open();
        Execute(connection, "BEGIN IMMEDIATE");
        try
        {
            var trip = ReadTrip(connection, tripId);
            if (trip is null) { Execute(connection, "COMMIT"); return new(null, "Không tìm thấy chuyến xe."); }
            var allowed = (trip.Status, status) is ("Requested", "Cancelled")
                or ("Matched", "InProgress") or ("Matched", "Cancelled")
                or ("InProgress", "Completed") or ("InProgress", "Cancelled");
            if (!allowed) { Execute(connection, "COMMIT"); return new(null, "Không thể chuyển trạng thái chuyến như vậy."); }
            Execute(connection, "UPDATE trips SET status = $status WHERE id = $id", ("$status", status), ("$id", tripId));
            if (status is "Completed" or "Cancelled") EnqueueWaitingTrips(connection);
            var updated = ReadTrip(connection, tripId)!;
            EnqueueTripChanged(connection, updated);
            Execute(connection, "COMMIT");
            return new(updated, null);
        }
        catch
        {
            Execute(connection, "ROLLBACK");
            throw;
        }
    }
}
