using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace Shared;

public sealed record LocalAccount(string Id, string Name, string Email, string PasswordHash, string Role, string Status, int FailedLogins, string? LockedUntil, long? DriverId, string CreatedAt);
public sealed record AccountView(string Id, string Name, string Email, string Role, string Status, long? DriverId, string CreatedAt);
public sealed record DriverInput(string Name, string? Phone, string? Email, string? NationalId, string? LicenseNumber, string? LicenseExpiry, string? HealthExpiry, string Status, long? VehicleId, string? Zone, double TotalDistanceKm, double WorkHours);
public sealed record VehicleInput(string Plate, string Model, int Seats, string Status, string? InspectionExpiry, string? MaintenanceDue, string? Zone, string? VehicleType);
public sealed record CostInput(string Category, decimal Amount, string? Note, string Date);
public sealed record PaymentInput(decimal GrossAmount, decimal CommissionAmount, decimal BonusAmount, string Period, string? Note);
public sealed record ShiftInput(string StartsAt, string EndsAt, string? Note);
public sealed record AttendanceInput(string Action, string? Note);
public sealed record DriverNoteInput(string Category, string Note);
public sealed record ReviewInput(int Rating, string? Comment);

public static class ManagementStore
{
    static string ConnectionString => new SqliteConnectionStringBuilder
    {
        DataSource = Environment.GetEnvironmentVariable("DB_PATH") ?? "data/rides.db",
        DefaultTimeout = 30
    }.ToString();

    static SqliteConnection Open()
    {
        var connection = new SqliteConnection(ConnectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA busy_timeout=30000; PRAGMA foreign_keys=ON;";
        command.ExecuteNonQuery();
        return connection;
    }

    static SqliteCommand Command(SqliteConnection connection, string sql, params (string Key, object? Value)[] values)
    {
        var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (key, value) in values) command.Parameters.AddWithValue(key, value ?? DBNull.Value);
        return command;
    }

    static int Exec(SqliteConnection connection, string sql, params (string Key, object? Value)[] values)
    {
        using var command = Command(connection, sql, values);
        return command.ExecuteNonQuery();
    }

