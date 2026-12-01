using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using AiMedical.Domain.Clinical;
using AiMedical.Domain.Ports;
using AiMedical.Domain.Primitives;
using AiMedical.Grounding.Configuration;
using AiMedical.Grounding.Provenance;
using AiMedical.Grounding.Resilience;
using AiMedical.Grounding.Security;

namespace AiMedical.Grounding.Connectors;

/// <summary>
/// Read-only connector for the NLM Clinical Tables API (<c>clinicaltables.nlm.nih.gov</c>) and RxNav,
/// resolving LOINC laboratory items and RxTerms/RxNorm medications backed by a deterministic multilingual baseline catalog.
/// </summary>
public sealed class NlmClinicalTablesClient : IBiomedicalEvidenceProvider, ILoincRxNormCatalog
{
    private const string ProviderId = "NlmClinicalTables";

    private static readonly LocalAnalyteSeed[] _builtInAnalytes =
    [
        new("2160-0", "Creatinine [Mass/volume] in Serum or Plasma", SpecimenMatrix.SerumOrPlasma, "umol/L", 113.12m, ["creatinine", "serum creatinine", "kreatinin", "s_kreatinin", "креатинин"]),
        new("6768-6", "Alkaline phosphatase [Enzymatic activity/volume] in Serum or Plasma", SpecimenMatrix.SerumOrPlasma, "U/L", null, ["alkaline phosphatase", "alp", "s_alp", "alkalicka fosfataza", "s_alkalicka fosfataza", "щелочная фосфатаза", "щф"]),
        new("1742-6", "Alanine aminotransferase [Enzymatic activity/volume] in Serum or Plasma", SpecimenMatrix.SerumOrPlasma, "U/L", null, ["alanine aminotransferase", "alt", "s_alt", "sgpt", "алт", "аланинаминотрансфераза"]),
        new("1920-8", "Aspartate aminotransferase [Enzymatic activity/volume] in Serum or Plasma", SpecimenMatrix.SerumOrPlasma, "U/L", null, ["aspartate aminotransferase", "ast", "s_ast", "sgot", "аст", "аспартатаминотрансфераза"]),
        new("2324-2", "Gamma glutamyl transferase [Enzymatic activity/volume] in Serum or Plasma", SpecimenMatrix.SerumOrPlasma, "U/L", null, ["gamma glutamyl transferase", "ggt", "s_ggt", "gama-gt", "ггт", "ггтп"]),
        new("1975-2", "Bilirubin.total [Mass/volume] in Serum or Plasma", SpecimenMatrix.SerumOrPlasma, "umol/L", 584.66m, ["bilirubin", "total bilirubin", "s_bilirubin", "celkovy bilirubin", "общий билирубин", "билирубин"]),
        new("1558-6", "Fasting glucose [Mass/volume] in Serum or Plasma", SpecimenMatrix.SerumOrPlasma, "mmol/L", 180.16m, ["fasting glucose", "fasting plasma glucose", "s_glukoza", "glukoza nalacno", "глюкоза венозной плазмы", "глюкоза натощак"]),
        new("2345-7", "Glucose [Mass/volume] in Serum or Plasma", SpecimenMatrix.SerumOrPlasma, "mmol/L", 180.16m, ["glucose", "serum glucose", "glukoza", "глюкоза"]),
        new("4548-4", "Hemoglobin A1c/Hemoglobin.total in Blood", SpecimenMatrix.WholeBlood, "%", null, ["hba1c", "hemoglobin a1c", "glykovany hemoglobin", "гликированный гемоглобин"]),
        new("3016-3", "Thyrotropin [Units/volume] in Serum or Plasma", SpecimenMatrix.SerumOrPlasma, "m[IU]/L", null, ["thyrotropin", "tsh", "s_tsh", "ттг", "тиреотропный гормон"]),
        new("3024-7", "Thyroxine (T4) free [Mass/volume] in Serum or Plasma", SpecimenMatrix.SerumOrPlasma, "pmol/L", 776.87m, ["free thyroxine", "ft4", "free t4", "s_ft4", "свободный т4", "ст4"]),
        new("2276-4", "Ferritin [Mass/volume] in Serum or Plasma", SpecimenMatrix.SerumOrPlasma, "ug/L", null, ["ferritin", "s_feritin", "feritin", "ферритин"]),
        new("718-7", "Hemoglobin [Mass/volume] in Blood", SpecimenMatrix.WholeBlood, "g/L", null, ["hemoglobin", "ko_hb", "hb", "гемоглобин"]),
        new("6690-2", "Leukocytes [#/volume] in Blood by Automated count", SpecimenMatrix.WholeBlood, "10*9/L", null, ["leukocytes", "wbc", "white blood cell count", "ko_leu", "leukocyty", "лейкоциты"]),
        new("777-3", "Platelets [#/volume] in Blood by Automated count", SpecimenMatrix.WholeBlood, "10*9/L", null, ["platelets", "platelet count", "plt", "ko_plt", "trombocyty", "тромбоциты"]),
        new("2823-3", "Potassium [Moles/volume] in Serum or Plasma", SpecimenMatrix.SerumOrPlasma, "mmol/L", 39.10m, ["potassium", "s_k", "draslik", "калий"]),
        new("2951-2", "Sodium [Moles/volume] in Serum or Plasma", SpecimenMatrix.SerumOrPlasma, "mmol/L", 22.99m, ["sodium", "s_na", "sodik", "натрий"]),
        new("1988-5", "C reactive protein [Mass/volume] in Serum or Plasma", SpecimenMatrix.SerumOrPlasma, "mg/L", null, ["c-reactive protein", "crp", "s_crp", "срб", "с-реактивный белок"]),
        new("13457-7", "Cholesterol in LDL [Mass/volume] in Serum or Plasma by calculation", SpecimenMatrix.SerumOrPlasma, "mmol/L", 386.65m, ["ldl cholesterol", "ldl-c", "s_ldl", "лпнп"]),
        new("1989-3", "Calcidiol (25-hydroxy-Vitamin D3) [Mass/volume] in Serum or Plasma", SpecimenMatrix.SerumOrPlasma, "nmol/L", 400.64m, ["25-hydroxyvitamin d", "vitamin d", "25-oh vitamin d", "витамин д", "25-oh витамин d"]),
    ];

