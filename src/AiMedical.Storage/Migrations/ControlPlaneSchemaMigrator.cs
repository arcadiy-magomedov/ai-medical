using System.Security.Cryptography;
using System.Text;
using AiMedical.Storage.Internal;
using AiMedical.Storage.Security;
using Microsoft.Data.Sqlite;

namespace AiMedical.Storage.Migrations;

/// <summary>
/// Applies forward-only, idempotent SQLite <c>STRICT</c> schema migrations to <c>{DataRoot}/control.db</c> (ADR-002, ADR-007, ADR-009, ADR-010 &amp; ADR-011).
/// </summary>
public static class ControlPlaneSchemaMigrator
{
    /// <summary>
    /// Current control-plane schema migration version.
    /// </summary>
    public const int CurrentVersion = 5;

    private const string MigrationNameV1 = "0001_control_plane_strict_baseline";
    private const string MigrationNameV2 = "0002_managed_specialist_bots";
    private const string MigrationNameV3 = "0003_inbound_update_inbox";
    private const string MigrationNameV4 = "0004_specialist_referral_audit_events";
    private const string MigrationNameV5 = "0005_telemetry_events";

    private const string BootstrapSchemaMigrationsSql = """
        CREATE TABLE IF NOT EXISTS schema_migrations (
            version         INTEGER NOT NULL PRIMARY KEY,
            name            TEXT    NOT NULL UNIQUE,
            checksum_sha256 TEXT    NOT NULL CHECK (length(checksum_sha256) = 64),
            applied_at_utc  TEXT    NOT NULL
        ) STRICT;
        """;