    static bool HasColumn(SqliteConnection connection, string table, string column)
    {
        using var command = connection.CreateCommand();
        command.CommandText = $"PRAGMA table_info({table})";
        using var reader = command.ExecuteReader();
        while (reader.Read()) if (string.Equals(reader.GetString(1), column, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    static void AddColumn(SqliteConnection connection, string table, string column, string definition)
    {
        if (!HasColumn(connection, table, column)) Exec(connection, $"ALTER TABLE {table} ADD COLUMN {column} {definition}");
    }

    public static void Init()
    {
        var path = Environment.GetEnvironmentVariable("DB_PATH") ?? "data/rides.db";
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        using var connection = Open();
        Init(connection);
    }

    internal static void Init(SqliteConnection connection)
    {
        Exec(connection, "BEGIN IMMEDIATE");
        try
        {
        AddColumn(connection, "drivers", "phone", "TEXT");
        AddColumn(connection, "drivers", "email", "TEXT");
        AddColumn(connection, "drivers", "national_id_protected", "TEXT");
        AddColumn(connection, "drivers", "license_number_protected", "TEXT");
        AddColumn(connection, "drivers", "license_expiry", "TEXT");
        AddColumn(connection, "drivers", "health_expiry", "TEXT");
        AddColumn(connection, "drivers", "status", "TEXT NOT NULL DEFAULT 'Active'");
        AddColumn(connection, "drivers", "vehicle_id", "INTEGER");
        AddColumn(connection, "drivers", "zone", "TEXT");
        AddColumn(connection, "drivers", "total_distance_km", "REAL NOT NULL DEFAULT 0");
        AddColumn(connection, "drivers", "work_hours", "REAL NOT NULL DEFAULT 0");
        AddColumn(connection, "users", "phone", "TEXT");
        AddColumn(connection, "users", "email", "TEXT");
        AddColumn(connection, "users", "customer_type", "TEXT NOT NULL DEFAULT 'Regular'");
        AddColumn(connection, "users", "discount_code", "TEXT");
        AddColumn(connection, "trips", "fare_amount", "REAL");
        AddColumn(connection, "trips", "payment_status", "TEXT NOT NULL DEFAULT 'Unknown'");
        AddColumn(connection, "trips", "vehicle_id", "INTEGER");
        AddColumn(connection, "trips", "zone", "TEXT");

        Exec(connection, """
        CREATE TABLE IF NOT EXISTS vehicles(
          id INTEGER PRIMARY KEY AUTOINCREMENT,
          plate TEXT NOT NULL UNIQUE COLLATE NOCASE,
          model TEXT NOT NULL,
          seats INTEGER NOT NULL CHECK(seats BETWEEN 1 AND 60),
          status TEXT NOT NULL DEFAULT 'Active',
          inspection_expiry TEXT,
          maintenance_due TEXT,
          zone TEXT,
          vehicle_type TEXT NOT NULL DEFAULT 'Standard',
          gps_demo INTEGER NOT NULL DEFAULT 0,
          created_at TEXT NOT NULL
        );
        CREATE TABLE IF NOT EXISTS auth_accounts(
          id TEXT PRIMARY KEY,
          name TEXT NOT NULL,
          email TEXT NOT NULL UNIQUE COLLATE NOCASE,
          password_hash TEXT NOT NULL,
          role TEXT NOT NULL,
          status TEXT NOT NULL DEFAULT 'Active',
          failed_logins INTEGER NOT NULL DEFAULT 0,
          locked_until TEXT,
          driver_id INTEGER,
          created_at TEXT NOT NULL,
          last_login_at TEXT
        );
        CREATE TABLE IF NOT EXISTS trip_history(
          id INTEGER PRIMARY KEY AUTOINCREMENT,
          trip_id INTEGER NOT NULL,
          event TEXT NOT NULL,
          details TEXT NOT NULL,
          actor TEXT NOT NULL,
          created_at TEXT NOT NULL
        );
        CREATE TABLE IF NOT EXISTS driver_shifts(
          id INTEGER PRIMARY KEY AUTOINCREMENT,
          driver_id INTEGER NOT NULL REFERENCES drivers(id),
          starts_at TEXT NOT NULL,
          ends_at TEXT NOT NULL,
          note TEXT,
          created_at TEXT NOT NULL
        );
        CREATE TABLE IF NOT EXISTS driver_attendance(
          id INTEGER PRIMARY KEY AUTOINCREMENT,
          driver_id INTEGER NOT NULL REFERENCES drivers(id),
          work_date TEXT NOT NULL,
          check_in TEXT,
          check_out TEXT,
          note TEXT,
          UNIQUE(driver_id, work_date)
        );
        CREATE TABLE IF NOT EXISTS driver_reviews(
          id INTEGER PRIMARY KEY AUTOINCREMENT,
          driver_id INTEGER NOT NULL REFERENCES drivers(id),
          rating INTEGER NOT NULL CHECK(rating BETWEEN 1 AND 5),
          comment TEXT,
          created_at TEXT NOT NULL
        );
        CREATE TABLE IF NOT EXISTS driver_violations(
          id INTEGER PRIMARY KEY AUTOINCREMENT,
          driver_id INTEGER NOT NULL REFERENCES drivers(id),
          category TEXT NOT NULL,
          note TEXT NOT NULL,
          created_at TEXT NOT NULL
        );
        CREATE TABLE IF NOT EXISTS driver_payments(
          id INTEGER PRIMARY KEY AUTOINCREMENT,
          driver_id INTEGER NOT NULL REFERENCES drivers(id),
          period TEXT NOT NULL,
          gross_amount REAL NOT NULL,
          commission_amount REAL NOT NULL,
          bonus_amount REAL NOT NULL,
          note TEXT,
          created_at TEXT NOT NULL
        );
        CREATE TABLE IF NOT EXISTS operating_costs(
          id INTEGER PRIMARY KEY AUTOINCREMENT,
          category TEXT NOT NULL,
          amount REAL NOT NULL,
          note TEXT,
          cost_date TEXT NOT NULL,
          created_at TEXT NOT NULL
        );
        CREATE INDEX IF NOT EXISTS ix_trips_created_at ON trips(created_at);
        CREATE INDEX IF NOT EXISTS ix_trips_status_driver ON trips(status,driver_id);
        CREATE INDEX IF NOT EXISTS ix_drivers_status_available ON drivers(status,available);
        CREATE INDEX IF NOT EXISTS ix_trip_history_trip_id ON trip_history(trip_id,id DESC);
        CREATE INDEX IF NOT EXISTS ix_shifts_driver_starts ON driver_shifts(driver_id,starts_at);
        """);

        Exec(connection, """
        INSERT OR IGNORE INTO vehicles(plate,model,seats,status,inspection_expiry,maintenance_due,zone,vehicle_type,created_at)
        VALUES
          ('20A-000.01','Toyota Vios',5,'Active',date('now','+180 days'),date('now','+45 days'),'Thái Nguyên','Sedan',@now),
          ('20A-000.02','Mitsubishi Xpander',7,'Active',date('now','+120 days'),date('now','+60 days'),'Thái Nguyên','MPV',@now),
          ('20A-000.03','Ford Transit',16,'Active',date('now','+90 days'),date('now','+20 days'),'Thái Nguyên','Van',@now)
        """, ("@now", DateTimeOffset.UtcNow.ToString("O")));
        Exec(connection, "UPDATE drivers SET vehicle_id=(SELECT id FROM vehicles WHERE plate=CASE drivers.id WHEN 1 THEN '20A-000.01' WHEN 2 THEN '20A-000.02' WHEN 3 THEN '20A-000.03' END) WHERE vehicle_id IS NULL AND id BETWEEN 1 AND 3");
        Exec(connection, "UPDATE drivers SET status='Active' WHERE status IS NULL OR status=''");
        Exec(connection, "UPDATE vehicles SET status='Assigned' WHERE status='Active' AND EXISTS(SELECT 1 FROM drivers WHERE drivers.vehicle_id=vehicles.id AND drivers.status='Active')");
        Exec(connection, "UPDATE vehicles SET status='Busy' WHERE EXISTS(SELECT 1 FROM trips WHERE trips.vehicle_id=vehicles.id AND trips.status IN ('Matched','InProgress'))");
        Exec(connection, "COMMIT");
        }
        catch { try { Exec(connection, "ROLLBACK"); } catch { } throw; }
    }

    public static LocalAccount? FindAccount(string email)
    {
        using var connection = Open();
        using var command = Command(connection, "SELECT id,name,email,password_hash,role,status,failed_logins,locked_until,driver_id,created_at FROM auth_accounts WHERE email=@email COLLATE NOCASE", ("@email", email.Trim()));
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadAccount(reader) : null;
    }

    public static LocalAccount? FindAccountById(string id)
    {
        using var connection = Open();
        using var command = Command(connection, "SELECT id,name,email,password_hash,role,status,failed_logins,locked_until,driver_id,created_at FROM auth_accounts WHERE id=@id", ("@id", id));
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadAccount(reader) : null;
    }

    static LocalAccount ReadAccount(SqliteDataReader reader) => new(
        reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4), reader.GetString(5),
        reader.GetInt32(6), reader.IsDBNull(7) ? null : reader.GetString(7), reader.IsDBNull(8) ? null : reader.GetInt64(8), reader.GetString(9));

    public static bool CreatePendingAccount(string name, string email, string passwordHash)
    {
        using var connection = Open();
        try
        {
            Exec(connection, "INSERT INTO auth_accounts(id,name,email,password_hash,role,status,created_at) VALUES(@id,@name,@email,@hash,'PendingApproval','Active',@created)",
                ("@id", Guid.NewGuid().ToString("N")), ("@name", name.Trim()), ("@email", email.Trim().ToLowerInvariant()), ("@hash", passwordHash), ("@created", DateTimeOffset.UtcNow.ToString("O")));
            return true;
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 19) { return false; }
    }

    public static void EnsureBootstrapAdmin(IPasswordHasher<LocalAccount> hasher, ILogger logger)
    {
        var email = Environment.GetEnvironmentVariable("ADMIN_EMAIL")?.Trim();
        var password = Environment.GetEnvironmentVariable("ADMIN_PASSWORD");
        if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(password))
        {
            logger.LogWarning("Bootstrap Admin chưa được cấu hình. Đặt ADMIN_EMAIL và ADMIN_PASSWORD trong .env trước khi chạy môi trường quản trị.");
            return;
        }
        if (password.Length < 14) throw new InvalidOperationException("ADMIN_PASSWORD phải có ít nhất 14 ký tự.");
        if (FindAccount(email) is not null) return;
        var account = new LocalAccount(Guid.NewGuid().ToString("N"), "Quản trị viên", email, "", "Admin", "Active", 0, null, null, DateTimeOffset.UtcNow.ToString("O"));
        var hash = hasher.HashPassword(account, password);
        using var connection = Open();
        Exec(connection, "INSERT OR IGNORE INTO auth_accounts(id,name,email,password_hash,role,status,created_at) VALUES(@id,@name,@email,@hash,'Admin','Active',@created)",
            ("@id", account.Id), ("@name", account.Name), ("@email", email.ToLowerInvariant()), ("@hash", hash), ("@created", account.CreatedAt));
        logger.LogInformation("Bootstrap Admin đã sẵn sàng cho {Email}.", email);
    }

    public static (int Failed, string? LockedUntil) RecordFailedLogin(string id)
    {
        using var connection = Open();
        Exec(connection, "BEGIN IMMEDIATE");
        try
        {
            using var command = Command(connection, "SELECT failed_logins FROM auth_accounts WHERE id=@id", ("@id", id));
            var failed = Convert.ToInt32(command.ExecuteScalar() ?? 0) + 1;
            var locked = failed >= 5 ? DateTimeOffset.UtcNow.AddMinutes(15).ToString("O") : null;
            Exec(connection, "UPDATE auth_accounts SET failed_logins=@failed,locked_until=@locked WHERE id=@id", ("@failed", failed >= 5 ? 0 : failed), ("@locked", locked), ("@id", id));
            Exec(connection, "COMMIT");
            return (failed, locked);
        }
        catch { Exec(connection, "ROLLBACK"); throw; }
    }

    public static void RecordSuccessfulLogin(string id)
    {
        using var connection = Open();
        Exec(connection, "UPDATE auth_accounts SET failed_logins=0,locked_until=NULL,last_login_at=@now WHERE id=@id", ("@now", DateTimeOffset.UtcNow.ToString("O")), ("@id", id));
    }

    public static List<AccountView> Accounts()
    {
        using var connection = Open();
        using var command = Command(connection, "SELECT id,name,email,role,status,driver_id,created_at FROM auth_accounts ORDER BY created_at DESC");
        using var reader = command.ExecuteReader();
        var result = new List<AccountView>();
        while (reader.Read()) result.Add(new(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4), reader.IsDBNull(5) ? null : reader.GetInt64(5), reader.GetString(6)));
        return result;
    }