    private static readonly LocalMedicationSeed[] _builtInMedications =
    [
        new("1592", "FD72213V3O", "Biotin", MedicationItemCategory.Supplement, 72m, ["biotin_immunoassay"], ["biotin", "vitamin b7", "vitamin h", "биотин"]),
        new("2904", "MU72812GK0", "Creatine", MedicationItemCategory.Supplement, 168m, ["serum_creatinine_elevation"], ["creatine", "creatine monohydrate", "kreatin", "креатин", "креатин моногидрат"]),
        new("5640", "WK2XYI10QM", "Ibuprofen", MedicationItemCategory.OtcMedication, 24m, ["nsaid_pain_masking", "renal_perfusion"], ["ibuprofen", "ibalgin", "nurofen", "ибупрофен", "нурофен"]),
        new("7258", "57Y76R9ATQ", "Naproxen", MedicationItemCategory.OtcMedication, 48m, ["nsaid_pain_masking", "renal_perfusion"], ["naproxen", "nalgesin", "напроксен"]),
        new("2551", "5E8K9I0O4U", "Ciprofloxacin", MedicationItemCategory.PrescriptionMedication, 336m, ["fluoroquinolone_tendon_rupture"], ["ciprofloxacin", "ciptinol", "ципрофлоксацин"]),
        new("82122", "6GNT3Y5LMF", "Levofloxacin", MedicationItemCategory.PrescriptionMedication, 336m, ["fluoroquinolone_tendon_rupture"], ["levofloxacin", "tavanic", "левофлоксацин"]),
        new("6809", "9100L32L2N", "Metformin", MedicationItemCategory.PrescriptionMedication, 48m, ["vitamin_b12_depletion", "lactic_acidosis_caution"], ["metformin", "siofor", "glucophage", "метформин", "глюкофаж"]),
        new("10582", "Q51BO43MG4", "Levothyroxine", MedicationItemCategory.PrescriptionMedication, 168m, ["thyroid_hormone_assay_timing"], ["levothyroxine", "euthyrox", "letrox", "левотироксин", "эутирокс"]),
        new("2418", "1C6V77QF41", "Cholecalciferol", MedicationItemCategory.Supplement, 240m, [], ["cholecalciferol", "vitamin d3", "vigantol", "холекальциферол", "вигантол"]),
        new("11065", "724L30Y2QR", "Ursodeoxycholic Acid", MedicationItemCategory.PrescriptionMedication, 48m, [], ["ursodeoxycholic acid", "ursodiol", "ursosan", "урсодезоксихолевая кислота", "урсосан"]),
    ];

