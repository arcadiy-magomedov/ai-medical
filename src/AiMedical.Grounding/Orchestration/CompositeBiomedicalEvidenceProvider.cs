using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using AiMedical.Domain.Clinical;
using AiMedical.Domain.Ports;
using AiMedical.Domain.Primitives;
using AiMedical.Grounding.Configuration;
using AiMedical.Grounding.Connectors;
using AiMedical.Grounding.Provenance;
using AiMedical.Grounding.Security;

namespace AiMedical.Grounding.Orchestration;

/// <summary>
/// Orchestrates PHI-firewalled, cache-backed, multi-connector biomedical and sports-medicine evidence retrieval,
/// enforcing SHA-256 provenance hashing, strict <see cref="EvidenceHierarchyRanker"/> ordering, TTL persistence via
/// <see cref="IGroundingCacheRepository"/>, and graceful stale-cache / built-in consensus degradation during outages.
/// </summary>
public sealed partial class CompositeBiomedicalEvidenceProvider : IBiomedicalEvidenceProvider
{
    private const string CompositeProviderId = "CompositeBiomedicalGrounding";

    private readonly IOutboundPhiQueryFirewall _firewall;
    private readonly IGroundingCacheRepository _cacheRepository;
    private readonly IBiomedicalEvidenceProvider[] _connectors;
    private readonly SportsMedicineConsensusCatalog _offlineConsensusCatalog;
    private readonly TimeProvider _timeProvider;
    private readonly GroundingConnectorOptions _options;

    /// <summary>
    /// Initializes a new instance of the <see cref="CompositeBiomedicalEvidenceProvider"/> class.
    /// </summary>
    /// <param name="firewall">Mandatory pre-egress PHI query firewall.</param>
    /// <param name="cacheRepository">Local non-PHI grounding cache repository.</param>
    /// <param name="connectors">Registered read-only biomedical knowledge connectors.</param>
    /// <param name="timeProvider">Deterministic clock source for TTL enforcement.</param>
    /// <param name="offlineConsensusCatalog">Optional curated offline sports-medicine consensus catalog.</param>
    /// <param name="options">Optional connector and cache TTL options.</param>
    public CompositeBiomedicalEvidenceProvider(
        IOutboundPhiQueryFirewall firewall,
        IGroundingCacheRepository cacheRepository,
        IEnumerable<IBiomedicalEvidenceProvider> connectors,
        TimeProvider timeProvider,
        SportsMedicineConsensusCatalog? offlineConsensusCatalog = null,
        GroundingConnectorOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(firewall);
        ArgumentNullException.ThrowIfNull(cacheRepository);
        ArgumentNullException.ThrowIfNull(connectors);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _firewall = firewall;
        _cacheRepository = cacheRepository;
        _connectors = connectors.ToArray();
        _timeProvider = timeProvider;
        _options = options ?? new GroundingConnectorOptions();
        _offlineConsensusCatalog = offlineConsensusCatalog ?? new SportsMedicineConsensusCatalog(firewall, timeProvider);
    }

    /// <inheritdoc />
    public string ProviderName => CompositeProviderId;

    /// <inheritdoc />
    public EvidenceTier Tier => EvidenceTier.PracticeGuideline;

    /// <summary>
    /// Creates a fully wired <see cref="CompositeBiomedicalEvidenceProvider"/> with all five standard read-only biomedical
    /// and sports-medicine connectors (<see cref="NcbiPubMedGuidelinesClient"/>, <see cref="MedlinePlusConnectClient"/>,
    /// <see cref="OpenFdaAndRxNavClient"/>, <see cref="NlmClinicalTablesClient"/>, and <see cref="SportsMedicineConsensusCatalog"/>).
    /// </summary>
    /// <param name="httpClient">Shared read-only <see cref="HttpClient"/>.</param>
    /// <param name="cacheRepository">Local non-PHI grounding cache repository.</param>
    /// <param name="timeProvider">Deterministic clock source.</param>
    /// <param name="options">Optional connector configuration.</param>
    /// <param name="firewall">Optional custom PHI firewall instance.</param>
    /// <returns>A configured <see cref="CompositeBiomedicalEvidenceProvider"/>.</returns>
    public static CompositeBiomedicalEvidenceProvider CreateDefault(
        HttpClient httpClient,
        IGroundingCacheRepository cacheRepository,
        TimeProvider timeProvider,
        GroundingConnectorOptions? options = null,
        IOutboundPhiQueryFirewall? firewall = null)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(cacheRepository);
        ArgumentNullException.ThrowIfNull(timeProvider);