    private const string MigrationV1Sql = """
        CREATE TABLE IF NOT EXISTS control_state (
            singleton_id       INTEGER NOT NULL PRIMARY KEY CHECK (singleton_id = 1),
            allowlist_revision INTEGER NOT NULL DEFAULT 1 CHECK (allowlist_revision >= 1)
        ) STRICT;

        INSERT OR IGNORE INTO control_state (singleton_id, allowlist_revision) VALUES (1, 1);

        CREATE TABLE IF NOT EXISTS accounts (
            user_id            TEXT NOT NULL PRIMARY KEY
                               CHECK (length(user_id) = 36 AND user_id = lower(user_id)),
            display_name       TEXT NOT NULL
                               CHECK (length(trim(display_name)) BETWEEN 1 AND 120),
            vault_kdf_salt     BLOB NOT NULL
                               CHECK (length(vault_kdf_salt) = 32),
            status             TEXT NOT NULL DEFAULT 'pending_onboarding'
                               CHECK (status IN ('pending_onboarding', 'active', 'suspended', 'revoked')),
            preferred_lang_tag TEXT NOT NULL DEFAULT 'en'
                               CHECK (length(preferred_lang_tag) BETWEEN 2 AND 16),
            created_at_utc     TEXT NOT NULL,
            activated_at_utc   TEXT,
            updated_at_utc     TEXT NOT NULL,
            revoked_at_utc     TEXT,
            revocation_reason  TEXT,
            CHECK (
                (status = 'revoked' AND revoked_at_utc IS NOT NULL)
                OR (status != 'revoked' AND revoked_at_utc IS NULL)
            ),
            CHECK (
                (status = 'pending_onboarding' AND activated_at_utc IS NULL)
                OR (status != 'pending_onboarding')
            )
        ) STRICT;

        CREATE TABLE IF NOT EXISTS onboarding_invites (
            invite_id                    TEXT    NOT NULL PRIMARY KEY
                                         CHECK (length(invite_id) = 36 AND invite_id = lower(invite_id)),
            user_id                      TEXT    NOT NULL,
            token_sha256                 BLOB    NOT NULL UNIQUE
                                         CHECK (length(token_sha256) = 32),
            invite_state                 TEXT    NOT NULL DEFAULT 'pending'
                                         CHECK (invite_state IN (
                                             'pending',
                                             'redeemed',
                                             'revoked',
                                             'revoked_leaked_in_group',
                                             'expired'
                                         )),
            revocation_reason            TEXT
                                         CHECK (revocation_reason IS NULL OR length(trim(revocation_reason)) > 0),
            created_at_utc               TEXT    NOT NULL,
            expires_at_utc               TEXT    NOT NULL,
            redeemed_at_utc              TEXT,
            redeemed_by_telegram_user_id INTEGER,
            redeemed_telegram_chat_id    INTEGER,
            revoked_at_utc               TEXT,
            CHECK (expires_at_utc > created_at_utc),
            CHECK (
                (invite_state = 'redeemed'
                    AND redeemed_at_utc IS NOT NULL
                    AND redeemed_by_telegram_user_id IS NOT NULL
                    AND redeemed_telegram_chat_id IS NOT NULL)
                OR (invite_state != 'redeemed'
                    AND redeemed_at_utc IS NULL
                    AND redeemed_by_telegram_user_id IS NULL
                    AND redeemed_telegram_chat_id IS NULL)
            ),
            CHECK (
                (invite_state IN ('revoked', 'revoked_leaked_in_group') AND revoked_at_utc IS NOT NULL)
                OR (invite_state NOT IN ('revoked', 'revoked_leaked_in_group') AND revoked_at_utc IS NULL)
            ),
            CHECK (
                invite_state != 'revoked_leaked_in_group'
                OR revocation_reason = 'revoked_leaked_in_group'
            ),
            FOREIGN KEY (user_id) REFERENCES accounts(user_id) ON DELETE RESTRICT
        ) STRICT;

        CREATE INDEX IF NOT EXISTS ix_onboarding_invites_user_state
            ON onboarding_invites(user_id, invite_state);

        CREATE INDEX IF NOT EXISTS ix_onboarding_invites_expires
            ON onboarding_invites(expires_at_utc)
            WHERE invite_state = 'pending';

        CREATE TABLE IF NOT EXISTS telegram_bindings (
            binding_id         TEXT    NOT NULL PRIMARY KEY
                               CHECK (length(binding_id) = 36 AND binding_id = lower(binding_id)),
            user_id            TEXT    NOT NULL,
            telegram_user_id   INTEGER NOT NULL UNIQUE CHECK (telegram_user_id > 0),
            telegram_chat_id   INTEGER NOT NULL UNIQUE CHECK (telegram_chat_id > 0),
            chat_type          TEXT    NOT NULL DEFAULT 'private'
                               CHECK (chat_type = 'private'),
            redeemed_invite_id TEXT    NOT NULL UNIQUE,
            is_active          INTEGER NOT NULL DEFAULT 1
                               CHECK (is_active IN (0, 1)),
            bound_at_utc       TEXT    NOT NULL,
            revoked_at_utc     TEXT,
            UNIQUE (user_id, telegram_chat_id),
            CHECK (
                (is_active = 1 AND revoked_at_utc IS NULL)
                OR (is_active = 0 AND revoked_at_utc IS NOT NULL)
            ),
            FOREIGN KEY (user_id)            REFERENCES accounts(user_id) ON DELETE RESTRICT,
            FOREIGN KEY (redeemed_invite_id) REFERENCES onboarding_invites(invite_id) ON DELETE RESTRICT
        ) STRICT;

        CREATE INDEX IF NOT EXISTS ix_telegram_bindings_active_lookup
            ON telegram_bindings(telegram_user_id, telegram_chat_id)
            WHERE is_active = 1;

        CREATE TABLE IF NOT EXISTS topic_patient_routes (
            route_id           TEXT    NOT NULL PRIMARY KEY
                               CHECK (length(route_id) = 36 AND route_id = lower(route_id)),
            user_id            TEXT    NOT NULL,
            telegram_chat_id   INTEGER NOT NULL,
            message_thread_id  INTEGER NOT NULL CHECK (message_thread_id >= 0),
            patient_id         TEXT    NOT NULL
                               CHECK (length(patient_id) = 36 AND patient_id = lower(patient_id)),
            topic_purpose      TEXT    NOT NULL DEFAULT 'clinical'
                               CHECK (topic_purpose IN ('clinical', 'personal_trainer')),
            route_status       TEXT    NOT NULL DEFAULT 'active'
                               CHECK (route_status IN ('active', 'archived')),
            created_at_utc     TEXT    NOT NULL,
            updated_at_utc     TEXT    NOT NULL,
            CHECK (topic_purpose = 'clinical' OR message_thread_id > 0),
            UNIQUE (telegram_chat_id, message_thread_id),
            UNIQUE (user_id, patient_id, topic_purpose),
            FOREIGN KEY (user_id, telegram_chat_id)
                REFERENCES telegram_bindings(user_id, telegram_chat_id) ON DELETE RESTRICT
        ) STRICT;

        CREATE INDEX IF NOT EXISTS ix_topic_patient_routes_patient_purpose
            ON topic_patient_routes(user_id, patient_id, topic_purpose, route_status);

        CREATE INDEX IF NOT EXISTS ix_topic_patient_routes_lookup
            ON topic_patient_routes(telegram_chat_id, message_thread_id, route_status, topic_purpose);

        CREATE TABLE IF NOT EXISTS processed_updates (
            update_id        INTEGER NOT NULL PRIMARY KEY,
            telegram_chat_id INTEGER NOT NULL,
            received_at_utc  TEXT    NOT NULL
        ) STRICT;

        CREATE INDEX IF NOT EXISTS ix_processed_updates_received
            ON processed_updates(received_at_utc);

        CREATE TABLE IF NOT EXISTS security_audit_events (
            event_id          INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
            occurred_at_utc   TEXT    NOT NULL,
            event_type        TEXT    NOT NULL
                              CHECK (event_type IN (
                                  'account_provisioned',
                                  'account_status_changed',
                                  'onboarding_completed',
                                  'invite_issued',
                                  'invite_redeemed',
                                  'invite_revoked',
                                  'invite_revoked_leaked_in_group',
                                  'invite_rejected',
                                  'unauthorized_update_dropped',
                                  'unmapped_topic_blocked',
                                  'topic_route_bound',
                                  'topic_route_archived',
                                  'pdf_identity_verified',
                                  'pdf_identity_quarantined',
                                  'pdf_identity_rerouted',
                                  'pdf_identity_confirmed_alias',
                                  'pdf_identity_discarded',
                                  'document_deleted',
                                  'vault_exported',
                                  'vault_integrity_error'
                              )),
            outcome           TEXT    NOT NULL
                              CHECK (outcome IN ('allowed', 'denied', 'quarantined', 'error')),
            actor_kind        TEXT    NOT NULL
                              CHECK (actor_kind IN ('cli_admin', 'telegram_user', 'system_guard')),
            user_id           TEXT,
            telegram_user_id  INTEGER,
            telegram_chat_id  INTEGER,
            message_thread_id INTEGER,
            patient_id        TEXT,
            details_json      TEXT    NOT NULL DEFAULT '{}'
                              CHECK (json_valid(details_json) AND json_type(details_json) = 'object'),
            FOREIGN KEY (user_id) REFERENCES accounts(user_id) ON DELETE SET NULL
        ) STRICT;

        CREATE INDEX IF NOT EXISTS ix_security_audit_events_time
            ON security_audit_events(occurred_at_utc DESC);

        CREATE INDEX IF NOT EXISTS ix_security_audit_events_user_time
            ON security_audit_events(user_id, occurred_at_utc DESC)
            WHERE user_id IS NOT NULL;

        CREATE TRIGGER IF NOT EXISTS trg_security_audit_no_update
        BEFORE UPDATE ON security_audit_events
        BEGIN
            SELECT RAISE(ABORT, 'security_audit_events is append-only; UPDATE is prohibited.');
        END;

        CREATE TRIGGER IF NOT EXISTS trg_security_audit_no_delete
        BEFORE DELETE ON security_audit_events
        BEGIN
            SELECT RAISE(ABORT, 'security_audit_events is append-only; DELETE is prohibited.');
        END;
        """;