    private readonly GroundingHttpExecutor _httpExecutor;
    private readonly IOutboundPhiQueryFirewall _firewall;
    private readonly TimeProvider _timeProvider;
    private readonly GroundingConnectorOptions _options;

    /// <summary>
    /// Initializes a new instance of the <see cref="NlmClinicalTablesClient"/> class.
    /// </summary>
    /// <param name="httpClient">Configured read-only <see cref="HttpClient"/>.</param>
    /// <param name="firewall">Outbound PHI query firewall.</param>
    /// <param name="timeProvider">Deterministic clock source.</param>
    /// <param name="options">Optional connector configuration.</param>
    public NlmClinicalTablesClient(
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
    public string ProviderName => ProviderId;

    /// <inheritdoc />
    public EvidenceTier Tier => EvidenceTier.ClinicalReference;

    /// <summary>
    /// Searches the NLM Clinical Tables LOINC Items v3 endpoint using a PHI-validated canonical English term.
    /// </summary>
    /// <param name="canonicalSearchTerm">PHI-free canonical English analyte or LOINC query.</param>
    /// <param name="maxResults">Maximum LOINC items to return (<c>1..50</c>).</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Ordered list of <see cref="NlmLoincResolution"/> matches.</returns>
    public async Task<IReadOnlyList<NlmLoincResolution>> SearchLoincItemsAsync(
        string canonicalSearchTerm,
        int maxResults,
        CancellationToken ct)
    {
        string safeTerm = _firewall.EnforceAndNormalizeString(canonicalSearchTerm);
        int boundedCount = Math.Clamp(maxResults, 1, 50);
        string relative = string.Create(
            CultureInfo.InvariantCulture,
            $"api/loinc_items/v3/search?terms={Uri.EscapeDataString(safeTerm)}&df=LOINC_NUM,LONG_COMMON_NAME,COMPONENT,SYSTEM,PROPERTY,EXAMPLE_UCUM_UNITS&count={boundedCount}");
        var requestUri = new Uri(_options.ClinicalTablesBaseUri, relative);

        byte[] payload = await _httpExecutor
            .GetBytesWithRetryAsync(requestUri, "application/json", ct)
            .ConfigureAwait(false);

        return ParseLoincTablesResponse(payload);
    }

    /// <summary>
    /// Searches the NLM Clinical Tables RxTerms v3 endpoint (with NLM RxNav fallback) using a PHI-validated canonical medication or supplement name.
    /// </summary>
    /// <param name="canonicalDrugTerm">PHI-free canonical English drug or supplement query.</param>
    /// <param name="maxResults">Maximum RxTerms matches to return (<c>1..50</c>).</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Ordered list of <see cref="NlmRxTermResolution"/> matches.</returns>
    public async Task<IReadOnlyList<NlmRxTermResolution>> SearchRxTermsAsync(
        string canonicalDrugTerm,
        int maxResults,
        CancellationToken ct)
    {
        string safeTerm = _firewall.EnforceAndNormalizeString(canonicalDrugTerm);
        int boundedCount = Math.Clamp(maxResults, 1, 50);
        string relative = string.Create(
            CultureInfo.InvariantCulture,
            $"api/rxterms/v3/search?terms={Uri.EscapeDataString(safeTerm)}&ef=RXCUIS,SXDG_RXCUI,STRENGTHS_AND_FORMS&df=DISPLAY_NAME,RXN_DOSE_FORM&count={boundedCount}");
        var requestUri = new Uri(_options.ClinicalTablesBaseUri, relative);

        byte[] payload = await _httpExecutor
            .GetBytesWithRetryAsync(requestUri, "application/json", ct)
            .ConfigureAwait(false);

        List<NlmRxTermResolution> rxTerms = ParseRxTermsResponse(payload);
        if (rxTerms.Count > 0)
        {
            return rxTerms;
        }

        return await LookupRxNavFallbackAsync(safeTerm, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<AnalyteCatalogMatch?> LookupAnalyteAsync(
        string rawAnalyteLabel,
        SpecimenMatrix? specimenMatrixHint,
        string? languageTagHint,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(rawAnalyteLabel))
        {
            return null;
        }

        AnalyteCatalogMatch? localMatch = FindLocalAnalyteMatch(rawAnalyteLabel, specimenMatrixHint, languageTagHint);
        if (localMatch is not null)
        {
            return localMatch;
        }

        PhiFirewallValidationResult check = _firewall.ValidateRawSearchString(rawAnalyteLabel);
        if (!check.IsAllowed || check.NormalizedCanonicalQuery is null)
        {
            return null;
        }

        try
        {
            IReadOnlyList<NlmLoincResolution> remoteMatches = await SearchLoincItemsAsync(
                check.NormalizedCanonicalQuery,
                maxResults: 5,
                ct).ConfigureAwait(false);
            if (remoteMatches.Count == 0)
            {
                return null;
            }

            NlmLoincResolution best = remoteMatches[0];
            return new AnalyteCatalogMatch(
                LoincCode: best.LoincCode,
                CanonicalNameEn: best.LongCommonName,
                SpecimenMatrix: specimenMatrixHint ?? MapSpecimenSystem(best.SystemSpecimen),
                CanonicalUcumUnit: best.ExampleUcumUnit ?? UcumUnit.Parse("1"),
                MolecularWeightGramsPerMole: null,
                MatchedSynonym: check.NormalizedCanonicalQuery,
                MatchedLanguageTag: "en",
                MappingStatus: LoincMappingStatus.Provisional);
        }
        catch (HttpRequestException)
        {
            return null;
        }
        catch (TimeoutException)
        {
            return null;
        }
    }

    /// <inheritdoc />
    public async Task<AnalyteCatalogMatch?> GetAnalyteByLoincAsync(LoincCode loincCode, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(loincCode);

        LocalAnalyteSeed? localSeed = Array.Find(
            _builtInAnalytes,
            seed => string.Equals(seed.Loinc, loincCode.Value, StringComparison.Ordinal));
        if (localSeed is not null)
        {
            return ToAnalyteCatalogMatch(localSeed, localSeed.CanonicalNameEn, "en");
        }

        try
        {
            IReadOnlyList<NlmLoincResolution> matches = await SearchLoincItemsAsync(loincCode.Value, maxResults: 5, ct)
                .ConfigureAwait(false);
            NlmLoincResolution? exact = matches.FirstOrDefault(item => item.LoincCode == loincCode);
            if (exact is null)
            {
                return null;
            }

            return new AnalyteCatalogMatch(
                LoincCode: exact.LoincCode,
                CanonicalNameEn: exact.LongCommonName,
                SpecimenMatrix: MapSpecimenSystem(exact.SystemSpecimen),
                CanonicalUcumUnit: exact.ExampleUcumUnit ?? UcumUnit.Parse("1"),
                MolecularWeightGramsPerMole: null,
                MatchedSynonym: exact.LoincCode.Value,
                MatchedLanguageTag: "en",
                MappingStatus: LoincMappingStatus.Canonical);
        }
        catch (HttpRequestException)
        {
            return null;
        }
        catch (TimeoutException)
        {
            return null;
        }
    }

    /// <inheritdoc />
    public async Task<MedicationCatalogMatch?> LookupMedicationAsync(
        string rawMedicationOrSupplementName,
        string? languageTagHint,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(rawMedicationOrSupplementName))
        {
            return null;
        }

        MedicationCatalogMatch? localMatch = FindLocalMedicationMatch(rawMedicationOrSupplementName, languageTagHint);
        if (localMatch is not null)
        {
            return localMatch;
        }

        PhiFirewallValidationResult check = _firewall.ValidateRawSearchString(rawMedicationOrSupplementName);
        if (!check.IsAllowed || check.NormalizedCanonicalQuery is null)
        {
            return null;
        }

        try
        {
            IReadOnlyList<NlmRxTermResolution> remoteMatches = await SearchRxTermsAsync(
                check.NormalizedCanonicalQuery,
                maxResults: 5,
                ct).ConfigureAwait(false);
            if (remoteMatches.Count == 0)
            {
                return null;
            }

            NlmRxTermResolution best = remoteMatches[0];
            return new MedicationCatalogMatch(
                RxCui: best.RxCui,
                UniiOrAtcCode: null,
                CanonicalNameEn: best.DisplayName,
                DefaultCategory: MedicationItemCategory.PrescriptionMedication,
                DefaultWashoutWindowHours: 24m,
                LabInterferenceTags: [],
                MatchedSynonym: check.NormalizedCanonicalQuery,
                MatchedLanguageTag: "en");
        }
        catch (HttpRequestException)
        {
            return null;
        }
        catch (TimeoutException)
        {
            return null;
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<EvidenceChunk>> SearchAsync(
        BiomedicalEvidenceQuery query,
        CancellationToken ct)
    {
        BiomedicalEvidenceQuery safeQuery = _firewall.EnforceAndNormalize(query);
        DateTimeOffset fetchedAtUtc = _timeProvider.GetUtcNow();
        var chunks = new List<EvidenceChunk>();

        foreach (LoincCode loinc in safeQuery.LoincCodes)
        {
            if (chunks.Count >= safeQuery.MaxChunks)
            {
                break;
            }

            IReadOnlyList<NlmLoincResolution> loincItems = await SearchLoincItemsAsync(loinc.Value, maxResults: 3, ct)
                .ConfigureAwait(false);
            foreach (NlmLoincResolution item in loincItems)
            {
                chunks.Add(BuildLoincReferenceChunk(item, fetchedAtUtc));
                if (chunks.Count >= safeQuery.MaxChunks)
                {
                    break;
                }
            }
        }

        if (chunks.Count < safeQuery.MaxChunks && safeQuery.LoincCodes.Count == 0 && safeQuery.RxCuis.Count == 0)
        {
            IReadOnlyList<NlmLoincResolution> textLoinc = await SearchLoincItemsAsync(
                safeQuery.CanonicalEnglishQuery,
                maxResults: Math.Min(3, safeQuery.MaxChunks),
                ct).ConfigureAwait(false);
            foreach (NlmLoincResolution item in textLoinc)
            {
                chunks.Add(BuildLoincReferenceChunk(item, fetchedAtUtc));
            }
        }

        if (chunks.Count < safeQuery.MaxChunks && (safeQuery.RxCuis.Count > 0 || chunks.Count == 0))
        {
            IReadOnlyList<NlmRxTermResolution> rxTerms = await SearchRxTermsAsync(
                safeQuery.CanonicalEnglishQuery,
                maxResults: Math.Min(3, safeQuery.MaxChunks - chunks.Count),
                ct).ConfigureAwait(false);
            foreach (NlmRxTermResolution rxItem in rxTerms)
            {
                chunks.Add(BuildRxTermReferenceChunk(rxItem, fetchedAtUtc));
                if (chunks.Count >= safeQuery.MaxChunks)
                {
                    break;
                }
            }
        }

        return chunks;
    }

    private async Task<IReadOnlyList<NlmRxTermResolution>> LookupRxNavFallbackAsync(
        string canonicalTerm,
        CancellationToken ct)
    {
        string relative = $"rxcui.json?name={Uri.EscapeDataString(canonicalTerm)}&search=2";
        var requestUri = new Uri(_options.RxNavBaseUri, relative);

        try
        {
            byte[] payload = await _httpExecutor
                .GetBytesWithRetryAsync(requestUri, "application/json", ct)
                .ConfigureAwait(false);

            using var doc = JsonDocument.Parse(payload);
            if (!doc.RootElement.TryGetProperty("idGroup", out JsonElement idGroup))
            {
                return [];
            }

            string resolvedName = idGroup.TryGetProperty("name", out JsonElement nameProp) && nameProp.ValueKind == JsonValueKind.String
                ? nameProp.GetString() ?? canonicalTerm
                : canonicalTerm;

            if (!idGroup.TryGetProperty("rxnormId", out JsonElement idsElement) || idsElement.ValueKind != JsonValueKind.Array)
            {
                return [];
            }

            var results = new List<NlmRxTermResolution>();
            foreach (JsonElement idItem in idsElement.EnumerateArray())
            {
                if (idItem.ValueKind == JsonValueKind.String && RxCui.TryParse(idItem.GetString(), out RxCui? rxCui))
                {
                    results.Add(new NlmRxTermResolution(rxCui, resolvedName, DoseForm: null, StrengthsAndForms: []));
                }
            }

            return results;
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            return [];
        }
    }

    private static List<NlmLoincResolution> ParseLoincTablesResponse(byte[] payload)
    {
        using var document = JsonDocument.Parse(payload);
        JsonElement root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() < 4)
        {
            return [];
        }

        JsonElement displayRows = root[3];
        if (displayRows.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var results = new List<NlmLoincResolution>();
        foreach (JsonElement row in displayRows.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Array || row.GetArrayLength() < 2)
            {
                continue;
            }

            string? rawCode = GetArrayString(row, 0);
            string? longName = GetArrayString(row, 1);
            if (!LoincCode.TryParse(rawCode, out LoincCode? loincCode) || string.IsNullOrWhiteSpace(longName))
            {
                continue;
            }

            string? component = GetArrayString(row, 2);
            string? systemSpecimen = GetArrayString(row, 3);
            string? property = GetArrayString(row, 4);
            string? rawUcum = GetArrayString(row, 5);
            _ = UcumUnit.TryParse(rawUcum, out UcumUnit? ucumUnit);

            results.Add(new NlmLoincResolution(
                LoincCode: loincCode,
                LongCommonName: EvidenceProvenanceHasher.NormalizeVerbatimText(longName),
                Component: component,
                SystemSpecimen: systemSpecimen,
                Property: property,
                ExampleUcumUnit: ucumUnit));
        }

        return results;
    }

    private static List<NlmRxTermResolution> ParseRxTermsResponse(byte[] payload)
    {
        using var document = JsonDocument.Parse(payload);
        JsonElement root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() < 4)
        {
            return [];
        }

        JsonElement extraFields = root[2];
        JsonElement displayRows = root[3];
        if (displayRows.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var results = new List<NlmRxTermResolution>();
        int rowIndex = 0;

        foreach (JsonElement row in displayRows.EnumerateArray())
        {
            string? displayName = row.ValueKind == JsonValueKind.Array ? GetArrayString(row, 0) : null;
            string? doseForm = row.ValueKind == JsonValueKind.Array ? GetArrayString(row, 1) : null;
            RxCui? rxCui = ExtractRxCuiFromExtraFields(extraFields, rowIndex);

            if (rxCui is not null && !string.IsNullOrWhiteSpace(displayName))
            {
                IReadOnlyList<string> strengths = ExtractStringSubArray(extraFields, "STRENGTHS_AND_FORMS", rowIndex);
                results.Add(new NlmRxTermResolution(
                    RxCui: rxCui,
                    DisplayName: EvidenceProvenanceHasher.NormalizeVerbatimText(displayName),
                    DoseForm: doseForm,
                    StrengthsAndForms: strengths));
            }

            rowIndex++;
        }

        return results;
    }

    private static RxCui? ExtractRxCuiFromExtraFields(JsonElement extraFields, int rowIndex)
    {
        if (extraFields.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        if (extraFields.TryGetProperty("SXDG_RXCUI", out JsonElement sxdgArray)
            && sxdgArray.ValueKind == JsonValueKind.Array
            && rowIndex < sxdgArray.GetArrayLength()
            && RxCui.TryParse(sxdgArray[rowIndex].GetString(), out RxCui? sxdgCui))
        {
            return sxdgCui;
        }

        IReadOnlyList<string> nestedRxCuis = ExtractStringSubArray(extraFields, "RXCUIS", rowIndex);
        foreach (string candidate in nestedRxCuis)
        {
            if (RxCui.TryParse(candidate, out RxCui? parsed))
            {
                return parsed;
            }
        }

        return null;
    }

    private static List<string> ExtractStringSubArray(JsonElement extraFields, string fieldName, int rowIndex)
    {
        if (extraFields.ValueKind != JsonValueKind.Object
            || !extraFields.TryGetProperty(fieldName, out JsonElement outerArray)
            || outerArray.ValueKind != JsonValueKind.Array
            || rowIndex >= outerArray.GetArrayLength())
        {
            return [];
        }

        JsonElement rowElement = outerArray[rowIndex];
        if (rowElement.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var items = new List<string>();
        foreach (JsonElement item in rowElement.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(item.GetString()))
            {
                items.Add(item.GetString()!.Trim());
            }
        }

        return items;
    }

    private static string? GetArrayString(JsonElement array, int index)
    {
        if (index >= array.GetArrayLength())
        {
            return null;
        }

        JsonElement element = array[index];
        return element.ValueKind == JsonValueKind.String ? element.GetString() : null;
    }

    private static EvidenceChunk BuildLoincReferenceChunk(NlmLoincResolution item, DateTimeOffset fetchedAtUtc)
    {
        string componentPart = string.IsNullOrWhiteSpace(item.Component) ? "N/A" : item.Component;
        string systemPart = string.IsNullOrWhiteSpace(item.SystemSpecimen) ? "N/A" : item.SystemSpecimen;
        string propertyPart = string.IsNullOrWhiteSpace(item.Property) ? "N/A" : item.Property;
        string ucumPart = item.ExampleUcumUnit?.Value ?? "N/A";

        string excerpt = EvidenceProvenanceHasher.NormalizeVerbatimText(
            $"LOINC {item.LoincCode.Value}: {item.LongCommonName}. Component: {componentPart}; Specimen system: {systemPart}; Property: {propertyPart}; Example UCUM unit: {ucumPart}.");
        string sha256Hex = EvidenceProvenanceHasher.ComputeSha256Hex(excerpt);
        string externalId = $"LOINC:{item.LoincCode.Value}";
        const string heading = "NLM Clinical Tables LOINC Ontology Definition";

        return new EvidenceChunk(
            ChunkId: EvidenceProvenanceHasher.CreateDeterministicChunkId(ProviderId, externalId, heading, sha256Hex),
            SourceId: EvidenceProvenanceHasher.CreateDeterministicSourceId(ProviderId, externalId),
            Tier: EvidenceTier.ClinicalReference,
            Provider: ProviderId,
            CanonicalExternalId: externalId,
            Title: item.LongCommonName,
            PublicationYear: null,
            SectionHeading: heading,
            VerbatimExcerpt: excerpt,
            ChunkSha256Hex: sha256Hex,
            FetchedAtUtc: fetchedAtUtc,
            SpontaneousReportingSignalOnly: false);
    }

    private static EvidenceChunk BuildRxTermReferenceChunk(NlmRxTermResolution item, DateTimeOffset fetchedAtUtc)
    {
        string forms = item.StrengthsAndForms.Count == 0
            ? "Not specified"
            : string.Join(", ", item.StrengthsAndForms.Take(6));
        string doseForm = string.IsNullOrWhiteSpace(item.DoseForm) ? "Not specified" : item.DoseForm;

        string excerpt = EvidenceProvenanceHasher.NormalizeVerbatimText(
            $"RxNorm RxCUI {item.RxCui.Value}: {item.DisplayName}. Dose form: {doseForm}; Strengths: {forms}.");
        string sha256Hex = EvidenceProvenanceHasher.ComputeSha256Hex(excerpt);
        string externalId = $"RxCUI:{item.RxCui.Value}";
        const string heading = "NLM Clinical Tables RxTerms Ontology Definition";

        return new EvidenceChunk(
            ChunkId: EvidenceProvenanceHasher.CreateDeterministicChunkId(ProviderId, externalId, heading, sha256Hex),
            SourceId: EvidenceProvenanceHasher.CreateDeterministicSourceId(ProviderId, externalId),
            Tier: EvidenceTier.ClinicalReference,
            Provider: ProviderId,
            CanonicalExternalId: externalId,
            Title: item.DisplayName,
            PublicationYear: null,
            SectionHeading: heading,
            VerbatimExcerpt: excerpt,
            ChunkSha256Hex: sha256Hex,
            FetchedAtUtc: fetchedAtUtc,
            SpontaneousReportingSignalOnly: false);
    }

    private static AnalyteCatalogMatch? FindLocalAnalyteMatch(
        string rawAnalyteLabel,
        SpecimenMatrix? specimenMatrixHint,
        string? languageTagHint)
    {
        string normalizedCandidate = FoldLabel(rawAnalyteLabel);
        foreach (LocalAnalyteSeed seed in _builtInAnalytes.Where(seed => !specimenMatrixHint.HasValue || seed.Matrix == specimenMatrixHint.Value))
        {
            string? matchedSynonym = Array.Find(
                seed.Synonyms,
                synonym => string.Equals(FoldLabel(synonym), normalizedCandidate, StringComparison.Ordinal));
            if (matchedSynonym is not null)
            {
                string detectedLang = DetectLanguageTag(rawAnalyteLabel, languageTagHint);
                return ToAnalyteCatalogMatch(seed, matchedSynonym, detectedLang);
            }
        }

        return null;
    }

    private static MedicationCatalogMatch? FindLocalMedicationMatch(
        string rawMedicationName,
        string? languageTagHint)
    {
        string normalizedCandidate = FoldLabel(rawMedicationName);
        foreach (LocalMedicationSeed seed in _builtInMedications)
        {
            string? matchedSynonym = Array.Find(
                seed.Synonyms,
                synonym => string.Equals(FoldLabel(synonym), normalizedCandidate, StringComparison.Ordinal));
            if (matchedSynonym is not null)
            {
                string detectedLang = DetectLanguageTag(rawMedicationName, languageTagHint);
                return new MedicationCatalogMatch(
                    RxCui: RxCui.Parse(seed.RxCui),
                    UniiOrAtcCode: seed.UniiCode,
                    CanonicalNameEn: seed.CanonicalNameEn,
                    DefaultCategory: seed.Category,
                    DefaultWashoutWindowHours: seed.WashoutHours,
                    LabInterferenceTags: seed.InterferenceTags,
                    MatchedSynonym: matchedSynonym,
                    MatchedLanguageTag: detectedLang);
            }
        }

        return null;
    }

    private static AnalyteCatalogMatch ToAnalyteCatalogMatch(LocalAnalyteSeed seed, string matchedSynonym, string languageTag) =>
        new(
            LoincCode: LoincCode.Parse(seed.Loinc),
            CanonicalNameEn: seed.CanonicalNameEn,
            SpecimenMatrix: seed.Matrix,
            CanonicalUcumUnit: UcumUnit.Parse(seed.CanonicalUcum),
            MolecularWeightGramsPerMole: seed.MolecularWeight,
            MatchedSynonym: matchedSynonym,
            MatchedLanguageTag: languageTag,
            MappingStatus: LoincMappingStatus.Canonical);

    private static SpecimenMatrix MapSpecimenSystem(string? systemCode)
    {
        if (string.IsNullOrWhiteSpace(systemCode))
        {
            return SpecimenMatrix.SerumOrPlasma;
        }

        string upper = systemCode.Trim().ToUpperInvariant();
        return upper switch
        {
            "SER/PLAS" or "SER" or "PLAS" => SpecimenMatrix.SerumOrPlasma,
            "BLD" => SpecimenMatrix.WholeBlood,
            "BLDV" => SpecimenMatrix.VenousBlood,
            "BLDC" => SpecimenMatrix.CapillaryBlood,
            "UR" => SpecimenMatrix.UrineSpot,
            "STL" => SpecimenMatrix.Stool,
            "SAL" => SpecimenMatrix.Saliva,
            "CSF" => SpecimenMatrix.CerebrospinalFluid,
            _ => SpecimenMatrix.Other,
        };
    }

    private static string FoldLabel(string raw)
    {
        string decomposed = raw.Trim().Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        foreach (char character in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark)
            {
                builder.Append(char.ToUpperInvariant(character));
            }
        }

        return builder.ToString().Normalize(NormalizationForm.FormC);
    }

    private static string DetectLanguageTag(string rawText, string? hint)
    {
        if (!string.IsNullOrWhiteSpace(hint))
        {
            return hint.Trim();
        }

        foreach (char character in rawText)
        {
            if (character is >= '\u0400' and <= '\u04FF')
            {
                return "ru";
            }

            if (character > '\u007F')
            {
                return "cs";
            }
        }

        return rawText.StartsWith("S_", StringComparison.OrdinalIgnoreCase)
            || rawText.StartsWith("KO_", StringComparison.OrdinalIgnoreCase)
            ? "cs"
            : "en";
    }

    private sealed record LocalAnalyteSeed(
        string Loinc,
        string CanonicalNameEn,
        SpecimenMatrix Matrix,
        string CanonicalUcum,
        decimal? MolecularWeight,
        string[] Synonyms);

    private sealed record LocalMedicationSeed(
        string RxCui,
        string UniiCode,
        string CanonicalNameEn,
        MedicationItemCategory Category,
        decimal WashoutHours,
        string[] InterferenceTags,
        string[] Synonyms);
}