        GroundingConnectorOptions effectiveOptions = options ?? new GroundingConnectorOptions();
        IOutboundPhiQueryFirewall effectiveFirewall = firewall ?? new OutboundPhiQueryFirewall();
        var sportsCatalog = new SportsMedicineConsensusCatalog(effectiveFirewall, timeProvider);

        IBiomedicalEvidenceProvider[] standardConnectors =
        [
            new NcbiPubMedGuidelinesClient(httpClient, effectiveFirewall, timeProvider, effectiveOptions),
            new MedlinePlusConnectClient(httpClient, effectiveFirewall, timeProvider, effectiveOptions),
            new OpenFdaAndRxNavClient(httpClient, effectiveFirewall, timeProvider, effectiveOptions),
            new NlmClinicalTablesClient(httpClient, effectiveFirewall, timeProvider, effectiveOptions),
            sportsCatalog,
        ];

        return new CompositeBiomedicalEvidenceProvider(
            effectiveFirewall,
            cacheRepository,
            standardConnectors,
            timeProvider,
            sportsCatalog,
            effectiveOptions);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<EvidenceChunk>> SearchAsync(
        BiomedicalEvidenceQuery query,
        CancellationToken ct)
    {
        // 1. Mandatory pre-egress PHI firewall check prior to cache lookup or socket egress.
        BiomedicalEvidenceQuery safeQuery = _firewall.EnforceAndNormalize(query);
        if (safeQuery.RecentPubMedOnly)
        {
            var (recent, _, _) = await QueryConnectorsAsync(
                [.. _connectors.OfType<NcbiPubMedGuidelinesClient>()], safeQuery, ct).ConfigureAwait(false);
            return EvidenceHierarchyRanker.RankAndDeduplicate(recent, safeQuery.IsPediatricContext, safeQuery.MaxChunks);
        }

        DateTimeOffset nowUtc = _timeProvider.GetUtcNow();
        string cacheKeySha256Hex = EvidenceProvenanceHasher.ComputeCacheKeySha256Hex(CompositeProviderId, safeQuery);

        // 2. Check local grounding cache first, honoring TTL via injected TimeProvider.
        CachedEvidenceEntry? freshCacheHit = await TryGetCacheEntryAsync(
            cacheKeySha256Hex,
            nowUtc,
            allowStaleFallback: false,
            ct).ConfigureAwait(false);

        if (freshCacheHit is not null && freshCacheHit.ExpiresAtUtc > nowUtc && freshCacheHit.Chunks.Count > 0)
        {
            return EvidenceHierarchyRanker.RankAndDeduplicate(
                freshCacheHit.Chunks,
                safeQuery.IsPediatricContext,
                safeQuery.MaxChunks);
        }

        // 3. Query applicable read-only connectors with per-connector transient fault isolation.
        List<IBiomedicalEvidenceProvider> selectedConnectors = SelectApplicableConnectors(safeQuery);
        (List<EvidenceChunk> liveChunks, bool hadTransientOutage, bool hadNetworkSuccess) =
            await QueryConnectorsAsync(selectedConnectors, safeQuery, ct).ConfigureAwait(false);

        // 4. On transient network outage, degrade gracefully to stale cache + built-in sports consensus baseline.
        if (hadTransientOutage && !hadNetworkSuccess)
        {
            return await DegradeGracefullyOnOutageAsync(
                cacheKeySha256Hex,
                nowUtc,
                safeQuery,
                liveChunks,
                ct).ConfigureAwait(false);
        }

        IReadOnlyList<EvidenceChunk> rankedChunks = EvidenceHierarchyRanker.RankAndDeduplicate(
            liveChunks,
            safeQuery.IsPediatricContext,
            safeQuery.MaxChunks);

        if (rankedChunks.Count > 0)
        {
            await PersistCacheEntryAsync(cacheKeySha256Hex, nowUtc, rankedChunks, ct).ConfigureAwait(false);
        }

        return rankedChunks;
    }