    public static bool UpdateAccount(string id, string role, string status, long? driverId)
    {
        using var connection = Open();
        Exec(connection, "BEGIN IMMEDIATE");
        try
        {
            using var count = Command(connection, "SELECT COUNT(*) FROM auth_accounts WHERE role='Admin' AND status='Active'");
            var activeAdmins = Convert.ToInt32(count.ExecuteScalar());
            using var current = Command(connection, "SELECT role,status FROM auth_accounts WHERE id=@id", ("@id", id));
            using var reader = current.ExecuteReader();
            if (!reader.Read()) { Exec(connection, "COMMIT"); return false; }
            var isActiveAdmin = reader.GetString(0) == "Admin" && reader.GetString(1) == "Active";
            reader.Close();
            if (isActiveAdmin && activeAdmins <= 1 && (role != "Admin" || status != "Active")) { Exec(connection, "COMMIT"); throw new InvalidOperationException("Không thể khóa hoặc hạ quyền Admin cuối cùng."); }
            Exec(connection, "UPDATE auth_accounts SET role=@role,status=@status,driver_id=@driver WHERE id=@id",
                ("@role", role), ("@status", status), ("@driver", driverId), ("@id", id));
            Exec(connection, "COMMIT");
            return true;
        }
        catch { try { Exec(connection, "ROLLBACK"); } catch { } throw; }
    }

    public static object Dashboard()
    {
        using var connection = Open();
        using var command = Command(connection, """
        SELECT
          (SELECT COUNT(*) FROM trips WHERE status='Requested'),
          (SELECT COUNT(*) FROM trips WHERE status IN ('Matched','InProgress')),
          (SELECT COUNT(*) FROM trips WHERE status='Requested' AND substr(created_at,1,10)=date('now')),
          (SELECT COUNT(*) FROM drivers WHERE available=1 AND status='Active'),
          (SELECT COUNT(*) FROM drivers WHERE available=0 AND status='Active'),
          (SELECT COUNT(*) FROM trips WHERE substr(created_at,1,10)=date('now')),
          (SELECT COUNT(*) FROM trips WHERE status='Cancelled' AND substr(created_at,1,10)=date('now')),
          (SELECT SUM(fare_amount) FROM trips WHERE status='Completed' AND payment_status='Paid' AND substr(created_at,1,10)=date('now')),
          (SELECT COUNT(*) FROM drivers WHERE status='Active' AND ((license_expiry IS NOT NULL AND license_expiry<=date('now','+30 days')) OR (health_expiry IS NOT NULL AND health_expiry<=date('now','+30 days')))),
          (SELECT COUNT(*) FROM vehicles WHERE status='Active' AND ((inspection_expiry IS NOT NULL AND inspection_expiry<=date('now','+30 days')) OR (maintenance_due IS NOT NULL AND maintenance_due<=date('now','+30 days'))))
        """);
        using var reader = command.ExecuteReader();
        reader.Read();
        var todayTrips = reader.GetInt32(5);
        var cancelled = reader.GetInt32(6);
        return new
        {
            pendingDispatch = reader.GetInt32(0),
            activeTrips = reader.GetInt32(1),
            newBookingsToday = reader.GetInt32(2),
            availableDrivers = reader.GetInt32(3),
            busyDrivers = reader.GetInt32(4),
            tripsToday = todayTrips,
            cancellationRateToday = todayTrips == 0 ? 0 : Math.Round(cancelled * 100d / todayTrips, 1),
            revenueToday = reader.IsDBNull(7) ? (decimal?)null : Convert.ToDecimal(reader.GetDouble(7)),
            expiringDriverDocuments = reader.GetInt32(8),
            vehicleAlerts = reader.GetInt32(9)
        };
    }

