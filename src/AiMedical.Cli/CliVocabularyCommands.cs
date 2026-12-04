using System.Globalization;
using System.Text.Json;
using AiMedical.ClinicalEngine.Standardization;
using AiMedical.ClinicalEngine.Terminology;
using AiMedical.Domain.ControlPlane;
using AiMedical.Domain.Primitives;
using AiMedical.Domain.Standardization;
using AiMedical.Storage.Migrations;
using AiMedical.Storage.Repositories;
using AiMedical.Storage.Security;
using Microsoft.Data.Sqlite;

namespace AiMedical.Cli;

/// <summary>
/// Implements <c>aimed vocabulary verify</c> and <c>aimed recode</c> (<c>SPEC-08</c> Section 6 &amp; <c>SPEC-12</c> W1-1).
/// </summary>
internal static class CliVocabularyCommands
{
    public static async Task<int> ExecuteVocabularyVerifyAsync(
        CliInvocationContext context,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        TerminologyBundle bundle = TerminologyBundle.Default;
        StandardizationEngine engine = new(bundle);

        DateOnly sampleDate = new(2026, 12, 1);
        StandardizedReadingResult ldlMmol = engine.Standardize(new StandardizationDraftInput("LDL-C", "2.48", "mmol/L", "<3.4", LocalDate: sampleDate));
        StandardizedReadingResult ldlMg = engine.Standardize(new StandardizationDraftInput("LDL Cholesterol", "96", "mg/dL", "<130", LocalDate: sampleDate));
        StandardizedReadingResult refusedPanel = engine.Standardize(new StandardizationDraftInput("Lipid panel", "1", "", LocalDate: sampleDate));

        if (ldlMmol.Outcome != CodingOutcome.Coded
            || ldlMg.Outcome != CodingOutcome.Coded
            || !string.Equals(ldlMmol.SeriesId, ldlMg.SeriesId, StringComparison.Ordinal)
            || refusedPanel.Outcome != CodingOutcome.Refused
            || bundle.Icpc3CodeCount < 1000)
        {
            throw new CliCommandException(CliExitCode.UnexpectedError, "Terminology self-check failed cross-unit LDL series unification, ICPC-3 count, or category refusal.");
        }

        if (context.JsonOutput)
        {
            var dto = new CliWireContracts.VocabularyVerifyJsonResponseDto(
                Ok: true,
                BundleVersion: bundle.BundleVersion,
                LoincCodeCount: bundle.LoincCodeCount,
                AliasKeyCount: bundle.AliasKeyCount,
                Icpc3Count: bundle.Icpc3CodeCount,
                MolarAnalyteCount: bundle.MolarAnalyteCount,
                BiologicalVariationCount: bundle.BiologicalVariationCount);
            await context.Stdout.WriteLineAsync(JsonSerializer.Serialize(dto, CliJsonContext.Default.VocabularyVerifyJsonResponseDto)).ConfigureAwait(false);
        }
        else
        {
            await context.Stdout.WriteLineAsync(string.Create(
                CultureInfo.InvariantCulture,
                $"Terminology bundle OK: {bundle.BundleVersion} (LOINC={bundle.LoincCodeCount}, Aliases={bundle.AliasKeyCount}, ICPC-3={bundle.Icpc3CodeCount}, Molar={bundle.MolarAnalyteCount}, BioVar={bundle.BiologicalVariationCount})"))
                .ConfigureAwait(false);
        }

        return (int)CliExitCode.Success;
    }

    public static async Task<int> ExecuteRecodeVaultsAsync(
        CliInvocationContext context,
        CancellationToken ct)
    {
        CliConfigurationResolver.EnsureTelemetryDisabledForCommand(context.Environment);
        string dataRoot = CliConfigurationResolver.ResolveAndValidateDataRoot(
            context.CliDataRoot,
            context.CliDataRootExplicit,
            context.Environment);
        using VaultKeyManager keyManager = CliConfigurationResolver.CreateVaultKeyManager(dataRoot, context.Environment);
        SqlCipherConnectionFactory factory = new(keyManager);
        await ControlPlaneSchemaMigrator.MigrateAsync(factory, context.TimeProvider, ct).ConfigureAwait(false);
        SqliteControlPlaneRepository controlRepo = new(factory);

        StandardizationEngine engine = new(TerminologyBundle.Default);
        IReadOnlyList<AccountRecord> accounts = await controlRepo.ListAccountsAsync(AccountStatus.Active, ct).ConfigureAwait(false);

        int vaultCount = 0;
        int recodedCount = 0;
        foreach (AccountRecord account in accounts)
        {
            string dbPath = keyManager.GetUserMedicalDatabasePath(account.UserId);
            if (!File.Exists(dbPath))
            {
                continue;
            }

            await MedicalVaultSchemaMigrator.ProvisionAndMigrateUserVaultAsync(account.UserId, account.VaultKdfSalt, factory, context.TimeProvider, ct).ConfigureAwait(false);
            SqliteConnection conn = await factory.OpenMedicalVaultConnectionAsync(account.UserId, account.VaultKdfSalt, ct).ConfigureAwait(false);
            await using (conn.ConfigureAwait(false))
            {
                recodedCount += await RecodeSingleVaultAsync(conn, engine, context.TimeProvider, ct).ConfigureAwait(false);
                vaultCount++;
            }
        }

        if (context.JsonOutput)
        {
            var dto = new CliWireContracts.RecodeJsonResponseDto(true, engine.BundleVersion, vaultCount, recodedCount);
            await context.Stdout.WriteLineAsync(JsonSerializer.Serialize(dto, CliJsonContext.Default.RecodeJsonResponseDto)).ConfigureAwait(false);
        }
        else
        {
            await context.Stdout.WriteLineAsync(string.Create(CultureInfo.InvariantCulture, $"Recoded {recodedCount} observation(s) across {vaultCount} active vault(s) under {engine.BundleVersion}."))
                .ConfigureAwait(false);
        }

        return (int)CliExitCode.Success;
    }

