using System.Globalization;

namespace InfluxdbManager.Core;

/// <summary>Only factory-generated, single, explicitly targeted InfluxQL mutations.</summary>
public sealed class ManagementCommand
{
    private ManagementCommand(string database, string target, string sql, bool serverScoped, bool destructive, bool extended = false, bool createsRetention = false)
    {
        Database = database; Target = target; Sql = sql; ServerScoped = serverScoped; Destructive = destructive; RequiresExtendedRetentionOptions = extended; CreatesRetentionPolicy = createsRetention;
    }
    public string Database { get; }
    public string Target { get; }
    public string Sql { get; }
    public bool ServerScoped { get; }
    public bool Destructive { get; }
    public bool RequiresExtendedRetentionOptions { get; }
    public bool CreatesRetentionPolicy { get; }

    public static ManagementCommand CreateDatabase(string database) =>
        new(database, database, "CREATE DATABASE " + QuoteTarget(database), true, false);
    public static ManagementCommand DropDatabase(string database) =>
        new(database, database, "DROP DATABASE " + QuoteTarget(database), true, true);
    public static ManagementCommand CreateRetentionPolicy(string database, string policy, string duration,
        int replication, string? shardDuration = null, bool makeDefault = false) =>
        Retention(database, policy, duration, replication, shardDuration, makeDefault, false);
    public static ManagementCommand AlterRetentionPolicy(string database, string policy, string duration,
        int replication, string? shardDuration = null, bool makeDefault = false) =>
        Retention(database, policy, duration, replication, shardDuration, makeDefault, true);
    public static ManagementCommand DropRetentionPolicy(string database, string policy) =>
        new(database, policy, "DROP RETENTION POLICY " + QuoteTarget(policy) +
            " ON " + QuoteTarget(database), false, true);
    public static ManagementCommand DropMeasurement(string database, string measurement) =>
        Measurement(database, measurement, false);
    public static ManagementCommand DropMeasurementSeries(string database, string measurement) =>
        Measurement(database, measurement, true);

    private static ManagementCommand Measurement(string database, string measurement, bool series)
    {
        _ = QuoteTarget(database);
        return new(database, measurement, (series ? "DROP SERIES FROM " : "DROP MEASUREMENT ") +
            QuoteTarget(measurement), false, true);
    }

    private static ManagementCommand Retention(string database, string policy, string duration,
        int replication, string? shardDuration, bool makeDefault, bool alter)
    {
        if (replication is < 1 or > 32767) throw new ArgumentOutOfRangeException(nameof(replication));
        string sql = (alter ? "ALTER" : "CREATE") + " RETENTION POLICY " + QuoteTarget(policy) +
            " ON " + QuoteTarget(database) + " DURATION " + ValidateDuration(duration, true) +
            " REPLICATION " + replication.ToString(CultureInfo.InvariantCulture);
        if (!string.IsNullOrEmpty(shardDuration)) sql += " SHARD DURATION " + ValidateDuration(shardDuration, false);
        if (makeDefault) sql += " DEFAULT";
        // Any duration change can expire existing data; always require destructive confirmation for ALTER.
        return new(database, policy, sql, false, alter, replication != 1 || !string.IsNullOrEmpty(shardDuration), !alter);
    }

    private static string QuoteTarget(string name)
    {
        // MiniInflux 0.11's management parser does not unescape quoted identifiers; its DROP
        // SERIES parser also searches WHERE before respecting quotes. Fail closed on ambiguous
        // names across supported engines rather than risk a different target or broad delete.
        if (string.IsNullOrWhiteSpace(name) || name.Any(c => c is '"' or '\'' or '\\' or ';' or ',' or '/' || char.IsControl(c)) ||
            name.Contains(" WHERE ", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("The management target contains ambiguous syntax.");
        return InfluxHttpClient.QuoteIdentifier(name);
    }

    private static string ValidateDuration(string value, bool retention)
    {
        if (retention && (value.Equals("INF", StringComparison.OrdinalIgnoreCase) || value == "0s")) return "INF";
        // Parse bounded integer units, including composite Go/Influx durations. Reject overflow
        // before reaching a server that might wrap a retention deadline.
        if (string.IsNullOrEmpty(value) || value.Length > 64) throw new ArgumentException("Invalid duration.");
        long total = 0;
        int i = 0;
        try
        {
            while (i < value.Length)
            {
                int start = i;
                while (i < value.Length && value[i] is >= '0' and <= '9') i++;
                if (start == i || !long.TryParse(value.AsSpan(start, i-start), NumberStyles.None,
                    CultureInfo.InvariantCulture, out long count)) throw new ArgumentException("Invalid duration.");
                int unitStart = i;
                while (i < value.Length && (value[i] is >= 'a' and <= 'z' || value[i] == 'µ')) i++;
                long factor = value[unitStart..i] switch
                {
                    "w" => 604800000000000, "d" => 86400000000000, "h" => 3600000000000,
                    "m" => 60000000000, "s" => 1000000000, "ms" => 1000000, "u" or "µ" or "µs" => 1000,
                    "ns" => 1, _ => throw new ArgumentException("Invalid duration unit.")
                };
                total = checked(total + checked(count * factor));
            }
        }
        catch (OverflowException) { throw new ArgumentException("Duration exceeds Int64 nanoseconds."); }
        if (total <= 0) throw new ArgumentException("Duration must be positive (or INF).");
        return value;
    }
}