    public static List<object> Drivers(string? search, string? status, int page, int pageSize, bool includeSensitive, IDataProtector protector)
    {
        using var connection = Open();
        using var command = Command(connection, """
        SELECT d.id,d.name,d.phone,d.email,d.national_id_protected,d.license_number_protected,d.license_expiry,d.health_expiry,
          d.status,d.available,d.vehicle_id,d.zone,d.total_distance_km,d.work_hours,v.plate,v.model,v.vehicle_type,
          (SELECT COUNT(*) FROM trips t WHERE t.driver_id=d.id AND t.status IN ('Matched','InProgress','Completed')),
          (SELECT COUNT(*) FROM trips t WHERE t.driver_id=d.id AND t.status='Cancelled'),
          (SELECT AVG(rating) FROM driver_reviews r WHERE r.driver_id=d.id),
          (SELECT COUNT(*) FROM driver_violations x WHERE x.driver_id=d.id)
        FROM drivers d LEFT JOIN vehicles v ON v.id=d.vehicle_id
        WHERE (@search='' OR d.name LIKE @like OR COALESCE(d.phone,'') LIKE @like OR COALESCE(d.email,'') LIKE @like OR COALESCE(v.plate,'') LIKE @like)
          AND (@status='' OR d.status=@status OR (@status='Busy' AND d.available=0 AND d.status='Active') OR (@status='Available' AND d.available=1 AND d.status='Active'))
        ORDER BY d.id DESC LIMIT @limit OFFSET @offset
        """, ("@search", search?.Trim() ?? ""), ("@like", $"%{search?.Trim() ?? ""}%"), ("@status", status ?? ""), ("@limit", pageSize), ("@offset", (page - 1) * pageSize));
        using var reader = command.ExecuteReader();
        var result = new List<object>();
        while (reader.Read())
        {
            var protectedNationalId = reader.IsDBNull(4) ? null : reader.GetString(4);
            var protectedLicense = reader.IsDBNull(5) ? null : reader.GetString(5);
            string? nationalId = includeSensitive ? Unprotect(protector, protectedNationalId) : Mask(Unprotect(protector, protectedNationalId));
            string? license = includeSensitive ? Unprotect(protector, protectedLicense) : Mask(Unprotect(protector, protectedLicense));
            var isActive = reader.GetString(8) == "Active";
            var available = reader.GetInt64(9) == 1;
            result.Add(new
            {
                id = reader.GetInt64(0), name = reader.GetString(1), phone = reader.IsDBNull(2) ? null : reader.GetString(2), email = reader.IsDBNull(3) ? null : reader.GetString(3),
                nationalId, licenseNumber = license, licenseExpiry = reader.IsDBNull(6) ? null : reader.GetString(6), healthExpiry = reader.IsDBNull(7) ? null : reader.GetString(7),
                status = reader.GetString(8), availability = !isActive ? reader.GetString(8) : available ? "Available" : "Busy",
                available = available && isActive, vehicleId = reader.IsDBNull(10) ? (long?)null : reader.GetInt64(10), zone = reader.IsDBNull(11) ? null : reader.GetString(11),
                totalDistanceKm = reader.GetDouble(12), workHours = reader.GetDouble(13), vehiclePlate = reader.IsDBNull(14) ? null : reader.GetString(14), vehicleModel = reader.IsDBNull(15) ? null : reader.GetString(15), vehicleType = reader.IsDBNull(16) ? null : reader.GetString(16),
                tripsAccepted = reader.GetInt32(17), tripsCancelled = reader.GetInt32(18), cancellationRate = reader.GetInt32(17) + reader.GetInt32(18) == 0 ? 0 : Math.Round(reader.GetInt32(18) * 100d / (reader.GetInt32(17) + reader.GetInt32(18)), 1),
                rating = reader.IsDBNull(19) ? (double?)null : reader.GetDouble(19), violations = reader.GetInt32(20)
            });
        }
        return result;
    }

    static string? Unprotect(IDataProtector protector, string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        try { return protector.Unprotect(value); } catch (CryptographicException) { return null; }
    }

    static string? Mask(string? value) => string.IsNullOrWhiteSpace(value) ? null : $"••••{value.Substring(value.Length - Math.Min(4, value.Length))}";
    static string Protect(IDataProtector protector, string? value) => string.IsNullOrWhiteSpace(value) ? "" : protector.Protect(value.Trim());

    public static long CreateDriver(DriverInput input, IDataProtector protector)
    {
        using var connection = Open();
        Exec(connection, "BEGIN IMMEDIATE");
        try
        {
            if (input.VehicleId.HasValue && !VehicleAvailable(connection, input.VehicleId.Value)) throw new InvalidOperationException("Xe không tồn tại hoặc đang ngưng hoạt động.");
            Exec(connection, "INSERT INTO drivers(name,available,phone,email,national_id_protected,license_number_protected,license_expiry,health_expiry,status,vehicle_id,zone,total_distance_km,work_hours) VALUES(@name,@available,@phone,@email,@nid,@license,@licenseExpiry,@healthExpiry,@status,@vehicle,@zone,@distance,@hours)",
                ("@name", input.Name.Trim()), ("@available", input.Status == "Active" && !input.VehicleId.HasValue ? 1 : input.Status == "Active" ? 1 : 0), ("@phone", input.Phone?.Trim()), ("@email", input.Email?.Trim().ToLowerInvariant()),
                ("@nid", Protect(protector, input.NationalId)), ("@license", Protect(protector, input.LicenseNumber)), ("@licenseExpiry", Date(input.LicenseExpiry)), ("@healthExpiry", Date(input.HealthExpiry)),
                ("@status", input.Status), ("@vehicle", input.VehicleId), ("@zone", input.Zone?.Trim()), ("@distance", input.TotalDistanceKm), ("@hours", input.WorkHours));
            using var idCommand = Command(connection, "SELECT last_insert_rowid()");
            var id = Convert.ToInt64(idCommand.ExecuteScalar());
            if (input.VehicleId.HasValue) Exec(connection, "UPDATE vehicles SET status='Assigned' WHERE id=@id", ("@id", input.VehicleId.Value));
            if (!string.IsNullOrWhiteSpace(input.Email)) Exec(connection, "UPDATE auth_accounts SET role='Driver',status='Active',driver_id=@driver WHERE email=@email COLLATE NOCASE AND role='PendingApproval'", ("@driver", id), ("@email", input.Email.Trim()));
            Exec(connection, "COMMIT");
            return id;
        }
        catch { Exec(connection, "ROLLBACK"); throw; }
    }