    private List<IBiomedicalEvidenceProvider> SelectApplicableConnectors(BiomedicalEvidenceQuery safeQuery)
    {
        var applicable = new List<IBiomedicalEvidenceProvider>(_connectors.Length);
        bool hasLoinc = safeQuery.LoincCodes.Count > 0;
        bool hasRxCui = safeQuery.RxCuis.Count > 0;
        bool isPharmacologyRelevant = hasRxCui || PharmacologyTopicRegex().IsMatch(safeQuery.CanonicalEnglishQuery);
        bool isExerciseRelevant = SportsMedicineConsensusCatalog.IsExerciseOrRehabRelevant(safeQuery.CanonicalEnglishQuery);

        foreach (IBiomedicalEvidenceProvider connector in _connectors)
        {
            bool include = connector switch
            {
                MedlinePlusConnectClient => hasLoinc || hasRxCui,
                OpenFdaAndRxNavClient => isPharmacologyRelevant,
                SportsMedicineConsensusCatalog => isExerciseRelevant,
                NlmClinicalTablesClient => hasLoinc || hasRxCui || OntologyLookupRegex().IsMatch(safeQuery.CanonicalEnglishQuery),
                NcbiPubMedGuidelinesClient => true,
                _ => true,
            };

            if (include)
            {
                applicable.Add(connector);
            }
        }

        return applicable;
    }

    private static async Task<(List<EvidenceChunk> Chunks, bool HadTransientOutage, bool HadNetworkSuccess)> QueryConnectorsAsync(
        List<IBiomedicalEvidenceProvider> connectors,
        BiomedicalEvidenceQuery safeQuery,
        CancellationToken ct)
    {
        if (connectors.Count == 0)
        {
            return ([], HadTransientOutage: false, HadNetworkSuccess: false);
        }

        Task<ConnectorOutcome>[] tasks = connectors
            .Select(connector => ExecuteSingleConnectorSafeAsync(connector, safeQuery, ct))
            .ToArray();

        ConnectorOutcome[] outcomes = await Task.WhenAll(tasks).ConfigureAwait(false);
        var collected = new List<EvidenceChunk>();
        bool hadTransientOutage = false;
        bool hadNetworkSuccess = false;

        foreach (ConnectorOutcome outcome in outcomes)
        {
            if (outcome.FailedTransiently)
            {
                hadTransientOutage = true;
            }
            else if (!outcome.IsOfflineCatalog)
            {
                hadNetworkSuccess = true;
            }

            if (outcome.Chunks.Count > 0)
            {
                collected.AddRange(outcome.Chunks);
            }
        }

        return (collected, hadTransientOutage, hadNetworkSuccess);
    }

    private static async Task<ConnectorOutcome> ExecuteSingleConnectorSafeAsync(
        IBiomedicalEvidenceProvider connector,
        BiomedicalEvidenceQuery safeQuery,
        CancellationToken ct)
    {
        bool isOffline = connector is SportsMedicineConsensusCatalog;
        try
        {
            IReadOnlyList<EvidenceChunk> chunks = await connector.SearchAsync(safeQuery, ct).ConfigureAwait(false);
            return new ConnectorOutcome(chunks, FailedTransiently: false, IsOfflineCatalog: isOffline);
        }
        catch (PhiEgressBlockedException)
        {
            throw;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TimeoutException or JsonException or XmlException or OperationCanceledException)
        {
            return new ConnectorOutcome([], FailedTransiently: true, IsOfflineCatalog: isOffline);
        }
    }