    private const string MigrationV2Sql = """
        CREATE TABLE IF NOT EXISTS managed_specialist_bots (
            bot_record_id       TEXT    NOT NULL PRIMARY KEY
                                CHECK (length(bot_record_id) = 36 AND bot_record_id = lower(bot_record_id)),
            user_id             TEXT    NOT NULL,
            owner_telegram_id   INTEGER NOT NULL CHECK (owner_telegram_id > 0),
            managed_bot_user_id INTEGER NOT NULL UNIQUE CHECK (managed_bot_user_id > 0),
            bot_username        TEXT    NOT NULL CHECK (length(trim(bot_username)) > 0),
            bot_display_name    TEXT    NOT NULL CHECK (length(trim(bot_display_name)) > 0),
            persona_kind        TEXT    NOT NULL
                                CHECK (persona_kind IN ('general_physician', 'personal_trainer', 'nutritionist', 'diabetologist')),
            status              TEXT    NOT NULL DEFAULT 'active'
                                CHECK (status IN ('active', 'revoked')),
            created_at_utc      TEXT    NOT NULL,
            updated_at_utc      TEXT    NOT NULL,
            UNIQUE (user_id, persona_kind),
            FOREIGN KEY (user_id) REFERENCES accounts(user_id) ON DELETE RESTRICT
        ) STRICT;

        CREATE INDEX IF NOT EXISTS ix_managed_specialist_bots_active
            ON managed_specialist_bots(status, user_id);

        CREATE TABLE topic_patient_routes_v2 (
            route_id           TEXT    NOT NULL PRIMARY KEY
                               CHECK (length(route_id) = 36 AND route_id = lower(route_id)),
            user_id            TEXT    NOT NULL,
            telegram_chat_id   INTEGER NOT NULL,
            message_thread_id  INTEGER NOT NULL CHECK (message_thread_id >= 0),
            patient_id         TEXT    NOT NULL
                               CHECK (length(patient_id) = 36 AND patient_id = lower(patient_id)),
            topic_purpose      TEXT    NOT NULL DEFAULT 'clinical'
                               CHECK (topic_purpose IN ('clinical', 'personal_trainer', 'nutritionist', 'diabetologist')),
            route_status       TEXT    NOT NULL DEFAULT 'active'
                               CHECK (route_status IN ('active', 'archived')),
            created_at_utc     TEXT    NOT NULL,
            updated_at_utc     TEXT    NOT NULL,
            CHECK (topic_purpose = 'clinical' OR message_thread_id > 0),
            UNIQUE (telegram_chat_id, message_thread_id),
            UNIQUE (user_id, patient_id, topic_purpose),
            FOREIGN KEY (user_id, telegram_chat_id)
                REFERENCES telegram_bindings(user_id, telegram_chat_id) ON DELETE RESTRICT
        ) STRICT;

        INSERT INTO topic_patient_routes_v2 (
            route_id, user_id, telegram_chat_id, message_thread_id,
            patient_id, topic_purpose, route_status, created_at_utc, updated_at_utc
        )
        SELECT
            route_id, user_id, telegram_chat_id, message_thread_id,
            patient_id, topic_purpose, route_status, created_at_utc, updated_at_utc
        FROM topic_patient_routes;

        DROP TABLE topic_patient_routes;
        ALTER TABLE topic_patient_routes_v2 RENAME TO topic_patient_routes;

        CREATE INDEX IF NOT EXISTS ix_topic_patient_routes_patient_purpose
            ON topic_patient_routes(user_id, patient_id, topic_purpose, route_status);

        CREATE INDEX IF NOT EXISTS ix_topic_patient_routes_lookup
            ON topic_patient_routes(telegram_chat_id, message_thread_id, route_status, topic_purpose);
        """;