    public static bool UpdateDriver(long id, DriverInput input, IDataProtector protector)
    {
        using var connection = Open();
        Exec(connection, "BEGIN IMMEDIATE");
        try
        {
            using var check = Command(connection, "SELECT vehicle_id FROM drivers WHERE id=@id", ("@id", id));
            var oldVehicleValue = check.ExecuteScalar();
            if (oldVehicleValue is null) { Exec(connection, "COMMIT"); return false; }
            var oldVehicle = oldVehicleValue is DBNull ? (long?)null : Convert.ToInt64(oldVehicleValue);
            if (input.VehicleId.HasValue && input.VehicleId != oldVehicle && !VehicleAvailable(connection, input.VehicleId.Value)) throw new InvalidOperationException("Xe không tồn tại hoặc đã được gán cho tài xế khác.");
            Exec(connection, "UPDATE drivers SET name=@name,phone=@phone,email=@email,national_id_protected=@nid,license_number_protected=@license,license_expiry=@licenseExpiry,health_expiry=@healthExpiry,status=@status,available=CASE WHEN @status<>'Active' THEN 0 WHEN EXISTS(SELECT 1 FROM trips WHERE driver_id=@id AND status IN ('Matched','InProgress')) THEN 0 ELSE 1 END,vehicle_id=@vehicle,zone=@zone,total_distance_km=@distance,work_hours=@hours WHERE id=@id",
                ("@name", input.Name.Trim()), ("@phone", input.Phone?.Trim()), ("@email", input.Email?.Trim().ToLowerInvariant()), ("@nid", Protect(protector, input.NationalId)), ("@license", Protect(protector, input.LicenseNumber)),
                ("@licenseExpiry", Date(input.LicenseExpiry)), ("@healthExpiry", Date(input.HealthExpiry)), ("@status", input.Status), ("@vehicle", input.VehicleId), ("@zone", input.Zone?.Trim()), ("@distance", input.TotalDistanceKm), ("@hours", input.WorkHours), ("@id", id));
            if (oldVehicle.HasValue && oldVehicle != input.VehicleId) Exec(connection, "UPDATE vehicles SET status='Active' WHERE id=@id AND status='Assigned'", ("@id", oldVehicle));
            if (input.VehicleId.HasValue) Exec(connection, "UPDATE vehicles SET status='Assigned' WHERE id=@id AND status='Active'", ("@id", input.VehicleId.Value));
            Exec(connection, "UPDATE auth_accounts SET email=@email,driver_id=@driver WHERE driver_id=@driver AND @email IS NOT NULL", ("@email", input.Email?.Trim().ToLowerInvariant()), ("@driver", id));
            if (!string.IsNullOrWhiteSpace(input.Email)) Exec(connection, "UPDATE auth_accounts SET role='Driver',status='Active',driver_id=@driver WHERE email=@email COLLATE NOCASE AND role='PendingApproval'", ("@driver", id), ("@email", input.Email.Trim()));
            Exec(connection, "COMMIT");
            return true;
        }
        catch { try { Exec(connection, "ROLLBACK"); } catch { } throw; }
    }

    public static bool RemoveDriver(long id)
    {
        using var connection = Open();
        Exec(connection, "BEGIN IMMEDIATE");
        try
        {
            using var check = Command(connection, "SELECT vehicle_id FROM drivers WHERE id=@id AND NOT EXISTS(SELECT 1 FROM trips WHERE driver_id=@id AND status IN ('Matched','InProgress'))", ("@id", id));
            var vehicle = check.ExecuteScalar();
            if (vehicle is null) { Exec(connection, "COMMIT"); return false; }
            Exec(connection, "UPDATE drivers SET status='Suspended',available=0,vehicle_id=NULL WHERE id=@id", ("@id", id));
            Exec(connection, "UPDATE vehicles SET status='Active' WHERE id=@vehicle AND status='Assigned'", ("@vehicle", vehicle is DBNull ? null : vehicle));
            Exec(connection, "UPDATE auth_accounts SET status='Suspended' WHERE driver_id=@id", ("@id", id));
            Exec(connection, "COMMIT");
            return true;
        }
        catch { try { Exec(connection, "ROLLBACK"); } catch { } throw; }
    }

    static bool VehicleAvailable(SqliteConnection connection, long id)
    {
        using var command = Command(connection, "SELECT COUNT(*) FROM vehicles WHERE id=@id AND status='Active' AND NOT EXISTS(SELECT 1 FROM drivers WHERE vehicle_id=@id AND status='Active')", ("@id", id));
        return Convert.ToInt64(command.ExecuteScalar()) > 0;
    }

    static string? Date(string? value) => string.IsNullOrWhiteSpace(value) ? null : DateOnly.TryParse(value, out var date) ? date.ToString("yyyy-MM-dd") : null;

    public static List<object> Vehicles(string? search = null)
    {
        using var connection = Open();
        using var command = Command(connection, """
        SELECT v.id,v.plate,v.model,v.seats,v.status,v.inspection_expiry,v.maintenance_due,v.zone,v.vehicle_type,v.gps_demo,
          d.id,d.name,(SELECT COUNT(*) FROM trips t WHERE t.vehicle_id=v.id AND t.status IN ('Matched','InProgress'))
        FROM vehicles v LEFT JOIN drivers d ON d.vehicle_id=v.id AND d.status='Active'
        WHERE (@search='' OR v.plate LIKE @like OR v.model LIKE @like OR COALESCE(v.zone,'') LIKE @like)
        ORDER BY v.id DESC
        """, ("@search", search?.Trim() ?? ""), ("@like", $"%{search?.Trim() ?? ""}%"));
        using var reader = command.ExecuteReader();
        var result = new List<object>();
        while (reader.Read()) result.Add(new
        {
            id=reader.GetInt64(0), plate=reader.GetString(1), model=reader.GetString(2), seats=reader.GetInt32(3), status=reader.GetString(4),
            inspectionExpiry=reader.IsDBNull(5)?null:reader.GetString(5), maintenanceDue=reader.IsDBNull(6)?null:reader.GetString(6), zone=reader.IsDBNull(7)?null:reader.GetString(7), vehicleType=reader.GetString(8), gpsDemo=reader.GetInt64(9)==1,
            driverId=reader.IsDBNull(10)?(long?)null:reader.GetInt64(10), driverName=reader.IsDBNull(11)?null:reader.GetString(11), activeTrips=reader.GetInt32(12)
        });
        return result;
    }

    public static long CreateVehicle(VehicleInput input)
    {
        using var connection = Open();
        Exec(connection, "INSERT INTO vehicles(plate,model,seats,status,inspection_expiry,maintenance_due,zone,vehicle_type,created_at) VALUES(@plate,@model,@seats,@status,@inspection,@maintenance,@zone,@type,@now)",
            ("@plate", input.Plate.Trim().ToUpperInvariant()), ("@model", input.Model.Trim()), ("@seats", input.Seats), ("@status", input.Status), ("@inspection", Date(input.InspectionExpiry)), ("@maintenance", Date(input.MaintenanceDue)), ("@zone", input.Zone?.Trim()), ("@type", input.VehicleType?.Trim() ?? "Standard"), ("@now", DateTimeOffset.UtcNow.ToString("O")));
        using var command = Command(connection, "SELECT last_insert_rowid()");
        return Convert.ToInt64(command.ExecuteScalar());
    }

    public static bool UpdateVehicle(long id, VehicleInput input)
    {
        using var connection = Open();
        using var command = Command(connection, "UPDATE vehicles SET plate=@plate,model=@model,seats=@seats,status=@status,inspection_expiry=@inspection,maintenance_due=@maintenance,zone=@zone,vehicle_type=@type WHERE id=@id",
            ("@plate", input.Plate.Trim().ToUpperInvariant()), ("@model", input.Model.Trim()), ("@seats", input.Seats), ("@status", input.Status), ("@inspection", Date(input.InspectionExpiry)), ("@maintenance", Date(input.MaintenanceDue)), ("@zone", input.Zone?.Trim()), ("@type", input.VehicleType?.Trim() ?? "Standard"), ("@id", id));
        return command.ExecuteNonQuery() == 1;
    }

