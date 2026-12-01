using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AiMedical.Domain.Clinical;
using AiMedical.Domain.Ports;
using AiMedical.Domain.Primitives;
using AiMedical.Grounding.Configuration;
using AiMedical.Grounding.Provenance;
using AiMedical.Grounding.Resilience;
using AiMedical.Grounding.Security;

namespace AiMedical.Grounding.Connectors;

/// <summary>
/// Read-only pharmacology and supplement safety connector querying OpenFDA (<c>api.fda.gov/drug/label.json</c>
/// and <c>drug/event.json</c>) and NLM RxNav (<c>rxnav.nlm.nih.gov/REST/</c>) for DailyMed/SPL regulatory labels,
/// contraindications, pediatric use, drug/laboratory test interactions, pharmacologic classes, and caveated FAERS signals.
/// </summary>
public sealed partial class OpenFdaAndRxNavClient : IBiomedicalEvidenceProvider
{
    private const string DailyMedProviderId = "DailyMed";
    private const string OpenFdaProviderId = "OpenFda";
    private const string RxNavProviderId = "RxNav";

    private static readonly LabelSectionSpec[] _adultSectionPriority =
    [
        new("contraindications", "Contraindications (LOINC 34070-3)"),
        new("boxed_warning", "Boxed Warning (LOINC 34066-1)"),
        new("drug_and_or_laboratory_test_interactions", "Drug/Laboratory Test Interactions (LOINC 34075-2)"),
        new("laboratory_tests", "Laboratory Tests (LOINC 34075-2)"),
        new("drug_interactions", "Drug Interactions (LOINC 34073-7)"),
        new("warnings_and_cautions", "Warnings and Precautions (LOINC 43685-7)"),
        new("warnings", "Warnings (LOINC 43685-7)"),
        new("pediatric_use", "Pediatric Use (LOINC 34081-0)"),
        new("adverse_reactions", "Adverse Reactions (LOINC 34084-4)"),
    ];

    private static readonly LabelSectionSpec[] _pediatricSectionPriority =
    [
        new("pediatric_use", "Pediatric Use (LOINC 34081-0)"),
        new("contraindications", "Contraindications (LOINC 34070-3)"),
        new("boxed_warning", "Boxed Warning (LOINC 34066-1)"),
        new("drug_and_or_laboratory_test_interactions", "Drug/Laboratory Test Interactions (LOINC 34075-2)"),
        new("laboratory_tests", "Laboratory Tests (LOINC 34075-2)"),
        new("drug_interactions", "Drug Interactions (LOINC 34073-7)"),
        new("warnings_and_cautions", "Warnings and Precautions (LOINC 43685-7)"),
        new("warnings", "Warnings (LOINC 43685-7)"),
        new("adverse_reactions", "Adverse Reactions (LOINC 34084-4)"),
    ];

    private readonly GroundingHttpExecutor _httpExecutor;
    private readonly IOutboundPhiQueryFirewall _firewall;
    private readonly TimeProvider _timeProvider;
    private readonly GroundingConnectorOptions _options;

    /// <summary>
    /// Initializes a new instance of the <see cref="OpenFdaAndRxNavClient"/> class.
    /// </summary>
    /// <param name="httpClient">Configured read-only <see cref="HttpClient"/>.</param>
    /// <param name="firewall">Outbound PHI query firewall.</param>
    /// <param name="timeProvider">Deterministic clock source.</param>
    /// <param name="options">Optional connector configuration.</param>
    public OpenFdaAndRxNavClient(
        HttpClient httpClient,
        IOutboundPhiQueryFirewall firewall,
        TimeProvider timeProvider,
        GroundingConnectorOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(firewall);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _options = options ?? new GroundingConnectorOptions();
        _firewall = firewall;
        _timeProvider = timeProvider;
        _httpExecutor = new GroundingHttpExecutor(httpClient, timeProvider, _options);
    }

    /// <inheritdoc />
    public string ProviderName => OpenFdaProviderId;

    /// <inheritdoc />
    public EvidenceTier Tier => EvidenceTier.RegulatoryLabel;