    private const string MigrationV3Sql = """
        CREATE TABLE IF NOT EXISTS inbound_update_inbox (
            inbox_id           INTEGER NOT NULL PRIMARY KEY,
            user_id            TEXT    NOT NULL REFERENCES accounts(user_id) ON DELETE CASCADE,
            patient_id         TEXT    NOT NULL CHECK (length(patient_id) = 36 AND patient_id = lower(patient_id)),
            route_id           TEXT    CHECK (route_id IS NULL OR (length(route_id) = 36 AND route_id = lower(route_id))),
            topic_purpose      TEXT    NOT NULL CHECK (topic_purpose IN ('clinical', 'personal_trainer', 'nutritionist', 'diabetologist')),
            allowlist_revision INTEGER NOT NULL CHECK (allowlist_revision >= 1),
            envelope_json      TEXT    NOT NULL CHECK (json_valid(envelope_json)),
            relay_status       TEXT    NOT NULL CHECK (relay_status IN ('accepted_pending_dispatch', 'dispatched', 'aborted_revoked')),
            created_at_utc     TEXT    NOT NULL,
            updated_at_utc     TEXT    NOT NULL
        ) STRICT;

        CREATE INDEX IF NOT EXISTS ix_inbound_update_inbox_pending
            ON inbound_update_inbox(relay_status, created_at_utc ASC)
            WHERE relay_status = 'accepted_pending_dispatch';
        """;