    private static async Task<int> RecodeSingleVaultAsync(
        SqliteConnection conn,
        StandardizationEngine engine,
        TimeProvider timeProvider,
        CancellationToken ct)
    {
        List<(string ObsId, string PatId, string Kind, string DateStr, string Name, string Val, string Unit, string RefR, string Flag, string Panel, string Spec)> rows = [];
        using (SqliteCommand select = conn.CreateCommand())
        {
            select.CommandText = """
                SELECT observation_id, patient_id, kind, local_date, name_text, value_text,
                       unit_text, ref_range_text, printed_flag_text, panel_heading_text, specimen_text
                FROM observations
                WHERE record_status = 'final';
                """;
            SqliteDataReader reader = await select.ExecuteReaderAsync(ct).ConfigureAwait(false);
            await using (reader.ConfigureAwait(false))
            {
                while (await reader.ReadAsync(ct).ConfigureAwait(false))
                {
                    rows.Add((
                        reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
                        reader.GetString(4), reader.GetString(5), reader.GetString(6), reader.GetString(7),
                        reader.GetString(8), reader.GetString(9), reader.GetString(10)));
                }
            }
        }

        string nowIso = timeProvider.GetUtcNow().UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
        foreach (var r in rows)
        {
            ObservationKind kind = r.Kind switch
            {
                "symptom" => ObservationKind.Symptom,
                "condition" => ObservationKind.Condition,
                "note" => ObservationKind.Note,
                _ => ObservationKind.Measurement,
            };
            DateOnly localDate = DateOnly.ParseExact(r.DateStr, "yyyy-MM-dd", CultureInfo.InvariantCulture);
            StandardizedReadingResult std = engine.Standardize(new StandardizationDraftInput(
                r.Name, r.Val, r.Unit, r.RefR, r.Flag, r.Panel, r.Spec, kind, localDate));
            if (!std.IsQualityAccepted)
            {
                continue;
            }

            await UpdateRecodedRowAsync(conn, r.ObsId, r.PatId, std, nowIso, ct).ConfigureAwait(false);
        }

        return rows.Count;
    }

    private static async Task UpdateRecodedRowAsync(
        SqliteConnection conn,
        string obsId,
        string patId,
        StandardizedReadingResult std,
        string nowIso,
        CancellationToken ct)
    {
        string outcome = std.Outcome switch
        {
            CodingOutcome.Coded => "coded",
            CodingOutcome.Refused => "refused",
            _ => "needs_input",
        };
        string reasonKind = string.Empty;
        if (!string.Equals(outcome, "coded", StringComparison.Ordinal))
        {
            reasonKind = string.IsNullOrEmpty(std.ReasonKind) ? "engine:no-match" : std.ReasonKind;
        }

        using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT OR REPLACE INTO observation_codings (
                observation_id, patient_id, coding_outcome, code_system, code_value,
                display_name_en, series_id, method_equivalence_key, reason_kind, reason_detail,
                bundle_version, decided_by_rule, updated_at_utc
            ) VALUES (
                $obs_id, $pat_id, $outcome, $sys, $code,
                $disp, $series, $method_key, $r_kind, $r_detail,
                $bundle, $rule, $now
            );
            """;
        cmd.Parameters.AddWithValue("$obs_id", obsId);
        cmd.Parameters.AddWithValue("$pat_id", patId);
        cmd.Parameters.AddWithValue("$outcome", outcome);
        cmd.Parameters.AddWithValue("$sys", std.CodeSystem);
        cmd.Parameters.AddWithValue("$code", std.CodeValue);
        cmd.Parameters.AddWithValue("$disp", std.DisplayNameEn);
        cmd.Parameters.AddWithValue("$series", std.SeriesId);
        cmd.Parameters.AddWithValue("$method_key", std.MethodEquivalenceKey);
        cmd.Parameters.AddWithValue("$r_kind", reasonKind);
        cmd.Parameters.AddWithValue("$r_detail", std.ReasonDetail);
        cmd.Parameters.AddWithValue("$bundle", std.BundleVersion);
        cmd.Parameters.AddWithValue("$rule", std.DecidedByRule);
        cmd.Parameters.AddWithValue("$now", nowIso);
        _ = await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }
}