    /// <summary>
    /// Queries OpenFDA (<c>drug/label.json</c>) for DailyMed/SPL structured drug labeling sections.
    /// </summary>
    /// <param name="query">De-identified biomedical evidence query.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Provenance-hashed regulatory label <see cref="EvidenceChunk"/> excerpts.</returns>
    public async Task<IReadOnlyList<EvidenceChunk>> SearchDrugLabelsAsync(
        BiomedicalEvidenceQuery query,
        CancellationToken ct)
    {
        BiomedicalEvidenceQuery safeQuery = _firewall.EnforceAndNormalize(query);
        string searchExpression = BuildOpenFdaLabelSearchExpression(safeQuery);
        Uri requestUri = BuildOpenFdaUri("drug/label.json", $"search={Uri.EscapeDataString(searchExpression)}&limit=3");

        byte[]? payload = await TryGetOpenFdaBytesAsync(requestUri, ct).ConfigureAwait(false);
        if (payload is null || payload.Length == 0)
        {
            return [];
        }

        DateTimeOffset fetchedAtUtc = _timeProvider.GetUtcNow();
        return ParseDrugLabelChunks(payload, safeQuery.IsPediatricContext, safeQuery.MaxChunks, fetchedAtUtc);
    }

    /// <summary>
    /// Queries NLM RxNav (<c>rxclass/class/byRxcui.json</c>) for pharmacologic classes, mechanisms, and contraindicated conditions.
    /// </summary>
    /// <param name="rxCui">Target <see cref="RxCui"/>.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Provenance-hashed <see cref="EvidenceChunk"/> records from RxNav.</returns>
    public async Task<IReadOnlyList<EvidenceChunk>> SearchRxNavClassesAndInteractionsAsync(
        RxCui rxCui,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(rxCui);

        var classUri = new Uri(_options.RxNavBaseUri, $"rxclass/class/byRxcui.json?rxcui={Uri.EscapeDataString(rxCui.Value)}");
        byte[]? payload;
        try
        {
            payload = await _httpExecutor
                .GetBytesWithRetryAsync(classUri, "application/json", ct)
                .ConfigureAwait(false);
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            return [];
        }

        if (payload.Length == 0)
        {
            return [];
        }

        DateTimeOffset fetchedAtUtc = _timeProvider.GetUtcNow();
        return ParseRxNavClassChunks(payload, rxCui, fetchedAtUtc);
    }