    public static bool RetireVehicle(long id)
    {
        using var connection = Open();
        using var command = Command(connection, "UPDATE vehicles SET status='Retired' WHERE id=@id AND status<>'Busy' AND NOT EXISTS(SELECT 1 FROM drivers WHERE vehicle_id=@id AND status='Active')", ("@id", id));
        return command.ExecuteNonQuery() == 1;
    }

    public static List<object> Trips(string? status = null, string? search = null, long? driverId = null, bool restrictToDriver = false)
    {
        using var connection = Open();
        using var command = Command(connection, """
        SELECT t.id,t.user_id,u.name,t.pickup,t.destination,t.status,t.driver_id,d.name,t.created_at,t.fare_amount,t.payment_status,t.vehicle_id,v.plate,t.zone
        FROM trips t JOIN users u ON u.id=t.user_id LEFT JOIN drivers d ON d.id=t.driver_id LEFT JOIN vehicles v ON v.id=t.vehicle_id
        WHERE (@status='' OR t.status=@status) AND (@search='' OR u.name LIKE @like OR t.pickup LIKE @like OR t.destination LIKE @like OR COALESCE(d.name,'') LIKE @like)
          AND (@restrict=0 OR t.driver_id=@driver)
        ORDER BY t.id DESC LIMIT 300
        """, ("@status", status ?? ""), ("@search", search?.Trim() ?? ""), ("@like", $"%{search?.Trim() ?? ""}%"), ("@driver", driverId), ("@restrict", restrictToDriver ? 1 : 0));
        using var reader = command.ExecuteReader();
        var rows = new List<object>();
        while(reader.Read()) rows.Add(new
        {
            id=reader.GetInt64(0), userId=reader.GetInt64(1), userName=reader.GetString(2), pickup=reader.GetString(3), destination=reader.GetString(4), status=reader.GetString(5),
            driverId=reader.IsDBNull(6)?(long?)null:reader.GetInt64(6), driverName=reader.IsDBNull(7)?null:reader.GetString(7), createdAt=reader.GetString(8),
            fareAmount=reader.IsDBNull(9)?(decimal?)null:Convert.ToDecimal(reader.GetDouble(9)), paymentStatus=reader.GetString(10), vehicleId=reader.IsDBNull(11)?(long?)null:reader.GetInt64(11), vehiclePlate=reader.IsDBNull(12)?null:reader.GetString(12), zone=reader.IsDBNull(13)?null:reader.GetString(13)
        });
        return rows;
    }

    public static (bool Ok, string? Error) AssignTrip(long tripId, long driverId, string actor)
    {
        using var connection=Open(); Exec(connection,"BEGIN IMMEDIATE");
        try
        {
            using var tripCommand=Command(connection,"SELECT user_id,status,driver_id,vehicle_id FROM trips WHERE id=@id",("@id",tripId));
            using var tripReader=tripCommand.ExecuteReader();
            if(!tripReader.Read()){Exec(connection,"COMMIT");return(false,"Không tìm thấy chuyến.");}
            var userId=tripReader.GetInt64(0); var tripStatus=tripReader.GetString(1); long? oldDriver=tripReader.IsDBNull(2)?null:tripReader.GetInt64(2); long? oldVehicle=tripReader.IsDBNull(3)?null:tripReader.GetInt64(3); tripReader.Close();
            if(tripStatus is not ("Requested" or "Matched")){Exec(connection,"COMMIT");return(false,"Chỉ có thể gán lại chuyến đang chờ hoặc đã ghép.");}
            using var driverCommand=Command(connection,"SELECT name,available,status,vehicle_id FROM drivers WHERE id=@id",("@id",driverId));
            using var driverReader=driverCommand.ExecuteReader();
            if(!driverReader.Read()){Exec(connection,"COMMIT");return(false,"Không tìm thấy tài xế.");}
            var driverName=driverReader.GetString(0); var available=driverReader.GetInt64(1)==1; var driverStatus=driverReader.GetString(2); long? vehicleId=driverReader.IsDBNull(3)?null:driverReader.GetInt64(3); driverReader.Close();
            if(driverStatus!="Active" || (!available && oldDriver!=driverId)){Exec(connection,"COMMIT");return(false,"Tài xế không hoạt động hoặc đang bận.");}
            if(vehicleId.HasValue)
            {
                using var vehicleCommand=Command(connection,"SELECT status FROM vehicles WHERE id=@id",("@id",vehicleId.Value));
                var vehicleStatus=vehicleCommand.ExecuteScalar() as string;
                if(vehicleStatus is null || (vehicleStatus is not ("Active" or "Assigned") && oldVehicle!=vehicleId)){Exec(connection,"COMMIT");return(false,"Xe không khả dụng.");}
            }
            if(oldDriver.HasValue && oldDriver!=driverId) Exec(connection,"UPDATE drivers SET available=CASE WHEN status='Active' THEN 1 ELSE 0 END WHERE id=@id",("@id",oldDriver));
            if(oldVehicle.HasValue && oldVehicle!=vehicleId) Exec(connection,"UPDATE vehicles SET status=CASE WHEN EXISTS(SELECT 1 FROM drivers d WHERE d.vehicle_id=@vehicle AND d.status='Active') THEN 'Assigned' ELSE 'Active' END WHERE id=@vehicle",("@vehicle",oldVehicle));
            Exec(connection,"UPDATE drivers SET available=0 WHERE id=@id",("@id",driverId));
            if(vehicleId.HasValue) Exec(connection,"UPDATE vehicles SET status='Busy' WHERE id=@id",("@id",vehicleId.Value));
            Exec(connection,"UPDATE trips SET status='Matched',driver_id=@driver,vehicle_id=@vehicle WHERE id=@trip",("@driver",driverId),("@vehicle",vehicleId),("@trip",tripId));
            Exec(connection,"INSERT INTO outbox(routing_key,payload) VALUES('trip.status',@payload)",("@payload",JsonSerializer.Serialize(new TripEvent(tripId,userId,"Matched",driverId,driverName))));
            RecordTripHistory(connection,tripId,"Assigned",$"Phân công tài xế {driverName}.",actor);
            Exec(connection,"COMMIT"); return(true,null);
        }
        catch{try{Exec(connection,"ROLLBACK");}catch{}throw;}
    }

