using AiMedical.Domain.Clinical;
using AiMedical.Domain.Ports;
using AiMedical.Domain.Primitives;
using AiMedical.Storage.Internal;
using AiMedical.Storage.Migrations;
using AiMedical.Storage.Security;
using Microsoft.Data.Sqlite;

namespace AiMedical.Storage.Repositories;

/// <summary>
/// SQLCipher-backed implementation of <see cref="IGroundingCacheRepository"/> storing PHI-free biomedical
/// <see cref="CachedEvidenceEntry"/> and <see cref="EvidenceChunk"/> records in <c>grounding_evidence_cache</c>.
/// </summary>
public sealed class SqliteGroundingCacheRepository : IGroundingCacheRepository
{
    private readonly SqlCipherConnectionFactory _connectionFactory;
    private readonly TimeProvider _timeProvider;
    private readonly Guid? _scopedUserId;

    /// <summary>
    /// Initializes a new instance of the <see cref="SqliteGroundingCacheRepository"/> class backed by <c>{DataRoot}/reference/grounding_cache.db</c>.
    /// </summary>
    /// <param name="connectionFactory">SQLCipher connection factory.</param>
    /// <param name="timeProvider">Deterministic clock source.</param>
    public SqliteGroundingCacheRepository(
        SqlCipherConnectionFactory connectionFactory,
        TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(connectionFactory);
        ArgumentNullException.ThrowIfNull(timeProvider);
        _connectionFactory = connectionFactory;
        _timeProvider = timeProvider;
        _scopedUserId = null;
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="SqliteGroundingCacheRepository"/> class backed by a specific user's <c>medical.db</c>.
    /// </summary>
    /// <param name="connectionFactory">SQLCipher connection factory.</param>
    /// <param name="timeProvider">Deterministic clock source.</param>
    /// <param name="userId">Optional UUIDv7 tenant identifier when storing inside <c>medical.db</c>.</param>
    public SqliteGroundingCacheRepository(
        SqlCipherConnectionFactory connectionFactory,
        TimeProvider timeProvider,
        Guid userId)
    {
        ArgumentNullException.ThrowIfNull(connectionFactory);
        ArgumentNullException.ThrowIfNull(timeProvider);
        _ = VaultKeyManager.ValidateAndFormatUuidV7(userId, nameof(userId));
        _connectionFactory = connectionFactory;
        _timeProvider = timeProvider;
        _scopedUserId = userId;
    }

    /// <inheritdoc />
    public async Task<CachedEvidenceEntry?> GetByCacheKeyAsync(
        string cacheKeySha256Hex,
        DateTimeOffset asOfUtc,
        bool allowStaleFallback,
        CancellationToken ct)
    {
        string normalizedKey = SqliteValueCodec.NormalizeSha256HexLower(cacheKeySha256Hex, nameof(cacheKeySha256Hex));

        SqliteConnection connection = await OpenInitializedConnectionAsync(ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            CacheHeaderRow? header = await ReadCacheHeaderAsync(connection, normalizedKey, ct).ConfigureAwait(false);
            if (header is null || (!allowStaleFallback && header.ExpiresAtUtc <= asOfUtc))
            {
                return null;
            }

            List<EvidenceChunk> chunks = await ReadCacheChunksAsync(connection, normalizedKey, ct).ConfigureAwait(false);
            return new CachedEvidenceEntry(
                CacheKeySha256Hex: normalizedKey,
                Provider: header.Provider,
                RawPayloadSha256Hex: header.RawPayloadSha256,
                FetchedAtUtc: header.FetchedAtUtc,
                ExpiresAtUtc: header.ExpiresAtUtc,
                Chunks: chunks);
        }
    }

    private static async Task<CacheHeaderRow?> ReadCacheHeaderAsync(
        SqliteConnection connection,
        string normalizedKey,
        CancellationToken ct)
    {
        using SqliteCommand headerCmd = connection.CreateCommand();
        headerCmd.CommandText = """
            SELECT provider, raw_payload_sha256_hex, fetched_at_utc, expires_at_utc
            FROM grounding_evidence_cache
            WHERE cache_key_sha256_hex = $key;
            """;
        headerCmd.Parameters.AddWithValue("$key", normalizedKey);

        SqliteDataReader headerReader = await headerCmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        await using (headerReader.ConfigureAwait(false))
        {
            if (!await headerReader.ReadAsync(ct).ConfigureAwait(false))
            {
                return null;
            }

            return new CacheHeaderRow(
                headerReader.GetString(0),
                headerReader.GetString(1),
                SqliteValueCodec.ParseUtc(headerReader.GetString(2)),
                SqliteValueCodec.ParseUtc(headerReader.GetString(3)));
        }
    }

    private static async Task<List<EvidenceChunk>> ReadCacheChunksAsync(
        SqliteConnection connection,
        string normalizedKey,
        CancellationToken ct)
    {
        List<EvidenceChunk> chunks = [];
        using SqliteCommand chunkCmd = connection.CreateCommand();
        chunkCmd.CommandText = """
            SELECT chunk_id, source_id, tier, provider, canonical_external_id,
                   title, publication_year, section_heading, verbatim_excerpt,
                   chunk_sha256_hex, fetched_at_utc, spontaneous_reporting_signal_only
            FROM grounding_evidence_chunks
            WHERE cache_key_sha256_hex = $key
            ORDER BY chunk_order ASC;
            """;
        chunkCmd.Parameters.AddWithValue("$key", normalizedKey);

        SqliteDataReader chunkReader = await chunkCmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        await using (chunkReader.ConfigureAwait(false))
        {
            while (await chunkReader.ReadAsync(ct).ConfigureAwait(false))
            {
                chunks.Add(MapChunk(chunkReader));
            }
        }

        return chunks;
    }

    /// <inheritdoc />
    public async Task<EvidenceChunk?> GetChunkByIdAsync(Guid chunkId, CancellationToken ct)
    {
        if (chunkId == Guid.Empty)
        {
            return null;
        }

        SqliteConnection connection = await OpenInitializedConnectionAsync(ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            using SqliteCommand cmd = connection.CreateCommand();
            cmd.CommandText = """
                SELECT chunk_id, source_id, tier, provider, canonical_external_id,
                       title, publication_year, section_heading, verbatim_excerpt,
                       chunk_sha256_hex, fetched_at_utc, spontaneous_reporting_signal_only
                FROM grounding_evidence_chunks
                WHERE chunk_id = $chunk_id;
                """;
            cmd.Parameters.AddWithValue("$chunk_id", UuidV7.FormatCanonical(chunkId));

            SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            await using (reader.ConfigureAwait(false))
            {
                return await reader.ReadAsync(ct).ConfigureAwait(false) ? MapChunk(reader) : null;
            }
        }
    }

    /// <inheritdoc />
    public async Task UpsertAsync(CachedEvidenceEntry entry, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.Chunks is null || string.IsNullOrWhiteSpace(entry.Provider))
        {
            throw new ArgumentException("Cache entry Provider and Chunks must be populated.", nameof(entry));
        }

        string normalizedKey = SqliteValueCodec.NormalizeSha256HexLower(entry.CacheKeySha256Hex, nameof(entry));
        string normalizedRawSha = SqliteValueCodec.NormalizeSha256HexLower(entry.RawPayloadSha256Hex, nameof(entry));

        SqliteConnection connection = await OpenInitializedConnectionAsync(ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            System.Data.Common.DbTransaction transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
            await using (transaction.ConfigureAwait(false))
            {
                SqliteTransaction sqliteTx = (SqliteTransaction)transaction;
                await UpsertCacheHeaderAndClearOldChunksAsync(connection, sqliteTx, entry, normalizedKey, normalizedRawSha, ct).ConfigureAwait(false);

                for (int order = 0; order < entry.Chunks.Count; order++)
                {
                    await UpsertSingleChunkAsync(connection, sqliteTx, normalizedKey, order, entry.Chunks[order], ct).ConfigureAwait(false);
                }

                await transaction.CommitAsync(ct).ConfigureAwait(false);
            }
        }
    }