    private const string MigrationV4Sql = """
        DROP TRIGGER IF EXISTS trg_security_audit_no_update;
        DROP TRIGGER IF EXISTS trg_security_audit_no_delete;
        DROP TABLE IF EXISTS security_audit_events_v4;

        CREATE TABLE security_audit_events_v4 (
            event_id          INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
            occurred_at_utc   TEXT    NOT NULL,
            event_type        TEXT    NOT NULL
                              CHECK (event_type IN (
                                  'account_provisioned',
                                  'account_status_changed',
                                  'onboarding_completed',
                                  'invite_issued',
                                  'invite_redeemed',
                                  'invite_revoked',
                                  'invite_revoked_leaked_in_group',
                                  'invite_rejected',
                                  'unauthorized_update_dropped',
                                  'unmapped_topic_blocked',
                                  'topic_route_bound',
                                  'topic_route_archived',
                                  'pdf_identity_verified',
                                  'pdf_identity_quarantined',
                                  'pdf_identity_rerouted',
                                  'pdf_identity_confirmed_alias',
                                  'pdf_identity_discarded',
                                  'document_deleted',
                                  'vault_exported',
                                  'vault_integrity_error',
                                  'specialist_referral_routed',
                                  'uninstalled_specialist_referral_requested'
                              )),
            outcome           TEXT    NOT NULL
                              CHECK (outcome IN ('allowed', 'denied', 'quarantined', 'error')),
            actor_kind        TEXT    NOT NULL
                              CHECK (actor_kind IN ('cli_admin', 'telegram_user', 'system_guard')),
            user_id           TEXT,
            telegram_user_id  INTEGER,
            telegram_chat_id  INTEGER,
            message_thread_id INTEGER,
            patient_id        TEXT,
            details_json      TEXT    NOT NULL DEFAULT '{}'
                              CHECK (json_valid(details_json) AND json_type(details_json) = 'object'),
            FOREIGN KEY (user_id) REFERENCES accounts(user_id) ON DELETE SET NULL
        ) STRICT;

        INSERT INTO security_audit_events_v4 (
            event_id, occurred_at_utc, event_type, outcome, actor_kind,
            user_id, telegram_user_id, telegram_chat_id, message_thread_id, patient_id, details_json
        )
        SELECT
            event_id, occurred_at_utc, event_type, outcome, actor_kind,
            user_id, telegram_user_id, telegram_chat_id, message_thread_id, patient_id, details_json
        FROM security_audit_events;

        DROP TABLE security_audit_events;
        ALTER TABLE security_audit_events_v4 RENAME TO security_audit_events;

        CREATE INDEX IF NOT EXISTS ix_security_audit_events_time
            ON security_audit_events(occurred_at_utc DESC);

        CREATE INDEX IF NOT EXISTS ix_security_audit_events_user_time
            ON security_audit_events(user_id, occurred_at_utc DESC)
            WHERE user_id IS NOT NULL;

        CREATE TRIGGER IF NOT EXISTS trg_security_audit_no_update
        BEFORE UPDATE ON security_audit_events
        BEGIN
            SELECT RAISE(ABORT, 'security_audit_events is append-only; UPDATE is prohibited.');
        END;

        CREATE TRIGGER IF NOT EXISTS trg_security_audit_no_delete
        BEFORE DELETE ON security_audit_events
        BEGIN
            SELECT RAISE(ABORT, 'security_audit_events is append-only; DELETE is prohibited.');
        END;
        """;

    private const string MigrationV5Sql = """
        CREATE TABLE IF NOT EXISTS telemetry_events (
            telemetry_id    INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
            occurred_at_utc TEXT    NOT NULL,
            metric_name     TEXT    NOT NULL CHECK (length(trim(metric_name)) > 0),
            event_category  TEXT    NOT NULL CHECK (event_category IN ('operational', 'quality')),
            outcome         TEXT    NOT NULL DEFAULT '',
            duration_ms     REAL    CHECK (duration_ms IS NULL OR duration_ms >= 0.0),
            numeric_value   REAL,
            tags_json       TEXT    NOT NULL DEFAULT '{}'
                            CHECK (json_valid(tags_json) AND json_type(tags_json) = 'object')
        ) STRICT;

        CREATE INDEX IF NOT EXISTS ix_telemetry_events_time
            ON telemetry_events(occurred_at_utc DESC, metric_name);
        """;

