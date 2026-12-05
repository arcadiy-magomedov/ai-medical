using System.Text.Json;
using AiMedical.Domain.ControlPlane;
using AiMedical.Storage.Internal;
using Microsoft.Data.Sqlite;

namespace AiMedical.Storage.Repositories;

public sealed partial class SqliteControlPlaneRepository
{
    private const string InsertTelemetryEventSql = """
        INSERT INTO telemetry_events (
            occurred_at_utc, metric_name, event_category, outcome, duration_ms, numeric_value, tags_json
        ) VALUES (
            $occurred_at, $metric_name, $category, $outcome, $duration_ms, $numeric_value, $tags_json
        );
        SELECT last_insert_rowid();
        """;

    private const string SelectTelemetryEventsSinceSql = """
        SELECT telemetry_id, occurred_at_utc, metric_name, event_category, outcome, duration_ms, numeric_value, tags_json
        FROM telemetry_events
        WHERE occurred_at_utc >= $since_utc
        ORDER BY occurred_at_utc ASC, telemetry_id ASC;
        """;

    /// <inheritdoc />
    public async Task<long> AppendTelemetryEventAsync(
        NewTelemetryEvent telemetryEvent,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(telemetryEvent);
        ValidateTelemetryEvent(telemetryEvent);

        SqliteConnection connection = await _connectionFactory.OpenControlConnectionAsync(ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            return await InsertSingleTelemetryEventInternalAsync(connection, transaction: null, telemetryEvent, ct)
                .ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async Task AppendTelemetryEventsBatchAsync(
        IReadOnlyList<NewTelemetryEvent> telemetryEvents,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(telemetryEvents);
        if (telemetryEvents.Count == 0)
        {
            return;
        }

        foreach (NewTelemetryEvent item in telemetryEvents)
        {
            if (item is null)
            {
                throw new ArgumentException("Telemetry event batch cannot contain null items.", nameof(telemetryEvents));
            }

            ValidateTelemetryEvent(item);
        }

        SqliteConnection connection = await _connectionFactory.OpenControlConnectionAsync(ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            System.Data.Common.DbTransaction transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
            await using (transaction.ConfigureAwait(false))
            {
                SqliteTransaction sqliteTx = (SqliteTransaction)transaction;
                foreach (NewTelemetryEvent item in telemetryEvents)
                {
                    _ = await InsertSingleTelemetryEventInternalAsync(connection, sqliteTx, item, ct).ConfigureAwait(false);
                }

                await transaction.CommitAsync(ct).ConfigureAwait(false);
            }
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<TelemetryEventRecord>> ListTelemetryEventsSinceAsync(
        DateTimeOffset sinceUtc,
        CancellationToken ct = default)
    {
        SqliteConnection connection = await _connectionFactory.OpenControlConnectionAsync(ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            using SqliteCommand cmd = connection.CreateCommand();
            cmd.CommandText = SelectTelemetryEventsSinceSql;
            cmd.Parameters.AddWithValue("$since_utc", SqliteValueCodec.FormatUtc(sinceUtc));

            List<TelemetryEventRecord> records = [];
            SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            await using (reader.ConfigureAwait(false))
            {
                while (await reader.ReadAsync(ct).ConfigureAwait(false))
                {
                    records.Add(MapTelemetryEventRecord(reader));
                }
            }

            return records;
        }
    }

    private static void ValidateTelemetryEvent(NewTelemetryEvent item)
    {
        if (string.IsNullOrWhiteSpace(item.MetricName))
        {
            throw new ArgumentException("Telemetry MetricName must not be blank.", nameof(item));
        }

        if (!string.Equals(item.EventCategory, "operational", StringComparison.Ordinal)
            && !string.Equals(item.EventCategory, "quality", StringComparison.Ordinal))
        {
            throw new ArgumentException("Telemetry EventCategory must be 'operational' or 'quality'.", nameof(item));
        }

        if (item.DurationMs is < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(item), "Telemetry DurationMs must be non-negative.");
        }
    }

    private static async Task<long> InsertSingleTelemetryEventInternalAsync(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        NewTelemetryEvent item,
        CancellationToken ct)
    {
        string tagsJson = item.Tags is { Count: > 0 }
            ? JsonSerializer.Serialize(item.Tags)
            : "{}";

        using SqliteCommand cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = InsertTelemetryEventSql;
        cmd.Parameters.AddWithValue("$occurred_at", SqliteValueCodec.FormatUtc(item.OccurredAtUtc));
        cmd.Parameters.AddWithValue("$metric_name", item.MetricName.Trim());
        cmd.Parameters.AddWithValue("$category", item.EventCategory);
        cmd.Parameters.AddWithValue("$outcome", item.Outcome ?? string.Empty);
        cmd.Parameters.AddWithValue("$duration_ms", SqliteValueCodec.FormatNullableObject(item.DurationMs));
        cmd.Parameters.AddWithValue("$numeric_value", SqliteValueCodec.FormatNullableObject(item.NumericValue));
        cmd.Parameters.AddWithValue("$tags_json", tagsJson);

        object? scalar = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return scalar is long id ? id : 0L;
    }

    private static readonly IReadOnlyDictionary<string, string> _emptyTags =
        new Dictionary<string, string>(0, StringComparer.Ordinal);

    private static TelemetryEventRecord MapTelemetryEventRecord(SqliteDataReader reader)
    {
        string rawTags = reader.GetString(7);
        Dictionary<string, string>? parsed = string.IsNullOrWhiteSpace(rawTags)
            ? null
            : JsonSerializer.Deserialize<Dictionary<string, string>>(rawTags);

        return new TelemetryEventRecord(
            TelemetryId: reader.GetInt64(0),
            OccurredAtUtc: SqliteValueCodec.ParseUtc(reader.GetString(1)),
            MetricName: reader.GetString(2),
            EventCategory: reader.GetString(3),
            Outcome: reader.GetString(4),
            DurationMs: reader.IsDBNull(5) ? null : reader.GetDouble(5),
            NumericValue: reader.IsDBNull(6) ? null : reader.GetDouble(6),
            Tags: parsed is null ? _emptyTags : parsed);
    }
}
