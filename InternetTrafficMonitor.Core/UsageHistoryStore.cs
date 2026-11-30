using System.Globalization;
using Microsoft.Data.Sqlite;

namespace InternetTrafficMonitor.Core;

public sealed record UsagePeriod(string Name, DateOnly Start, DateOnly End, TrafficBytes Bytes);
public sealed record UsageSummary(DateOnly Since, IReadOnlyList<UsagePeriod> Periods);
public sealed record DailyUsage(DateOnly Date, TrafficBytes Bytes);

public sealed class UsageHistoryStore(string path, TimeZoneInfo timeZone, string? previousPath = null)
{
    private static readonly TimeSpan BootTimestampTolerance = TimeSpan.FromMinutes(2);
    private readonly string _path = Path.GetFullPath(path);

    private static string LocalDataDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CloudCoreSoft");

    public static string DefaultPath => Path.Combine(LocalDataDirectory, "Internet Traffic Monitor", "usage.db");

    public static UsageHistoryStore OpenDefault(TimeZoneInfo timeZone) =>
        new(DefaultPath, timeZone, Path.Combine(LocalDataDirectory, "NetScope", "usage.db"));

    public IReadOnlyList<DailyUsage> ReadDays(DateOnly first, DateOnly last)
    {
        if (first > last || !File.Exists(_path))
            return [];
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = _path, DefaultTimeout = 2, Mode = SqliteOpenMode.ReadOnly, Pooling = false
        }.ToString());
        db.Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT day, downloaded, uploaded FROM usage_day WHERE day BETWEEN $first AND $last ORDER BY day";
        cmd.Parameters.AddWithValue("$first", FormatDate(first));
        cmd.Parameters.AddWithValue("$last", FormatDate(last));
        using var reader = cmd.ExecuteReader();
        var rows = new List<DailyUsage>();
        while (reader.Read())
            rows.Add(new(ParseDate(reader.GetString(0)), new(reader.GetInt64(1), reader.GetInt64(2))));
        return rows;
    }

    public UsageSummary Record(AdapterCounterSample sample)
    {
        var today = LocalDate(sample.ObservedAtUtc);
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        ImportPreviousHistory();
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = _path,
            DefaultTimeout = 2,
            Pooling = false
        }.ToString());
        connection.Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS tracking (id INTEGER PRIMARY KEY CHECK (id = 1), since TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS checkpoint (
                adapter TEXT PRIMARY KEY COLLATE NOCASE, observed_ticks INTEGER NOT NULL, uptime_ms INTEGER NOT NULL,
                downloaded INTEGER NOT NULL, uploaded INTEGER NOT NULL
            );
            CREATE TABLE IF NOT EXISTS usage_day (
                day TEXT PRIMARY KEY, downloaded INTEGER NOT NULL, uploaded INTEGER NOT NULL
            );
            INSERT OR IGNORE INTO tracking (id, since) VALUES (1, $today);
            """;
        command.Parameters.AddWithValue("$today", FormatDate(today));
        command.ExecuteNonQuery();
        command.Parameters.Clear();

        var checkpoints = new Dictionary<string, Checkpoint>(StringComparer.OrdinalIgnoreCase);
        command.CommandText = "SELECT adapter, observed_ticks, uptime_ms, downloaded, uploaded FROM checkpoint";
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                checkpoints[reader.GetString(0)] = new(new DateTimeOffset(reader.GetInt64(1), TimeSpan.Zero),
                    reader.GetInt64(2), new TrafficBytes(reader.GetInt64(3), reader.GetInt64(4)));
            }
        }

        var dailyDeltas = new Dictionary<DateOnly, TrafficBytes>();
        command.CommandText = """
            INSERT INTO checkpoint (adapter, observed_ticks, uptime_ms, downloaded, uploaded)
            VALUES ($adapter, $tick, $uptime, $down, $up)
            ON CONFLICT(adapter) DO UPDATE SET observed_ticks = excluded.observed_ticks,
                uptime_ms = excluded.uptime_ms, downloaded = excluded.downloaded, uploaded = excluded.uploaded
            """;
        command.Parameters.AddWithValue("$tick", sample.ObservedAtUtc.UtcTicks);
        command.Parameters.AddWithValue("$uptime", sample.UptimeMilliseconds);
        var adapterId = command.Parameters.Add("$adapter", SqliteType.Text);
        var down = command.Parameters.Add("$down", SqliteType.Integer);
        var up = command.Parameters.Add("$up", SqliteType.Integer);

        foreach (var (id, counts) in sample.Adapters)
        {
            if (checkpoints.TryGetValue(id, out var previous))
            {
                if (sample.ObservedAtUtc <= previous.ObservedAtUtc)
                    continue;

                if (SameBoot(previous, sample) && counts.Download >= previous.Bytes.Download &&
                    counts.Upload >= previous.Bytes.Upload)
                {
                    var delta = new TrafficBytes(counts.Download - previous.Bytes.Download, counts.Upload - previous.Bytes.Upload);
                    if (delta != default)
                        AddDays(dailyDeltas, previous.ObservedAtUtc, sample.ObservedAtUtc, delta);
                }
            }

            adapterId.Value = id;
            down.Value = counts.Download;
            up.Value = counts.Upload;
            command.ExecuteNonQuery();
        }

        command.Parameters.Clear();
        command.CommandText = """
            INSERT INTO usage_day (day, downloaded, uploaded) VALUES ($day, $down, $up)
            ON CONFLICT(day) DO UPDATE SET downloaded = downloaded + excluded.downloaded,
                uploaded = uploaded + excluded.uploaded
            """;
        var dayParameter = command.Parameters.Add("$day", SqliteType.Text);
        down = command.Parameters.Add("$down", SqliteType.Integer);
        up = command.Parameters.Add("$up", SqliteType.Integer);
        foreach (var (day, bytes) in dailyDeltas)
        {
            dayParameter.Value = FormatDate(day);
            down.Value = bytes.Download;
            up.Value = bytes.Upload;
            command.ExecuteNonQuery();
        }

        var summary = ReadSummary(command, today);
        transaction.Commit();
        return summary;
    }

    private void ImportPreviousHistory()
    {
        if (previousPath is null || File.Exists(_path) || !File.Exists(previousPath))
            return;

        string temporaryPath = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var previous = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = previousPath, Mode = SqliteOpenMode.ReadOnly, Pooling = false, DefaultTimeout = 2
            }.ToString()))
            using (var snapshot = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = temporaryPath, Pooling = false
            }.ToString()))
            {
                previous.Open();
                snapshot.Open();
                previous.BackupDatabase(snapshot);
            }
            try
            {
                File.Move(temporaryPath, _path);
            }
            catch (IOException) when (File.Exists(_path))
            {
                // Another instance completed the import first.
            }
        }
        finally
        {
            File.Delete(temporaryPath);
        }
    }

    private static bool SameBoot(Checkpoint previous, AdapterCounterSample current)
    {
        long uptimeDelta = current.UptimeMilliseconds - previous.UptimeMilliseconds;
        var wallDelta = current.ObservedAtUtc - previous.ObservedAtUtc;
        return uptimeDelta >= 0 &&
            (wallDelta - TimeSpan.FromMilliseconds(uptimeDelta)).Duration() <= BootTimestampTolerance;
    }

    private void AddDays(Dictionary<DateOnly, TrafficBytes> days, DateTimeOffset start, DateTimeOffset end,
        TrafficBytes delta)
    {
        DateOnly first = LocalDate(start);
        DateOnly last = LocalDate(end);
        if (first >= last)
        {
            days[last] = Sum(days.GetValueOrDefault(last), delta);
            return;
        }

        var assigned = new TrafficBytes();
        for (DateOnly day = first; day < last; day = day.AddDays(1))
        {
            DateTime midnight = day.AddDays(1).ToDateTime(TimeOnly.MinValue);
            while (timeZone.IsInvalidTime(midnight))
                midnight = midnight.AddMinutes(1);

            TimeSpan offset = timeZone.IsAmbiguousTime(midnight)
                ? timeZone.GetAmbiguousTimeOffsets(midnight).Max()
                : timeZone.GetUtcOffset(midnight);
            decimal fraction = Math.Clamp((decimal)(new DateTimeOffset(midnight, offset) - start).Ticks /
                (end - start).Ticks, 0m, 1m);
            var cumulative = new TrafficBytes(
                (long)(delta.Download * fraction), (long)(delta.Upload * fraction));
            days[day] = Sum(days.GetValueOrDefault(day),
                new(cumulative.Download - assigned.Download, cumulative.Upload - assigned.Upload));
            assigned = cumulative;
        }

        days[last] = Sum(days.GetValueOrDefault(last),
            new(delta.Download - assigned.Download, delta.Upload - assigned.Upload));
    }

    private static UsageSummary ReadSummary(SqliteCommand command, DateOnly today)
    {
        command.Parameters.Clear();
        command.CommandText = "SELECT since FROM tracking WHERE id = 1";
        var since = ParseDate((string)command.ExecuteScalar()!);
        var week = today.AddDays(-((int)today.DayOfWeek + 6) % 7);
        var month = new DateOnly(today.Year, today.Month, 1);
        var yesterday = today.AddDays(-1);
        UsagePeriod[] periods =
        [
            new("Today", today, today, default),
            new("Yesterday", yesterday, yesterday, default),
            new("Last week", week.AddDays(-7), week.AddDays(-1), default),
            new("This month", month, today, default),
            new("Last month", month.AddMonths(-1), month.AddDays(-1), default),
            new("This year", new DateOnly(today.Year, 1, 1), today, default),
            new("Lifetime", since, today, default)
        ];

        command.CommandText = "SELECT day, downloaded, uploaded FROM usage_day";
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var date = ParseDate(reader.GetString(0));
            var bytes = new TrafficBytes(reader.GetInt64(1), reader.GetInt64(2));
            for (int i = 0; i < periods.Length; i++)
            {
                var period = periods[i];
                if (i == periods.Length - 1 || (date >= period.Start && date <= period.End))
                    periods[i] = period with { Bytes = Sum(period.Bytes, bytes) };
            }
        }

        return new(since, periods);
    }

    private DateOnly LocalDate(DateTimeOffset time) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(time, timeZone).DateTime);

    private static TrafficBytes Sum(TrafficBytes a, TrafficBytes b) =>
        new(a.Download + b.Download, a.Upload + b.Upload);

    private static string FormatDate(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private static DateOnly ParseDate(string value) => DateOnly.ParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture);
    private sealed record Checkpoint(DateTimeOffset ObservedAtUtc, long UptimeMilliseconds, TrafficBytes Bytes);
}