    /// <summary>
    /// Opens <c>{DataRoot}/control.db</c> via <paramref name="connectionFactory"/> and applies all pending <c>STRICT</c> schema migrations idempotently.
    /// </summary>
    /// <param name="connectionFactory">SQLCipher connection factory.</param>
    /// <param name="timeProvider">Deterministic clock source.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A task representing the asynchronous migration operation.</returns>
    public static async Task MigrateAsync(
        SqlCipherConnectionFactory connectionFactory,
        TimeProvider timeProvider,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(connectionFactory);
        ArgumentNullException.ThrowIfNull(timeProvider);

        SqliteConnection connection = await connectionFactory.OpenControlConnectionAsync(ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            await MigrateAsync(connection, timeProvider, ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Applies all pending control-plane <c>STRICT</c> schema migrations to an open <see cref="SqliteConnection"/> idempotently.
    /// </summary>
    /// <param name="connection">Open SQLCipher connection to <c>control.db</c>.</param>
    /// <param name="timeProvider">Deterministic clock source.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A task representing the asynchronous migration operation.</returns>
    public static async Task MigrateAsync(
        SqliteConnection connection,
        TimeProvider timeProvider,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(timeProvider);

        using (SqliteCommand bootstrap = connection.CreateCommand())
        {
            bootstrap.CommandText = BootstrapSchemaMigrationsSql;
            await bootstrap.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await ApplyMigrationIfNeededAsync(connection, 1, MigrationNameV1, timeProvider, ct).ConfigureAwait(false);
        await ApplyMigrationIfNeededAsync(connection, 2, MigrationNameV2, timeProvider, ct).ConfigureAwait(false);
        await ApplyMigrationIfNeededAsync(connection, 3, MigrationNameV3, timeProvider, ct).ConfigureAwait(false);
        await ApplyMigrationIfNeededAsync(connection, 4, MigrationNameV4, timeProvider, ct).ConfigureAwait(false);
        await ApplyMigrationIfNeededAsync(connection, 5, MigrationNameV5, timeProvider, ct).ConfigureAwait(false);
    }

    private static async Task ApplyMigrationIfNeededAsync(
        SqliteConnection connection,
        int version,
        string migrationName,
        TimeProvider timeProvider,
        CancellationToken ct)
    {
        string migrationSql = ResolveControlPlaneMigrationSql(version);
        string expectedChecksum = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(migrationSql)));

        if (await IsControlMigrationAppliedAsync(connection, version, expectedChecksum, ct).ConfigureAwait(false))
        {
            return;
        }

        System.Data.Common.DbTransaction transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        await using (transaction.ConfigureAwait(false))
        {
            using (SqliteCommand ddlCmd = connection.CreateCommand())
            {
                ddlCmd.Transaction = (SqliteTransaction)transaction;
                if (version == 1)
                {
                    ddlCmd.CommandText = MigrationV1Sql;
                }
                else if (version == 2)
                {
                    ddlCmd.CommandText = MigrationV2Sql;
                }
                else if (version == 3)
                {
                    ddlCmd.CommandText = MigrationV3Sql;
                }
                else if (version == 4)
                {
                    ddlCmd.CommandText = MigrationV4Sql;
                }
                else
                {
                    ddlCmd.CommandText = MigrationV5Sql;
                }

                await ddlCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            using (SqliteCommand recordCmd = connection.CreateCommand())
            {
                recordCmd.Transaction = (SqliteTransaction)transaction;
                recordCmd.CommandText = """
                    INSERT INTO schema_migrations (version, name, checksum_sha256, applied_at_utc)
                    VALUES ($version, $name, $checksum, $applied_at);
                    """;
                recordCmd.Parameters.AddWithValue("$version", version);
                recordCmd.Parameters.AddWithValue("$name", migrationName);
                recordCmd.Parameters.AddWithValue("$checksum", expectedChecksum);
                recordCmd.Parameters.AddWithValue("$applied_at", SqliteValueCodec.FormatUtc(timeProvider.GetUtcNow()));
                await recordCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            await transaction.CommitAsync(ct).ConfigureAwait(false);
        }
    }

    private static string ResolveControlPlaneMigrationSql(int version) =>
        version switch
        {
            1 => MigrationV1Sql,
            2 => MigrationV2Sql,
            3 => MigrationV3Sql,
            4 => MigrationV4Sql,
            5 => MigrationV5Sql,
            _ => throw new ArgumentOutOfRangeException(nameof(version), version, "Unsupported control-plane migration version."),
        };

    private static async Task<bool> IsControlMigrationAppliedAsync(
        SqliteConnection connection,
        int version,
        string expectedChecksum,
        CancellationToken ct)
    {
        using SqliteCommand checkCmd = connection.CreateCommand();
        checkCmd.CommandText = "SELECT checksum_sha256 FROM schema_migrations WHERE version = $version;";
        checkCmd.Parameters.AddWithValue("$version", version);
        object? existing = await checkCmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        if (existing is not string recordedChecksum)
        {
            return false;
        }

        if (!string.Equals(recordedChecksum, expectedChecksum, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Control-plane schema migration v{version} checksum mismatch detected.");
        }

        return true;
    }
}
