using System.Data.Common;
using System.Text.Json;
using System.Text.Json.Nodes;
using LoadTestingTool.Domain;
using Microsoft.Data.Sqlite;
using Microsoft.Data.SqlClient;

namespace LoadTestingTool.Execution;

/// <summary>Opens the database a connection profile names: SQL Server (the default), PostgreSQL, Oracle, MySQL/MariaDB or a SQLite file, and evens out what they do differently.</summary>
public static class SqlProviders
{
    public const string SqlServer = "SqlServer";
    public const string Sqlite = "Sqlite";
    public const string PostgreSql = "PostgreSQL";
    public const string Oracle = "Oracle";
    public const string MySql = "MySQL";
    public static readonly string[] All = [SqlServer, PostgreSql, Oracle, MySql, Sqlite];

    public static string Normalise(string? provider) => (provider ?? "").Trim().ToLowerInvariant() switch
    {
        "" or "sqlserver" or "mssql" or "sql server" => SqlServer,
        "sqlite" => Sqlite,
        "postgresql" or "postgres" or "npgsql" or "pg" => PostgreSql,
        "oracle" => Oracle,
        "mysql" or "mariadb" => MySql,
        _ => throw new InvalidDataException($"Connection provider '{provider}' is not supported. Use {string.Join(", ", All)}.")
    };

    public static DbConnection Create(SqlConnectionProfile profile, string connectionString, string workspaceRoot)
        => Normalise(profile.Provider) switch
        {
            Sqlite => new SqliteConnection(SqliteConnectionString(connectionString, workspaceRoot)),
            PostgreSql => new Npgsql.NpgsqlConnection(connectionString),
            Oracle => new global::Oracle.ManagedDataAccess.Client.OracleConnection(connectionString),
            MySql => new MySqlConnector.MySqlConnection(connectionString),
            _ => new SqlConnection(connectionString),
        };

    /// <summary>Adds a parameter the way the database wants it. The name may be written with or without its @ or : .</summary>
    public static void AddParameter(DbCommand command, string provider, string name, object? value)
    {
        var parameter = command.CreateParameter();
        var plain = name.Trim().TrimStart('@', ':');
        parameter.ParameterName = Normalise(provider) == Oracle ? plain : "@" + plain;
        parameter.Value = value ?? DBNull.Value;
        if (parameter is Npgsql.NpgsqlParameter && value is long and >= int.MinValue and <= int.MaxValue) parameter.Value = (int)(long)value;   // a function with an int does not take a bigint; the other way round is fine
        // values come from the data as text; PostgreSQL does not turn text into a number or a date by itself unless it may choose the type
        if (parameter is Npgsql.NpgsqlParameter free && value is null or string) free.NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Unknown;
        command.Parameters.Add(parameter);
    }

    /// <summary>Prepares the command: Oracle matches parameters by name only when asked, and does not take a ; after a single statement.</summary>
    public static void Prepare(DbCommand command)
    {
        if (command is not global::Oracle.ManagedDataAccess.Client.OracleCommand oracle) return;
        oracle.BindByName = true;
        if (command.CommandType == System.Data.CommandType.Text) command.CommandText = OracleText(command.CommandText);
    }

    /// <summary>One statement without its closing ; or / line. A block (begin … end;) keeps its ; .</summary>
    internal static string OracleText(string sql)
    {
        var text = System.Text.RegularExpressions.Regex.Replace(sql.TrimEnd(), @"[\r\n]+\s*/$", string.Empty).TrimEnd();
        var isBlock = System.Text.RegularExpressions.Regex.IsMatch(text, @"^\s*(--[^\n]*\s*)*(begin|declare|create|<<)\b?[\s\S]*\bend(\s+\w+)?\s*;$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return isBlock ? text : text.TrimEnd(';').TrimEnd();
    }

    /// <summary>A value as JSON can hold it: the databases' own types (an interval, an address, a range) become text.</summary>
    public static object? Plain(object value) => value switch
    {
        string or bool or DateTime or DateTimeOffset or DateOnly or TimeOnly or TimeSpan or Guid or byte[] or decimal => value,
        double number when !double.IsFinite(number) => number.ToString(System.Globalization.CultureInfo.InvariantCulture),
        float number when !float.IsFinite(number) => number.ToString(System.Globalization.CultureInfo.InvariantCulture),
        ValueType when value.GetType().IsPrimitive => value,
        Array list => list.Cast<object?>().Select(item => item is null or DBNull ? null : Plain(item)).ToList(),
        _ => Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture),
    };