    public static bool UpdateTripFinance(long id, decimal? fare, string paymentStatus)
    {
        using var connection = Open();
        Exec(connection, "BEGIN IMMEDIATE");
        try
        {
            using var check = Command(connection, "SELECT status FROM trips WHERE id=@id", ("@id", id));
            var status = check.ExecuteScalar() as string;
            if (status is null) { Exec(connection, "COMMIT"); return false; }
            Exec(connection, "UPDATE trips SET fare_amount=@fare,payment_status=@payment WHERE id=@id", ("@fare", fare), ("@payment", paymentStatus), ("@id", id));
            RecordTripHistory(connection, id, "FinanceUpdated", $"Cập nhật cước/phí thanh toán: {paymentStatus}", "Staff");
            Exec(connection, "COMMIT");
            return true;
        }
        catch { Exec(connection, "ROLLBACK"); throw; }
    }

    public static void RecordTripHistory(long tripId, string eventName, string details, string actor)
    {
        using var connection = Open();
        RecordTripHistory(connection, tripId, eventName, details, actor);
    }

    internal static void RecordTripHistory(SqliteConnection connection, long tripId, string eventName, string details, string actor) =>
        Exec(connection, "INSERT INTO trip_history(trip_id,event,details,actor,created_at) VALUES(@trip,@event,@details,@actor,@created)", ("@trip", tripId), ("@event", eventName), ("@details", details), ("@actor", actor), ("@created", DateTimeOffset.UtcNow.ToString("O")));

    public static List<object> TripHistory(long tripId)
    {
        using var connection = Open();
        using var command = Command(connection, "SELECT event,details,actor,created_at FROM trip_history WHERE trip_id=@trip ORDER BY id DESC", ("@trip", tripId));
        using var reader = command.ExecuteReader();
        var result = new List<object>();
        while(reader.Read()) result.Add(new { eventName=reader.GetString(0), details=reader.GetString(1), actor=reader.GetString(2), createdAt=reader.GetString(3) });
        return result;
    }

    public static bool TripBelongsToDriver(long tripId, long driverId)
    {
        using var connection = Open();
        using var command = Command(connection, "SELECT COUNT(*) FROM trips WHERE id=@trip AND driver_id=@driver", ("@trip", tripId), ("@driver", driverId));
        return Convert.ToInt64(command.ExecuteScalar()) == 1;
    }

    public static List<object> Customers(string? search = null)
    {
        using var connection = Open();
        using var command = Command(connection, """
        SELECT u.id,u.name,u.phone,u.email,u.customer_type,u.discount_code,
          (SELECT COUNT(*) FROM trips t WHERE t.user_id=u.id),
          (SELECT MAX(created_at) FROM trips t WHERE t.user_id=u.id)
        FROM users u WHERE (@search='' OR u.name LIKE @like OR COALESCE(u.phone,'') LIKE @like OR COALESCE(u.email,'') LIKE @like)
        ORDER BY u.id
        """, ("@search", search?.Trim() ?? ""), ("@like", $"%{search?.Trim() ?? ""}%"));
        using var reader=command.ExecuteReader(); var result=new List<object>();
        while(reader.Read()) result.Add(new { id=reader.GetInt64(0),name=reader.GetString(1),phone=reader.IsDBNull(2)?null:reader.GetString(2),email=reader.IsDBNull(3)?null:reader.GetString(3),customerType=reader.GetString(4),discountCode=reader.IsDBNull(5)?null:reader.GetString(5),tripCount=reader.GetInt32(6),lastTripAt=reader.IsDBNull(7)?null:reader.GetString(7) });
        return result;
    }

    public static bool UpdateCustomer(long id, string name, string? phone, string? email, string customerType, string? discountCode)
    {
        using var connection=Open(); using var command=Command(connection,"UPDATE users SET name=@name,phone=@phone,email=@email,customer_type=@type,discount_code=@code WHERE id=@id",("@name",name.Trim()),("@phone",phone?.Trim()),("@email",email?.Trim()),("@type",customerType),("@code",discountCode?.Trim()),("@id",id)); return command.ExecuteNonQuery()==1;
    }

    public static List<object> Shifts(long driverId)
    {
        using var connection=Open(); using var command=Command(connection,"SELECT id,starts_at,ends_at,note FROM driver_shifts WHERE driver_id=@driver ORDER BY starts_at DESC LIMIT 100",("@driver",driverId)); using var reader=command.ExecuteReader(); var rows=new List<object>(); while(reader.Read()) rows.Add(new {id=reader.GetInt64(0),startsAt=reader.GetString(1),endsAt=reader.GetString(2),note=reader.IsDBNull(3)?null:reader.GetString(3)}); return rows;
    }

    public static long AddShift(long driverId, ShiftInput input)
    {
        using var connection=Open(); using var command=Command(connection,"INSERT INTO driver_shifts(driver_id,starts_at,ends_at,note,created_at) SELECT @driver,@start,@end,@note,@now WHERE EXISTS(SELECT 1 FROM drivers WHERE id=@driver)",("@driver",driverId),("@start",input.StartsAt),("@end",input.EndsAt),("@note",input.Note?.Trim()),("@now",DateTimeOffset.UtcNow.ToString("O"))); if(command.ExecuteNonQuery()!=1) throw new KeyNotFoundException("Không tìm thấy tài xế."); using var id=Command(connection,"SELECT last_insert_rowid()"); return Convert.ToInt64(id.ExecuteScalar());
    }

    public static object? RecordAttendance(long driverId, AttendanceInput input)
    {
        using var connection=Open(); var date=DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM-dd"); var now=DateTimeOffset.UtcNow.ToString("O");
        Exec(connection,"INSERT OR IGNORE INTO driver_attendance(driver_id,work_date) SELECT @driver,@date WHERE EXISTS(SELECT 1 FROM drivers WHERE id=@driver)",("@driver",driverId),("@date",date));
        if(input.Action=="CheckIn") Exec(connection,"UPDATE driver_attendance SET check_in=COALESCE(check_in,@now),note=@note WHERE driver_id=@driver AND work_date=@date",("@now",now),("@note",input.Note?.Trim()),("@driver",driverId),("@date",date));
        else if(input.Action=="CheckOut") Exec(connection,"UPDATE driver_attendance SET check_out=@now,note=COALESCE(@note,note) WHERE driver_id=@driver AND work_date=@date AND check_in IS NOT NULL",("@now",now),("@note",input.Note?.Trim()),("@driver",driverId),("@date",date));
        else throw new ArgumentException("Chọn CheckIn hoặc CheckOut.");
        using var command=Command(connection,"SELECT driver_id,work_date,check_in,check_out,note FROM driver_attendance WHERE driver_id=@driver AND work_date=@date",("@driver",driverId),("@date",date)); using var reader=command.ExecuteReader(); if(!reader.Read()) return null; return new {driverId=reader.GetInt64(0),workDate=reader.GetString(1),checkIn=reader.IsDBNull(2)?null:reader.GetString(2),checkOut=reader.IsDBNull(3)?null:reader.GetString(3),note=reader.IsDBNull(4)?null:reader.GetString(4)};
    }

