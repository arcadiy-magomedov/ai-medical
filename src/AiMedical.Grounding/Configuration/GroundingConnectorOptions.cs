using System.Diagnostics.CodeAnalysis;

namespace AiMedical.Grounding.Configuration;

/// <summary>
/// Configures endpoint URIs, bounded retry/timeout resilience, payload limits, and cache TTLs for read-only biomedical grounding connectors.
/// </summary>
public sealed record GroundingConnectorOptions
{
    [SuppressMessage("Minor Code Smell", "S1075:URIs should not be hardcoded", Justification = "Authoritative NLM/NCBI/FDA public health endpoint defaults.")]
    private static readonly Uri _defaultClinicalTablesBaseUri = new("https://clinicaltables.nlm.nih.gov/", UriKind.Absolute);

    [SuppressMessage("Minor Code Smell", "S1075:URIs should not be hardcoded", Justification = "Authoritative NLM/NCBI/FDA public health endpoint defaults.")]
    private static readonly Uri _defaultMedlinePlusConnectUri = new("https://connect.medlineplus.gov/service", UriKind.Absolute);

    [SuppressMessage("Minor Code Smell", "S1075:URIs should not be hardcoded", Justification = "Authoritative NLM/NCBI/FDA public health endpoint defaults.")]
    private static readonly Uri _defaultNcbiEutilsBaseUri = new("https://eutils.ncbi.nlm.nih.gov/entrez/eutils/", UriKind.Absolute);

    [SuppressMessage("Minor Code Smell", "S1075:URIs should not be hardcoded", Justification = "Authoritative NLM/NCBI/FDA public health endpoint defaults.")]
    private static readonly Uri _defaultOpenFdaBaseUri = new("https://api.fda.gov/", UriKind.Absolute);

    [SuppressMessage("Minor Code Smell", "S1075:URIs should not be hardcoded", Justification = "Authoritative NLM/NCBI/FDA public health endpoint defaults.")]
    private static readonly Uri _defaultRxNavBaseUri = new("https://rxnav.nlm.nih.gov/REST/", UriKind.Absolute);

    /// <summary>
    /// Gets the base HTTPS URI for the NLM Clinical Tables API.
    /// </summary>
    public Uri ClinicalTablesBaseUri { get; init; } = _defaultClinicalTablesBaseUri;

    /// <summary>
    /// Gets the HTTPS service URI for NLM MedlinePlus Connect.
    /// </summary>
    public Uri MedlinePlusConnectUri { get; init; } = _defaultMedlinePlusConnectUri;

    /// <summary>
    /// Gets the base HTTPS URI for NCBI Entrez E-utilities (<c>esearch.fcgi</c>, <c>esummary.fcgi</c>, <c>efetch.fcgi</c>).
    /// </summary>
    public Uri NcbiEutilsBaseUri { get; init; } = _defaultNcbiEutilsBaseUri;

    /// <summary>
    /// Gets the base HTTPS URI for OpenFDA drug label and adverse-event endpoints.
    /// </summary>
    public Uri OpenFdaBaseUri { get; init; } = _defaultOpenFdaBaseUri;

    /// <summary>
    /// Gets the base HTTPS URI for NLM RxNav REST endpoints.
    /// </summary>
    public Uri RxNavBaseUri { get; init; } = _defaultRxNavBaseUri;

    /// <summary>
    /// Gets the maximum duration permitted for a single upstream HTTP attempt before timing out.
    /// </summary>
    public TimeSpan PerAttemptTimeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Gets the maximum number of retry attempts after an initial transient HTTP failure (<c>429</c>, <c>502</c>, <c>503</c>, <c>504</c>, or timeout).
    /// </summary>
    public int MaxRetryAttempts { get; init; } = 2;

    /// <summary>
    /// Gets the initial base backoff delay applied before retrying transient upstream errors when no <c>Retry-After</c> header is supplied.
    /// </summary>
    public TimeSpan InitialRetryDelay { get; init; } = TimeSpan.FromMilliseconds(250);

    /// <summary>
    /// Gets the upper ceiling applied to exponential backoff and server-supplied <c>Retry-After</c> intervals.
    /// </summary>
    public TimeSpan MaxRetryDelay { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Gets the maximum upstream HTTP payload size in bytes accepted into memory.
    /// </summary>
    public int MaxResponseBytes { get; init; } = 2 * 1024 * 1024;

    /// <summary>
    /// Gets the registered NCBI Entrez <c>tool</c> identifier sent on E-utilities queries.
    /// </summary>
    public string NcbiToolName { get; init; } = "ai-medical-grounding";

    /// <summary>
    /// Gets an optional NCBI Entrez API key used solely on outbound E-utilities requests and excluded from cache keys and logs.
    /// </summary>
    public string? NcbiApiKey { get; init; }

    /// <summary>
    /// Gets an optional OpenFDA API key used solely on outbound OpenFDA requests and excluded from cache keys and logs.
    /// </summary>
    public string? OpenFdaApiKey { get; init; }

    /// <summary>
    /// Gets a value indicating whether OpenFDA FAERS spontaneous adverse-event summaries (<c>SpontaneousReportingSignalOnly = true</c>) should be queried alongside regulatory labels.
    /// </summary>
    public bool IncludeOpenFdaFaersSignals { get; init; } = true;

    /// <summary>
    /// Gets the cache time-to-live for practice guidelines and systematic reviews.
    /// </summary>
    public TimeSpan PracticeGuidelineCacheTtl { get; init; } = TimeSpan.FromDays(14);

    /// <summary>
    /// Gets the cache time-to-live for regulatory drug labels and interaction records.
    /// </summary>
    public TimeSpan RegulatoryLabelCacheTtl { get; init; } = TimeSpan.FromDays(14);

    /// <summary>
    /// Gets the cache time-to-live for consensus monographs (MedlinePlus Connect and StatPearls).
    /// </summary>
    public TimeSpan ConsensusMonographCacheTtl { get; init; } = TimeSpan.FromDays(30);

    /// <summary>
    /// Gets the cache time-to-live for ontology-linked clinical reference lookups.
    /// </summary>
    public TimeSpan ClinicalReferenceCacheTtl { get; init; } = TimeSpan.FromDays(30);
}