    /// <summary>
    /// Queries OpenFDA FAERS (<c>drug/event.json</c>) spontaneous adverse-event counts, enforcing <c>SpontaneousReportingSignalOnly = true</c>.
    /// </summary>
    /// <param name="query">De-identified biomedical evidence query.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Caveated FAERS <see cref="EvidenceChunk"/> records.</returns>
    public async Task<IReadOnlyList<EvidenceChunk>> SearchFaersAdverseEventSignalsAsync(
        BiomedicalEvidenceQuery query,
        CancellationToken ct)
    {
        BiomedicalEvidenceQuery safeQuery = _firewall.EnforceAndNormalize(query);
        string searchExpression = BuildOpenFdaEventSearchExpression(safeQuery);
        Uri requestUri = BuildOpenFdaUri(
            "drug/event.json",
            $"search={Uri.EscapeDataString(searchExpression)}&count=patient.reaction.reactionmeddrapt.exact&limit=8");

        byte[]? payload = await TryGetOpenFdaBytesAsync(requestUri, ct).ConfigureAwait(false);
        if (payload is null || payload.Length == 0)
        {
            return [];
        }

        DateTimeOffset fetchedAtUtc = _timeProvider.GetUtcNow();
        string externalId = safeQuery.RxCuis.Count > 0
            ? $"FAERS:RxCUI:{safeQuery.RxCuis[0].Value}"
            : $"FAERS:{ExtractPrimarySubstanceToken(safeQuery.CanonicalEnglishQuery).ToUpperInvariant()}";

        return ParseFaersEventSummary(payload, externalId, safeQuery.CanonicalEnglishQuery, fetchedAtUtc);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<EvidenceChunk>> SearchAsync(
        BiomedicalEvidenceQuery query,
        CancellationToken ct)
    {
        BiomedicalEvidenceQuery safeQuery = _firewall.EnforceAndNormalize(query);
        var chunks = new List<EvidenceChunk>();
        Exception? firstFailure = null;

        try
        {
            IReadOnlyList<EvidenceChunk> labelChunks = await SearchDrugLabelsAsync(safeQuery, ct).ConfigureAwait(false);
            chunks.AddRange(labelChunks);
        }
        catch (Exception ex) when (ex is HttpRequestException or TimeoutException or JsonException)
        {
            firstFailure = ex;
        }

        foreach (RxCui rxCui in safeQuery.RxCuis)
        {
            if (chunks.Count >= safeQuery.MaxChunks)
            {
                break;
            }

            try
            {
                IReadOnlyList<EvidenceChunk> rxNavChunks = await SearchRxNavClassesAndInteractionsAsync(rxCui, ct)
                    .ConfigureAwait(false);
                chunks.AddRange(rxNavChunks);
            }
            catch (Exception ex) when (ex is HttpRequestException or TimeoutException or JsonException)
            {
                firstFailure ??= ex;
            }
        }

        if (_options.IncludeOpenFdaFaersSignals && chunks.Count < safeQuery.MaxChunks)
        {
            try
            {
                IReadOnlyList<EvidenceChunk> faersChunks = await SearchFaersAdverseEventSignalsAsync(safeQuery, ct)
                    .ConfigureAwait(false);
                chunks.AddRange(faersChunks);
            }
            catch (Exception ex) when (ex is HttpRequestException or TimeoutException or JsonException)
            {
                firstFailure ??= ex;
            }
        }

        if (chunks.Count == 0 && firstFailure is not null)
        {
            throw new HttpRequestException("OpenFDA and RxNav pharmacology queries failed due to upstream error.", firstFailure);
        }

        return chunks.Count <= safeQuery.MaxChunks
            ? chunks
            : chunks.Take(safeQuery.MaxChunks).ToArray();
    }

    private async Task<byte[]?> TryGetOpenFdaBytesAsync(Uri requestUri, CancellationToken ct)
    {
        try
        {
            return await _httpExecutor
                .GetBytesWithRetryAsync(requestUri, "application/json", ct)
                .ConfigureAwait(false);
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    private static List<EvidenceChunk> ParseDrugLabelChunks(
        byte[] payload,
        bool isPediatricContext,
        int maxChunks,
        DateTimeOffset fetchedAtUtc)
    {
        using var document = JsonDocument.Parse(payload);
        if (!document.RootElement.TryGetProperty("results", out JsonElement resultsArray)
            || resultsArray.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        LabelSectionSpec[] sectionOrder = isPediatricContext ? _pediatricSectionPriority : _adultSectionPriority;
        var chunks = new List<EvidenceChunk>();

        foreach (JsonElement label in resultsArray.EnumerateArray())
        {
            if (chunks.Count >= maxChunks || label.ValueKind != JsonValueKind.Object)
            {
                break;
            }

            (string provider, string externalId, string title) = ExtractLabelIdentity(label);
            int? effectiveYear = ParseEffectiveTimeYear(ReadStringProperty(label, "effective_time"));

            foreach (LabelSectionSpec section in sectionOrder)
            {
                string? sectionBody = JoinJsonStringArray(label, section.FieldName);
                if (string.IsNullOrWhiteSpace(sectionBody))
                {
                    continue;
                }

                foreach (string excerpt in EvidenceProvenanceHasher.SplitIntoVerbatimExcerpts(sectionBody))
                {
                    if (chunks.Count >= maxChunks)
                    {
                        return chunks;
                    }

                    string sha256Hex = EvidenceProvenanceHasher.ComputeSha256Hex(excerpt);
                    chunks.Add(new EvidenceChunk(
                        ChunkId: EvidenceProvenanceHasher.CreateDeterministicChunkId(provider, externalId, section.Heading, sha256Hex),
                        SourceId: EvidenceProvenanceHasher.CreateDeterministicSourceId(provider, externalId),
                        Tier: EvidenceTier.RegulatoryLabel,
                        Provider: provider,
                        CanonicalExternalId: externalId,
                        Title: title,
                        PublicationYear: effectiveYear,
                        SectionHeading: section.Heading,
                        VerbatimExcerpt: excerpt,
                        ChunkSha256Hex: sha256Hex,
                        FetchedAtUtc: fetchedAtUtc,
                        SpontaneousReportingSignalOnly: false));
                }
            }
        }

        return chunks;
    }

    private static (string Provider, string ExternalId, string Title) ExtractLabelIdentity(JsonElement label)
    {
        string? setId = ReadStringProperty(label, "set_id");
        string? genericName = null;
        string? brandName = null;
        string? rxCui = null;

        if (label.TryGetProperty("openfda", out JsonElement openFda) && openFda.ValueKind == JsonValueKind.Object)
        {
            setId ??= ReadFirstArrayString(openFda, "spl_set_id");
            genericName = ReadFirstArrayString(openFda, "generic_name") ?? ReadFirstArrayString(openFda, "substance_name");
            brandName = ReadFirstArrayString(openFda, "brand_name");
            rxCui = ReadFirstArrayString(openFda, "rxcui");
        }

        string provider = string.IsNullOrWhiteSpace(setId) ? OpenFdaProviderId : DailyMedProviderId;
        string externalId;
        if (!string.IsNullOrWhiteSpace(setId))
        {
            externalId = $"SPL:{setId.Trim()}";
        }
        else if (!string.IsNullOrWhiteSpace(rxCui))
        {
            externalId = $"RxCUI:{rxCui.Trim()}";
        }
        else
        {
            externalId = "SPL:UNKNOWN";
        }

        string rawTitle = !string.IsNullOrWhiteSpace(genericName) && !string.IsNullOrWhiteSpace(brandName)
            ? $"{genericName} ({brandName}) Structured Product Label"
            : $"{genericName ?? brandName ?? "FDA Drug"} Structured Product Label";

        return (provider, externalId, EvidenceProvenanceHasher.NormalizeVerbatimText(rawTitle));
    }

    private static EvidenceChunk[] ParseRxNavClassChunks(
        byte[] payload,
        RxCui rxCui,
        DateTimeOffset fetchedAtUtc)
    {
        using var document = JsonDocument.Parse(payload);
        if (!document.RootElement.TryGetProperty("rxclassDrugInfoList", out JsonElement listWrapper)
            || !listWrapper.TryGetProperty("rxclassDrugInfo", out JsonElement infoArray)
            || infoArray.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        (string? drugName, HashSet<string> classes, HashSet<string> contraindicatedConditions) =
            CollectRxNavClassItems(infoArray);
        if (classes.Count == 0 && contraindicatedConditions.Count == 0)
        {
            return [];
        }

        string displayLabel = drugName ?? $"RxCUI {rxCui.Value}";
        var builder = new StringBuilder();
        builder.Append(CultureInfo.InvariantCulture, $"RxNav classification for {displayLabel} (RxCUI {rxCui.Value}). ");
        if (classes.Count > 0)
        {
            builder.Append("Pharmacologic classes / mechanisms: ");
            builder.Append(string.Join("; ", classes.OrderBy(static item => item, StringComparer.Ordinal).Take(8)));
            builder.Append(". ");
        }

        if (contraindicatedConditions.Count > 0)
        {
            builder.Append("Disease/interaction precautions (MED-RT): ");
            builder.Append(string.Join("; ", contraindicatedConditions.OrderBy(static item => item, StringComparer.Ordinal).Take(10)));
            builder.Append('.');
        }

        string excerpt = EvidenceProvenanceHasher.NormalizeVerbatimText(builder.ToString());
        string sha256Hex = EvidenceProvenanceHasher.ComputeSha256Hex(excerpt);
        string externalId = $"RxCUI:{rxCui.Value}";
        const string heading = "NLM RxNav Pharmacologic Class & Precaution Summary";

        return
        [
            new EvidenceChunk(
                ChunkId: EvidenceProvenanceHasher.CreateDeterministicChunkId(RxNavProviderId, externalId, heading, sha256Hex),
                SourceId: EvidenceProvenanceHasher.CreateDeterministicSourceId(RxNavProviderId, externalId),
                Tier: EvidenceTier.ClinicalReference,
                Provider: RxNavProviderId,
                CanonicalExternalId: externalId,
                Title: EvidenceProvenanceHasher.NormalizeVerbatimText($"{displayLabel} — NLM RxNav / MED-RT"),
                PublicationYear: null,
                SectionHeading: heading,
                VerbatimExcerpt: excerpt,
                ChunkSha256Hex: sha256Hex,
                FetchedAtUtc: fetchedAtUtc,
                SpontaneousReportingSignalOnly: false),
        ];
    }

    private static (string? DrugName, HashSet<string> Classes, HashSet<string> ContraindicatedConditions) CollectRxNavClassItems(
        JsonElement infoArray)
    {
        var classes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var contraindicatedConditions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? drugName = null;

        foreach (JsonElement item in infoArray.EnumerateArray())
        {
            if (drugName is null
                && item.TryGetProperty("minConcept", out JsonElement minConcept)
                && minConcept.TryGetProperty("name", out JsonElement nameEl)
                && nameEl.ValueKind == JsonValueKind.String)
            {
                drugName = nameEl.GetString();
            }

            if (!item.TryGetProperty("rxclassMinConceptItem", out JsonElement classItem)
                || classItem.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            string? className = ReadStringProperty(classItem, "className");
            string? classType = ReadStringProperty(classItem, "classType");
            string? rela = ReadStringProperty(item, "rela");

            if (string.IsNullOrWhiteSpace(className))
            {
                continue;
            }

            if (string.Equals(rela, "ci_with", StringComparison.OrdinalIgnoreCase)
                || string.Equals(classType, "DISEASE", StringComparison.OrdinalIgnoreCase))
            {
                contraindicatedConditions.Add(className.Trim());
            }
            else if (classType is "EPC" or "MOA" or "PE" or "ATC1-4")
            {
                classes.Add($"{className.Trim()} ({classType})");
            }
        }

        return (drugName, classes, contraindicatedConditions);
    }

    private static IReadOnlyList<EvidenceChunk> ParseFaersEventSummary(
        byte[] payload,
        string canonicalExternalId,
        string querySubject,
        DateTimeOffset fetchedAtUtc)
    {
        using var document = JsonDocument.Parse(payload);
        if (!document.RootElement.TryGetProperty("results", out JsonElement resultsArray)
            || resultsArray.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var reactionPairs = new List<string>();
        foreach (JsonElement item in resultsArray.EnumerateArray())
        {
            string? term = ReadStringProperty(item, "term");
            int? count = item.TryGetProperty("count", out JsonElement countEl) && countEl.TryGetInt32(out int parsedCount)
                ? parsedCount
                : null;

            if (!string.IsNullOrWhiteSpace(term) && count.HasValue && count.Value > 0)
            {
                reactionPairs.Add(string.Create(CultureInfo.InvariantCulture, $"{term.Trim()} (n={count.Value})"));
            }

            if (reactionPairs.Count >= 8)
            {
                break;
            }
        }

        if (reactionPairs.Count == 0)
        {
            return [];
        }

        string excerpt = EvidenceProvenanceHasher.NormalizeVerbatimText(
            $"OpenFDA FAERS spontaneous post-marketing adverse-event signal counts for {querySubject} (spontaneous reporting signal only; unadjusted report counts do not establish incidence rates or causal attribution): {string.Join(", ", reactionPairs)}.");
        string sha256Hex = EvidenceProvenanceHasher.ComputeSha256Hex(excerpt);
        const string heading = "OpenFDA FAERS Spontaneous Adverse Event Signal Summary";

        return
        [
            new EvidenceChunk(
                ChunkId: EvidenceProvenanceHasher.CreateDeterministicChunkId(OpenFdaProviderId, canonicalExternalId, heading, sha256Hex),
                SourceId: EvidenceProvenanceHasher.CreateDeterministicSourceId(OpenFdaProviderId, canonicalExternalId),
                Tier: EvidenceTier.RegulatoryLabel,
                Provider: OpenFdaProviderId,
                CanonicalExternalId: canonicalExternalId,
                Title: $"OpenFDA FAERS Post-Marketing Reports — {querySubject}",
                PublicationYear: null,
                SectionHeading: heading,
                VerbatimExcerpt: excerpt,
                ChunkSha256Hex: sha256Hex,
                FetchedAtUtc: fetchedAtUtc,
                SpontaneousReportingSignalOnly: true),
        ];
    }

    private static string BuildOpenFdaLabelSearchExpression(BiomedicalEvidenceQuery query)
    {
        if (query.RxCuis.Count > 0)
        {
            return string.Join("+OR+", query.RxCuis.Select(static cui => $"openfda.rxcui:\"{cui.Value}\""));
        }

        string token = ExtractPrimarySubstanceToken(query.CanonicalEnglishQuery);
        return $"openfda.generic_name:\"{token}\"+openfda.substance_name:\"{token}\"+openfda.brand_name:\"{token}\"";
    }

    private static string BuildOpenFdaEventSearchExpression(BiomedicalEvidenceQuery query)
    {
        if (query.RxCuis.Count > 0)
        {
            return string.Join("+OR+", query.RxCuis.Select(static cui => $"patient.drug.openfda.rxcui:\"{cui.Value}\""));
        }

        string token = ExtractPrimarySubstanceToken(query.CanonicalEnglishQuery);
        return $"patient.drug.openfda.generic_name:\"{token}\"+patient.drug.medicinalproduct:\"{token}\"";
    }

    private static string ExtractPrimarySubstanceToken(string queryText)
    {
        var stopWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "DRUG",
            "LABEL",
            "INTERACTION",
            "INTERACTIONS",
            "CONTRAINDICATION",
            "CONTRAINDICATIONS",
            "ADVERSE",
            "REACTION",
            "REACTIONS",
            "PEDIATRIC",
            "DOSE",
            "DOSING",
            "SAFETY",
            "SUPPLEMENT",
            "WASHOUT",
            "ASSAY",
            "INTERFERENCE",
            "AND",
            "WITH",
            "FOR",
        };

        return SubstanceWordRegex()
            .Matches(queryText)
            .Select(static match => match.Value)
            .FirstOrDefault(token => !stopWords.Contains(token))
            ?? queryText.Trim();
    }

    private Uri BuildOpenFdaUri(string relativePath, string queryString)
    {
        string fullQuery = string.IsNullOrWhiteSpace(_options.OpenFdaApiKey)
            ? queryString
            : $"api_key={Uri.EscapeDataString(_options.OpenFdaApiKey)}&{queryString}";
        return new Uri(_options.OpenFdaBaseUri, $"{relativePath}?{fullQuery}");
    }

    private static int? ParseEffectiveTimeYear(string? effectiveTime)
    {
        if (string.IsNullOrWhiteSpace(effectiveTime) || effectiveTime.Length < 4)
        {
            return null;
        }

        return int.TryParse(effectiveTime.AsSpan(0, 4), NumberStyles.None, CultureInfo.InvariantCulture, out int year)
            && year is >= 1950 and <= 2100
            ? year
            : null;
    }

    private static string? ReadStringProperty(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out JsonElement prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;

    private static string? ReadFirstArrayString(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out JsonElement array) || array.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        return array
            .EnumerateArray()
            .Where(static item => item.ValueKind == JsonValueKind.String)
            .Select(static item => item.GetString())
            .FirstOrDefault(static val => !string.IsNullOrWhiteSpace(val))
            ?.Trim();
    }

    private static string? JoinJsonStringArray(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out JsonElement prop))
        {
            return null;
        }

        if (prop.ValueKind == JsonValueKind.String)
        {
            return prop.GetString();
        }

        if (prop.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var builder = new StringBuilder();
        foreach (JsonElement item in prop.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(item.GetString()))
            {
                if (builder.Length > 0)
                {
                    builder.Append(' ');
                }

                builder.Append(item.GetString()!.Trim());
            }
        }

        return builder.Length == 0 ? null : builder.ToString();
    }

    [GeneratedRegex(@"[A-Za-z][A-Za-z0-9-]{2,}", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex SubstanceWordRegex();

    private sealed record LabelSectionSpec(string FieldName, string Heading);
}