    private async Task<IReadOnlyList<EvidenceChunk>> DegradeGracefullyOnOutageAsync(
        string cacheKeySha256Hex,
        DateTimeOffset nowUtc,
        BiomedicalEvidenceQuery safeQuery,
        List<EvidenceChunk> partialOfflineChunks,
        CancellationToken ct)
    {
        var fallbackCandidates = new List<EvidenceChunk>(partialOfflineChunks);

        CachedEvidenceEntry? staleEntry = await TryGetCacheEntryAsync(
            cacheKeySha256Hex,
            nowUtc,
            allowStaleFallback: true,
            ct).ConfigureAwait(false);
        if (staleEntry is not null && staleEntry.Chunks.Count > 0)
        {
            fallbackCandidates.AddRange(staleEntry.Chunks);
        }

        if (fallbackCandidates.Count == 0)
        {
            IReadOnlyList<EvidenceChunk> catalogMatches = await _offlineConsensusCatalog
                .SearchAsync(safeQuery, ct)
                .ConfigureAwait(false);
            fallbackCandidates.AddRange(catalogMatches);
        }

        return EvidenceHierarchyRanker.RankAndDeduplicate(
            fallbackCandidates,
            safeQuery.IsPediatricContext,
            safeQuery.MaxChunks);
    }

    private async Task<CachedEvidenceEntry?> TryGetCacheEntryAsync(
        string cacheKeySha256Hex,
        DateTimeOffset asOfUtc,
        bool allowStaleFallback,
        CancellationToken ct)
    {
        CachedEvidenceEntry? entry = await _cacheRepository
            .GetByCacheKeyAsync(cacheKeySha256Hex, asOfUtc, allowStaleFallback, ct)
            .ConfigureAwait(false);

        if (entry is null)
        {
            return null;
        }

        if (!allowStaleFallback && entry.ExpiresAtUtc <= asOfUtc)
        {
            return null;
        }

        return entry;
    }

    private async Task PersistCacheEntryAsync(
        string cacheKeySha256Hex,
        DateTimeOffset fetchedAtUtc,
        IReadOnlyList<EvidenceChunk> rankedChunks,
        CancellationToken ct)
    {
        TimeSpan effectiveTtl = ResolveCompositeCacheTtl(rankedChunks);
        string compositeDigestInput = string.Join(
            '|',
            rankedChunks.Select(static chunk => $"{chunk.Provider}:{chunk.CanonicalExternalId}:{chunk.ChunkSha256Hex}"));
        string rawPayloadSha256Hex = EvidenceProvenanceHasher.ComputeSha256Hex(compositeDigestInput);

        var cacheEntry = new CachedEvidenceEntry(
            CacheKeySha256Hex: cacheKeySha256Hex,
            Provider: CompositeProviderId,
            RawPayloadSha256Hex: rawPayloadSha256Hex,
            FetchedAtUtc: fetchedAtUtc,
            ExpiresAtUtc: fetchedAtUtc.Add(effectiveTtl),
            Chunks: rankedChunks);

        await _cacheRepository.UpsertAsync(cacheEntry, ct).ConfigureAwait(false);
    }

    private TimeSpan ResolveCompositeCacheTtl(IReadOnlyList<EvidenceChunk> chunks)
    {
        TimeSpan minTtl = _options.ConsensusMonographCacheTtl;
        foreach (EvidenceChunk chunk in chunks)
        {
            TimeSpan candidateTtl = chunk.Tier switch
            {
                EvidenceTier.PracticeGuideline or EvidenceTier.SystematicReview => _options.PracticeGuidelineCacheTtl,
                EvidenceTier.RegulatoryLabel => _options.RegulatoryLabelCacheTtl,
                EvidenceTier.ConsensusMonograph => _options.ConsensusMonographCacheTtl,
                EvidenceTier.ClinicalReference => _options.ClinicalReferenceCacheTtl,
                _ => _options.PracticeGuidelineCacheTtl,
            };

            if (candidateTtl < minTtl)
            {
                minTtl = candidateTtl;
            }
        }

        return minTtl;
    }

    [GeneratedRegex(@"\b(?:drug|medication|supplement|interaction|contraindication|adverse|washout|dose|dosing|biotin|creatine|ibuprofen|naproxen|nsaid|fluoroquinolone|ciprofloxacin|levofloxacin|metformin|levothyroxine|cholecalciferol|ursodiol|tablet|capsule)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex PharmacologyTopicRegex();

    [GeneratedRegex(@"\b(?:loinc|rxcui|rxnorm|ucum|analyte|specimen|unit)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex OntologyLookupRegex();

    private sealed record ConnectorOutcome(
        IReadOnlyList<EvidenceChunk> Chunks,
        bool FailedTransiently,
        bool IsOfflineCatalog);
}
