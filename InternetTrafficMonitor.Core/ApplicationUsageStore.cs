using System.Globalization;
using Microsoft.Data.Sqlite;

namespace InternetTrafficMonitor.Core;

public sealed record ApplicationUsage(string Path, TrafficBytes Today, TrafficBytes ThisMonth, TrafficBytes Lifetime,
    TrafficBytes Range);

public sealed record ApplicationUsageReport(ApplicationUsage[] Rows, string Status, bool Available = true);

public sealed class ApplicationUsageStore(string path)
{
    private const string Schema = """
        CREATE TABLE IF NOT EXISTS application_day (
            path TEXT COLLATE NOCASE NOT NULL, day TEXT NOT NULL,
            downloaded INTEGER NOT NULL, uploaded INTEGER NOT NULL, PRIMARY KEY (path, day)
        );
        """;

    public static ApplicationUsageStore OpenDefault() => new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CloudCoreSoft",
        MonitorProduct.Name, "app-usage.db"));

    public void Append(IReadOnlyDictionary<(DateOnly Day, string Path), TrafficBytes> usage)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var db = Open(SqliteOpenMode.ReadWriteCreate);
        using var transaction = db.BeginTransaction();
        using var cmd = db.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = Schema;
        cmd.ExecuteNonQuery();
        cmd.CommandText = """
            INSERT INTO application_day VALUES ($path, $day, $down, $up)
            ON CONFLICT(path, day) DO UPDATE SET
                downloaded = downloaded + excluded.downloaded, uploaded = uploaded + excluded.uploaded;
            """;
        var executable = cmd.Parameters.Add("$path", SqliteType.Text);
        var day = cmd.Parameters.Add("$day", SqliteType.Text);
        var down = cmd.Parameters.Add("$down", SqliteType.Integer);
        var up = cmd.Parameters.Add("$up", SqliteType.Integer);
        foreach (var (key, bytes) in usage)
        {
            executable.Value = key.Path;
            day.Value = Day(key.Day);
            down.Value = bytes.Download;
            up.Value = bytes.Upload;
            cmd.ExecuteNonQuery();
        }
        transaction.Commit();
    }

    public ApplicationUsage[] Read(DateOnly first, DateOnly last, DateOnly today)
    {
        if (!File.Exists(path) || first > last)
            return [];
        using var db = Open(SqliteOpenMode.ReadOnly);
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            SELECT path,
                SUM(CASE WHEN day = $today THEN downloaded ELSE 0 END),
                SUM(CASE WHEN day = $today THEN uploaded ELSE 0 END),
                SUM(CASE WHEN day BETWEEN $month AND $today THEN downloaded ELSE 0 END),
                SUM(CASE WHEN day BETWEEN $month AND $today THEN uploaded ELSE 0 END),
                SUM(downloaded), SUM(uploaded),
                SUM(CASE WHEN day BETWEEN $first AND $last THEN downloaded ELSE 0 END),
                SUM(CASE WHEN day BETWEEN $first AND $last THEN uploaded ELSE 0 END)
            FROM application_day GROUP BY path
            ORDER BY 8 DESC, 9 DESC, 6 DESC, 7 DESC LIMIT 1500;
            """;
        cmd.Parameters.AddWithValue("$today", Day(today));
        cmd.Parameters.AddWithValue("$month", Day(new DateOnly(today.Year, today.Month, 1)));
        cmd.Parameters.AddWithValue("$first", Day(first));
        cmd.Parameters.AddWithValue("$last", Day(last));
        using var reader = cmd.ExecuteReader();
        var rows = new List<ApplicationUsage>();
        while (reader.Read())
        {
            rows.Add(new ApplicationUsage(reader.GetString(0), new(reader.GetInt64(1), reader.GetInt64(2)),
                new(reader.GetInt64(3), reader.GetInt64(4)), new(reader.GetInt64(5), reader.GetInt64(6)),
                new(reader.GetInt64(7), reader.GetInt64(8))));
        }
        return rows.ToArray();
    }

    private SqliteConnection Open(SqliteOpenMode mode)
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path, Mode = mode, DefaultTimeout = 1, Pooling = false
        }.ToString());
        try
        {
            db.Open();
            return db;
        }
        catch
        {
            db.Dispose();
            throw;
        }
    }

    private static string Day(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