    public static void AddReview(long driverId, ReviewInput input)
    {
        using var connection=Open(); if(Exec(connection,"INSERT INTO driver_reviews(driver_id,rating,comment,created_at) SELECT @driver,@rating,@comment,@now WHERE EXISTS(SELECT 1 FROM drivers WHERE id=@driver)",("@driver",driverId),("@rating",input.Rating),("@comment",input.Comment?.Trim()),("@now",DateTimeOffset.UtcNow.ToString("O")))==0) throw new KeyNotFoundException("Không tìm thấy tài xế.");
    }

    public static void AddViolation(long driverId, DriverNoteInput input)
    {
        using var connection=Open(); if(Exec(connection,"INSERT INTO driver_violations(driver_id,category,note,created_at) SELECT @driver,@category,@note,@now WHERE EXISTS(SELECT 1 FROM drivers WHERE id=@driver)",("@driver",driverId),("@category",input.Category.Trim()),("@note",input.Note.Trim()),("@now",DateTimeOffset.UtcNow.ToString("O")))==0) throw new KeyNotFoundException("Không tìm thấy tài xế.");
    }

    public static List<object> DriverNotes(long driverId)
    {
        using var connection=Open(); using var command=Command(connection,"SELECT id,category,note,created_at FROM driver_violations WHERE driver_id=@driver ORDER BY id DESC",("@driver",driverId)); using var reader=command.ExecuteReader(); var result=new List<object>(); while(reader.Read()) result.Add(new {id=reader.GetInt64(0),category=reader.GetString(1),note=reader.GetString(2),createdAt=reader.GetString(3)}); return result;
    }

    public static void AddPayment(long driverId, PaymentInput input)
    {
        using var connection=Open(); if(Exec(connection,"INSERT INTO driver_payments(driver_id,period,gross_amount,commission_amount,bonus_amount,note,created_at) SELECT @driver,@period,@gross,@commission,@bonus,@note,@now WHERE EXISTS(SELECT 1 FROM drivers WHERE id=@driver)",("@driver",driverId),("@period",input.Period),("@gross",input.GrossAmount),("@commission",input.CommissionAmount),("@bonus",input.BonusAmount),("@note",input.Note?.Trim()),("@now",DateTimeOffset.UtcNow.ToString("O")))==0) throw new KeyNotFoundException("Không tìm thấy tài xế.");
    }

    public static List<object> Payments(long? driverId = null)
    {
        using var connection=Open(); using var command=Command(connection,"SELECT p.id,p.driver_id,d.name,p.period,p.gross_amount,p.commission_amount,p.bonus_amount,p.note,p.created_at FROM driver_payments p JOIN drivers d ON d.id=p.driver_id WHERE (@driver IS NULL OR p.driver_id=@driver) ORDER BY p.id DESC LIMIT 300",("@driver",driverId)); using var reader=command.ExecuteReader(); var result=new List<object>(); while(reader.Read()) result.Add(new {id=reader.GetInt64(0),driverId=reader.GetInt64(1),driverName=reader.GetString(2),period=reader.GetString(3),grossAmount=reader.GetDouble(4),commissionAmount=reader.GetDouble(5),bonusAmount=reader.GetDouble(6),netAmount=reader.GetDouble(4)-reader.GetDouble(5)+reader.GetDouble(6),note=reader.IsDBNull(7)?null:reader.GetString(7),createdAt=reader.GetString(8)}); return result;
    }

    public static long AddCost(CostInput input)
    {
        using var connection=Open(); Exec(connection,"INSERT INTO operating_costs(category,amount,note,cost_date,created_at) VALUES(@category,@amount,@note,@date,@now)",("@category",input.Category.Trim()),("@amount",input.Amount),("@note",input.Note?.Trim()),("@date",Date(input.Date)??DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM-dd")),("@now",DateTimeOffset.UtcNow.ToString("O"))); using var command=Command(connection,"SELECT last_insert_rowid()"); return Convert.ToInt64(command.ExecuteScalar());
    }

    public static List<object> Costs(string from, string to)
    {
        using var connection=Open(); using var command=Command(connection,"SELECT id,category,amount,note,cost_date,created_at FROM operating_costs WHERE cost_date BETWEEN @from AND @to ORDER BY cost_date DESC,id DESC",("@from",Date(from)??DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM-dd")),("@to",Date(to)??DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM-dd"))); using var reader=command.ExecuteReader(); var result=new List<object>(); while(reader.Read()) result.Add(new {id=reader.GetInt64(0),category=reader.GetString(1),amount=reader.GetDouble(2),note=reader.IsDBNull(3)?null:reader.GetString(3),date=reader.GetString(4),createdAt=reader.GetString(5)}); return result;
    }

    public static object FinanceReport(string from, string to)
    {
        using var connection=Open();
        using var command=Command(connection,"""
        SELECT
          (SELECT SUM(fare_amount) FROM trips WHERE status='Completed' AND payment_status='Paid' AND substr(created_at,1,10) BETWEEN @from AND @to),
          (SELECT SUM(amount) FROM operating_costs WHERE cost_date BETWEEN @from AND @to),
          (SELECT SUM(commission_amount) FROM driver_payments WHERE substr(created_at,1,10) BETWEEN @from AND @to),
          (SELECT COUNT(*) FROM trips WHERE status='Cancelled' AND substr(created_at,1,10) BETWEEN @from AND @to),
          (SELECT COUNT(*) FROM trips WHERE substr(created_at,1,10) BETWEEN @from AND @to)
        """,("@from",Date(from)??DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM-dd")),("@to",Date(to)??DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM-dd")));
        using var reader=command.ExecuteReader(); reader.Read(); decimal? revenue=reader.IsDBNull(0)?null:Convert.ToDecimal(reader.GetDouble(0)); var costs=reader.IsDBNull(1)?0m:Convert.ToDecimal(reader.GetDouble(1)); var commission=reader.IsDBNull(2)?0m:Convert.ToDecimal(reader.GetDouble(2)); var total=reader.GetInt32(4); var cancelled=reader.GetInt32(3);
        return new {from,to,revenue,costs,commission,net=revenue is null? (decimal?)null : revenue-costs-commission,cancellationRate=total==0?0:Math.Round(cancelled*100d/total,1),payments=Payments()};
    }
}
