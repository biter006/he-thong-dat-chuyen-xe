using Microsoft.Data.Sqlite;

namespace Shared;

public sealed record Passenger(long Id, string Name);
public sealed record Trip(long Id, long UserId, string PassengerName, string Pickup, string Destination, string Status, string CreatedAt);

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

    public static void Init()
    {
        var fullPath = Path.GetFullPath(DatabasePath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);

        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS passengers (
                id INTEGER PRIMARY KEY,
                name TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS trips (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                user_id INTEGER NOT NULL REFERENCES passengers(id),
                pickup TEXT NOT NULL,
                destination TEXT NOT NULL,
                status TEXT NOT NULL,
                created_at TEXT NOT NULL
            );
            INSERT OR IGNORE INTO passengers(id, name) VALUES (1, 'Nguyễn An'), (2, 'Trần Bình');
            """;
        command.ExecuteNonQuery();
    }

    public static List<Passenger> Passengers()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT id, name FROM passengers ORDER BY id";
        using var reader = command.ExecuteReader();
        var passengers = new List<Passenger>();
        while (reader.Read()) passengers.Add(new(reader.GetInt64(0), reader.GetString(1)));
        return passengers;
    }

    public static bool PassengerExists(long id)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT EXISTS(SELECT 1 FROM passengers WHERE id = $id)";
        command.Parameters.AddWithValue("$id", id);
        return Convert.ToInt64(command.ExecuteScalar()) == 1;
    }

    public static Trip Create(long userId, string pickup, string destination)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO trips(user_id, pickup, destination, status, created_at)
            VALUES ($userId, $pickup, $destination, 'Requested', $createdAt);
            SELECT last_insert_rowid();
            """;
        command.Parameters.AddWithValue("$userId", userId);
        command.Parameters.AddWithValue("$pickup", pickup);
        command.Parameters.AddWithValue("$destination", destination);
        command.Parameters.AddWithValue("$createdAt", DateTimeOffset.UtcNow.ToString("O"));
        var id = Convert.ToInt64(command.ExecuteScalar());
        return Get(id)!;
    }

    public static Trip? Get(long id)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT t.id, t.user_id, p.name, t.pickup, t.destination, t.status, t.created_at
            FROM trips t JOIN passengers p ON p.id = t.user_id
            WHERE t.id = $id;
            """;
        command.Parameters.AddWithValue("$id", id);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadTrip(reader) : null;
    }

    public static List<Trip> History(long userId)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT t.id, t.user_id, p.name, t.pickup, t.destination, t.status, t.created_at
            FROM trips t JOIN passengers p ON p.id = t.user_id
            WHERE t.user_id = $userId
            ORDER BY t.id DESC;
            """;
        command.Parameters.AddWithValue("$userId", userId);
        using var reader = command.ExecuteReader();
        var trips = new List<Trip>();
        while (reader.Read()) trips.Add(ReadTrip(reader));
        return trips;
    }

    private static Trip ReadTrip(SqliteDataReader reader) => new(
        reader.GetInt64(0), reader.GetInt64(1), reader.GetString(2), reader.GetString(3),
        reader.GetString(4), reader.GetString(5), reader.GetString(6));
}