    /// <summary>
    /// A relative database file is looked for from the instance folder (not wherever the program was started). The file must exist
    /// unless the string says Mode=ReadWriteCreate or Memory: a mistyped name is an error, not a new empty database.
    /// </summary>
    public static string SqliteConnectionString(string connectionString, string workspaceRoot)
    {
        var builder = new SqliteConnectionStringBuilder(connectionString);
        var file = builder.DataSource;
        var inMemory = builder.Mode == SqliteOpenMode.Memory || file.Equals(":memory:", StringComparison.OrdinalIgnoreCase) || file.Length == 0;
        if (!inMemory && !Path.IsPathRooted(file)) builder.DataSource = Path.GetFullPath(Path.Combine(workspaceRoot, file));
        if (!inMemory && !connectionString.Contains("Mode", StringComparison.OrdinalIgnoreCase))
        {
            if (!File.Exists(builder.DataSource)) throw new FileNotFoundException($"The SQLite database file '{builder.DataSource}' does not exist. Check the connection string, or add Mode=ReadWriteCreate to create it.");
            builder.Mode = SqliteOpenMode.ReadWrite;
        }
        return builder.ToString();
    }
}

/// <summary>A small SQLite database with sample customers and orders (the same ids as the sample HTTP responses), for trying the SQL step.</summary>
public static class SampleDatabase
{
    public const string ProfileName = "SampleSqlite";

    /// <summary>The tables of the sample database.</summary>
    public const string Schema = """
            CREATE TABLE customers (id TEXT PRIMARY KEY, name TEXT NOT NULL, city TEXT, tier TEXT NOT NULL DEFAULT 'standard', active INTEGER NOT NULL DEFAULT 1);
            CREATE TABLE orders (id TEXT PRIMARY KEY, customer_id TEXT NOT NULL REFERENCES customers(id), status TEXT NOT NULL, total REAL NOT NULL, created TEXT NOT NULL);
            CREATE TABLE order_lines (order_id TEXT NOT NULL REFERENCES orders(id), line_no INTEGER NOT NULL, sku TEXT NOT NULL, qty INTEGER NOT NULL, price REAL NOT NULL, PRIMARY KEY (order_id, line_no));
        """;

    /// <summary>The sample rows.</summary>
    public const string Seed = """
            INSERT INTO customers (id, name, city, tier, active) VALUES
              ('C1', 'Eva Lind', 'Stockholm', 'gold', 1), ('C2', 'Jon Berg', 'Oslo', 'standard', 1),
              ('C3', 'Mia Koch', 'Berlin', 'silver', 1), ('C4', 'Ola Dahl', 'Bergen', 'standard', 0);
            INSERT INTO orders (id, customer_id, status, total, created) VALUES
              ('O1', 'C1', 'NEW', 59.90, '2026-11-01T09:00:00'), ('O2', 'C2', 'PAID', 120.00, '2026-11-02T10:30:00'),
              ('O3', 'C3', 'SHIPPED', 342.50, '2026-11-03T14:15:00'), ('O4', 'C1', 'CANCELLED', 15.00, '2026-11-04T08:45:00');
            INSERT INTO order_lines (order_id, line_no, sku, qty, price) VALUES
              ('O1', 1, 'PEN-01', 2, 9.95), ('O1', 2, 'INK-07', 4, 10.00), ('O2', 1, 'BOOK-22', 1, 120.00),
              ('O3', 1, 'DESK-90', 1, 300.00), ('O3', 2, 'LAMP-12', 1, 42.50), ('O4', 1, 'PEN-01', 1, 15.00);
            
        """;

    /// <summary>Creates the file with its tables and rows. An existing file is kept unless <paramref name="overwrite"/>.</summary>
    public static bool Create(string path, bool overwrite = false)
    {
        path = Path.GetFullPath(path);
        if (File.Exists(path))
        {
            if (!overwrite) return false;
            SqliteConnection.ClearAllPools();
            File.Delete(path);
        }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var connection = new SqliteConnection($"Data Source={path};Mode=ReadWriteCreate");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = Schema + "\n" + Seed;
        command.ExecuteNonQuery();
        return true;
    }

    /// <summary>
    /// Adds (or updates) a SQLite connection profile in the central settings file, keeping everything else in it.
    /// Returns true when the file changed.
    /// </summary>
    public static bool RegisterProfile(string settingsPath, string databasePath, string profileName = ProfileName)
    {
        var root = File.Exists(settingsPath) ? JsonNode.Parse(File.ReadAllText(settingsPath), documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject ?? new JsonObject() : new JsonObject();
        var connections = root["Connections"] as JsonObject;
        if (connections is null) { connections = new JsonObject(); root["Connections"] = connections; }
        var wanted = $"Data Source={Path.GetFullPath(databasePath)}";
        if (connections[profileName] is JsonObject existing && (string?)existing["Provider"] == Sqlite() && (string?)existing["ConnectionString"] == wanted) return false;
        connections[profileName] = new JsonObject { ["Provider"] = Sqlite(), ["ConnectionString"] = wanted, ["UseIntegratedSecurity"] = false };
        File.WriteAllText(settingsPath, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        return true;
    }

    private static string Sqlite() => SqlProviders.Sqlite;
}