    private static async Task UpsertCacheHeaderAndClearOldChunksAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        CachedEvidenceEntry entry,
        string normalizedKey,
        string normalizedRawSha,
        CancellationToken ct)
    {
        using (SqliteCommand upsertHeader = connection.CreateCommand())
        {
            upsertHeader.Transaction = transaction;
            upsertHeader.CommandText = """
                INSERT INTO grounding_evidence_cache (
                    cache_key_sha256_hex, provider, raw_payload_sha256_hex, fetched_at_utc, expires_at_utc
                ) VALUES (
                    $key, $provider, $raw_sha, $fetched_at, $expires_at
                )
                ON CONFLICT(cache_key_sha256_hex) DO UPDATE SET
                    provider = excluded.provider,
                    raw_payload_sha256_hex = excluded.raw_payload_sha256_hex,
                    fetched_at_utc = excluded.fetched_at_utc,
                    expires_at_utc = excluded.expires_at_utc;
                """;
            upsertHeader.Parameters.AddWithValue("$key", normalizedKey);
            upsertHeader.Parameters.AddWithValue("$provider", entry.Provider.Trim());
            upsertHeader.Parameters.AddWithValue("$raw_sha", normalizedRawSha);
            upsertHeader.Parameters.AddWithValue("$fetched_at", SqliteValueCodec.FormatUtc(entry.FetchedAtUtc));
            upsertHeader.Parameters.AddWithValue("$expires_at", SqliteValueCodec.FormatUtc(entry.ExpiresAtUtc));
            await upsertHeader.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        using SqliteCommand deleteOldChunks = connection.CreateCommand();
        deleteOldChunks.Transaction = transaction;
        deleteOldChunks.CommandText = "DELETE FROM grounding_evidence_chunks WHERE cache_key_sha256_hex = $key;";
        deleteOldChunks.Parameters.AddWithValue("$key", normalizedKey);
        await deleteOldChunks.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task UpsertSingleChunkAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string normalizedKey,
        int order,
        EvidenceChunk chunk,
        CancellationToken ct)
    {
        string canonicalChunkId = VaultKeyManager.ValidateAndFormatUuidV7(chunk.ChunkId, nameof(chunk));
        string canonicalSourceId = VaultKeyManager.ValidateAndFormatUuidV7(chunk.SourceId, nameof(chunk));
        string chunkSha = SqliteValueCodec.NormalizeSha256HexLower(chunk.ChunkSha256Hex, nameof(chunk));

        using SqliteCommand insertChunk = connection.CreateCommand();
        insertChunk.Transaction = transaction;
        insertChunk.CommandText = """
            INSERT INTO grounding_evidence_chunks (
                chunk_id, cache_key_sha256_hex, chunk_order, source_id, tier, provider,
                canonical_external_id, title, publication_year, section_heading,
                verbatim_excerpt, chunk_sha256_hex, fetched_at_utc, spontaneous_reporting_signal_only
            ) VALUES (
                $chunk_id, $key, $chunk_order, $source_id, $tier, $provider,
                $external_id, $title, $pub_year, $section_heading,
                $excerpt, $chunk_sha, $fetched_at, $signal_only
            )
            ON CONFLICT(chunk_id) DO UPDATE SET
                cache_key_sha256_hex = excluded.cache_key_sha256_hex,
                chunk_order = excluded.chunk_order,
                source_id = excluded.source_id,
                tier = excluded.tier,
                provider = excluded.provider,
                canonical_external_id = excluded.canonical_external_id,
                title = excluded.title,
                publication_year = excluded.publication_year,
                section_heading = excluded.section_heading,
                verbatim_excerpt = excluded.verbatim_excerpt,
                chunk_sha256_hex = excluded.chunk_sha256_hex,
                fetched_at_utc = excluded.fetched_at_utc,
                spontaneous_reporting_signal_only = excluded.spontaneous_reporting_signal_only;
            """;
        insertChunk.Parameters.AddWithValue("$chunk_id", canonicalChunkId);
        insertChunk.Parameters.AddWithValue("$key", normalizedKey);
        insertChunk.Parameters.AddWithValue("$chunk_order", order);
        insertChunk.Parameters.AddWithValue("$source_id", canonicalSourceId);
        insertChunk.Parameters.AddWithValue("$tier", SqliteValueCodec.ToWireEnum(chunk.Tier));
        insertChunk.Parameters.AddWithValue("$provider", chunk.Provider.Trim());
        insertChunk.Parameters.AddWithValue("$external_id", chunk.CanonicalExternalId.Trim());
        insertChunk.Parameters.AddWithValue("$title", chunk.Title.Trim());
        insertChunk.Parameters.AddWithValue("$pub_year", SqliteValueCodec.FormatNullableObject(chunk.PublicationYear));
        insertChunk.Parameters.AddWithValue("$section_heading", SqliteValueCodec.FormatNullableString(chunk.SectionHeading));
        insertChunk.Parameters.AddWithValue("$excerpt", chunk.VerbatimExcerpt);
        insertChunk.Parameters.AddWithValue("$chunk_sha", chunkSha);
        insertChunk.Parameters.AddWithValue("$fetched_at", SqliteValueCodec.FormatUtc(chunk.FetchedAtUtc));
        insertChunk.Parameters.AddWithValue("$signal_only", chunk.SpontaneousReportingSignalOnly ? 1 : 0);
        await insertChunk.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<int> PruneExpiredBeforeAsync(DateTimeOffset cutoffUtc, CancellationToken ct)
    {
        SqliteConnection connection = await OpenInitializedConnectionAsync(ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            using SqliteCommand cmd = connection.CreateCommand();
            cmd.CommandText = "DELETE FROM grounding_evidence_cache WHERE expires_at_utc < $cutoff;";
            cmd.Parameters.AddWithValue("$cutoff", SqliteValueCodec.FormatUtc(cutoffUtc));
            return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
    }

    private async Task<SqliteConnection> OpenInitializedConnectionAsync(CancellationToken ct)
    {
        if (_scopedUserId.HasValue)
        {
            SqliteConnection userConn = await _connectionFactory.OpenMedicalVaultConnectionAsync(_scopedUserId.Value, ct).ConfigureAwait(false);
            try
            {
                await MedicalVaultSchemaMigrator.MigrateAsync(userConn, _timeProvider, ct).ConfigureAwait(false);
                return userConn;
            }
            catch
            {
                await userConn.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }

        SqliteConnection cacheConn = await _connectionFactory.OpenGroundingCacheConnectionAsync(ct).ConfigureAwait(false);
        try
        {
            await MedicalVaultSchemaMigrator.MigrateGroundingCacheAsync(cacheConn, _timeProvider, ct).ConfigureAwait(false);
            return cacheConn;
        }
        catch
        {
            await cacheConn.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private static EvidenceChunk MapChunk(SqliteDataReader reader) =>
        new(
            ChunkId: SqliteValueCodec.ReadGuid(reader, 0),
            SourceId: SqliteValueCodec.ReadGuid(reader, 1),
            Tier: SqliteValueCodec.ParseWireEnum<EvidenceTier>(reader.GetString(2)),
            Provider: reader.GetString(3),
            CanonicalExternalId: reader.GetString(4),
            Title: reader.GetString(5),
            PublicationYear: SqliteValueCodec.ReadNullableInt32(reader, 6),
            SectionHeading: SqliteValueCodec.ReadNullableString(reader, 7),
            VerbatimExcerpt: reader.GetString(8),
            ChunkSha256Hex: reader.GetString(9),
            FetchedAtUtc: SqliteValueCodec.ParseUtc(reader.GetString(10)),
            SpontaneousReportingSignalOnly: reader.GetInt64(11) == 1L);

    private sealed record CacheHeaderRow(
        string Provider,
        string RawPayloadSha256,
        DateTimeOffset FetchedAtUtc,
        DateTimeOffset ExpiresAtUtc);
}
