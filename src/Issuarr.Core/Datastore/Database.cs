using System.Data;
using Dapper;
using Issuarr.Core.Configuration;
using Microsoft.Data.Sqlite;

namespace Issuarr.Core.Datastore;

public interface IDatabase
{
    IDbConnection Open();
    string ConnectionString { get; }
    void Initialize();
}

public class Database : IDatabase
{
    private volatile bool _initialized;
    private readonly object _initLock = new();

    static Database()
    {
        DefaultTypeMap.MatchNamesWithUnderscores = false;
        SqlMapper.AddTypeHandler(new DateTimeUtcHandler());
        JsonListHandler.Register();
        SqlMapper.AddTypeHandler(new JsonDictionaryHandler());
        SqlMapper.AddTypeHandler(new DoubleHandler());
    }

    public Database(AppFolders folders)
        : this(new SqliteConnectionStringBuilder
        {
            DataSource = folders.DatabaseFile,
            Cache = SqliteCacheMode.Default,
            ForeignKeys = true,
            DefaultTimeout = 30,
        }.ToString())
    {
    }

    public Database(string connectionString)
    {
        ConnectionString = connectionString;
    }

    public string ConnectionString { get; }

    public void Initialize()
    {
        if (_initialized)
        {
            return;
        }

        lock (_initLock)
        {
            if (_initialized)
            {
                return;
            }

            using var conn = new SqliteConnection(ConnectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            var isMemory = ConnectionString.Contains(":memory:", StringComparison.OrdinalIgnoreCase)
                           || ConnectionString.Contains("Mode=Memory", StringComparison.OrdinalIgnoreCase);
            cmd.CommandText = isMemory
                ? "PRAGMA busy_timeout=10000; PRAGMA temp_store=MEMORY;"
                : "PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL; PRAGMA busy_timeout=10000; PRAGMA temp_store=MEMORY;";
            cmd.ExecuteNonQuery();
            _initialized = true;
        }
    }

    public IDbConnection Open()
    {
        var conn = new SqliteConnection(ConnectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "PRAGMA busy_timeout=10000;";
        cmd.ExecuteNonQuery();
        return conn;
    }

    /// <summary>
    /// SQLite may hand back a REAL column's whole-number values as integers; Dapper can't mix
    /// the two in one result set, so always convert.
    /// </summary>
    private class DoubleHandler : SqlMapper.TypeHandler<double>
    {
        public override void SetValue(IDbDataParameter parameter, double value) => parameter.Value = value;

        public override double Parse(object value) => Convert.ToDouble(value, System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>SQLite stores DateTimes as text; make sure they come back as UTC.</summary>
    private class DateTimeUtcHandler : SqlMapper.TypeHandler<DateTime>
    {
        public override void SetValue(IDbDataParameter parameter, DateTime value) =>
            parameter.Value = value.ToUniversalTime().ToString("O");

        public override DateTime Parse(object value) =>
            DateTime.SpecifyKind(DateTime.Parse((string)value, null, System.Globalization.DateTimeStyles.RoundtripKind), DateTimeKind.Utc);
    }
}
