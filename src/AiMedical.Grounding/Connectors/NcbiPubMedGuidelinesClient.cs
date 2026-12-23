using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using AiMedical.Domain.Clinical;
using AiMedical.Domain.Ports;
using AiMedical.Domain.Primitives;
using AiMedical.Grounding.Configuration;
using AiMedical.Grounding.Provenance;
using AiMedical.Grounding.Resilience;
using AiMedical.Grounding.Security;

namespace AiMedical.Grounding.Connectors;

/// <summary>
/// Read-only NCBI Entrez E-utilities connector (<c>eutils.ncbi.nlm.nih.gov/entrez/eutils/</c>)
/// restricted strictly to PubMed consensus publication tiers (Practice Guidelines, Consensus Development Conferences,
/// and Systematic Reviews/Meta-Analyses) and NCBI Bookshelf <c>StatPearls</c> chapters, deterministically rejecting isolated case reports.
/// </summary>
public sealed partial class NcbiPubMedGuidelinesClient : IBiomedicalEvidenceProvider
{
    /// <summary>
    /// Mandatory PubMed Entrez publication-type filter enforcing consensus-only evidence retrieval and excluding isolated case reports.
    /// </summary>
    public const string ConsensusPublicationFilter =
        "(\"practice guideline\"[Publication Type] OR \"systematic review\"[Publication Type] OR \"consensus development conference\"[Publication Type] OR \"guideline\"[Publication Type] OR \"meta-analysis\"[Publication Type]) NOT \"case reports\"[Publication Type] NOT (\"Animals\"[MeSH Terms] NOT \"Humans\"[MeSH Terms])";

    private const string PubMedProviderId = "PubMed";
    private const string StatPearlsProviderId = "StatPearls";

    private static readonly HashSet<string> _blockedPublicationTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "Case Reports",
        "Case Report",
        "Retracted Publication",
        "Retraction of Publication",
        "Published Erratum",
        "Preprint",
        "Editorial",
        "Letter",
        "Comment",
    };

    private static readonly HashSet<string> _guidelinePublicationTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "Practice Guideline",
        "Guideline",
        "Consensus Development Conference",
        "Consensus Development Conference, NIH",
    };

    private static readonly HashSet<string> _systematicReviewPublicationTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "Systematic Review",
        "Meta-Analysis",
    };

    private readonly GroundingHttpExecutor _httpExecutor;
    private readonly IOutboundPhiQueryFirewall _firewall;
    private readonly TimeProvider _timeProvider;
    private readonly GroundingConnectorOptions _options;

    /// <summary>
    /// Initializes a new instance of the <see cref="NcbiPubMedGuidelinesClient"/> class.
    /// </summary>
    /// <param name="httpClient">Configured read-only <see cref="HttpClient"/>.</param>
    /// <param name="firewall">Outbound PHI query firewall.</param>
    /// <param name="timeProvider">Deterministic clock source.</param>
    /// <param name="options">Optional connector configuration.</param>
    public NcbiPubMedGuidelinesClient(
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
    public string ProviderName => PubMedProviderId;

    /// <inheritdoc />
    public EvidenceTier Tier => EvidenceTier.PracticeGuideline;

    /// <summary>
    /// Builds the PHI-validated PubMed Entrez consensus search query appending <see cref="ConsensusPublicationFilter"/>.
    /// </summary>
    /// <param name="query">De-identified biomedical evidence query.</param>
    /// <returns>The normalized Entrez search expression.</returns>
    public string BuildPubMedConsensusTerm(BiomedicalEvidenceQuery query)
    {
        BiomedicalEvidenceQuery safeQuery = _firewall.EnforceAndNormalize(query);
        string coreTerm = safeQuery.CanonicalEnglishQuery;

        if (safeQuery.IsPediatricContext && !MentionsPediatricPopulation(coreTerm))
        {
            coreTerm = $"({coreTerm}) AND (pediatric[Title/Abstract] OR child[MeSH Terms] OR adolescent[MeSH Terms] OR infant[MeSH Terms])";
        }

        return $"({coreTerm}) AND {ConsensusPublicationFilter}";
    }

    /// <summary>
    /// Searches PubMed (<c>db=pubmed</c>) strictly filtered to practice guidelines, consensus conferences, and systematic reviews.
    /// </summary>
    /// <param name="query">De-identified biomedical evidence query.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Verified <see cref="EvidenceChunk"/> excerpts with isolated case reports excluded.</returns>
    public async Task<IReadOnlyList<EvidenceChunk>> SearchPubMedGuidelinesAsync(
        BiomedicalEvidenceQuery query,
        CancellationToken ct)
    {
        BiomedicalEvidenceQuery safeQuery = _firewall.EnforceAndNormalize(query);
        string entrezTerm = BuildPubMedConsensusTerm(safeQuery);
        int candidateLimit = Math.Clamp(safeQuery.MaxChunks, 1, 10);

        string sort = safeQuery.RecentPubMedOnly ? "pub_date" : "relevance";
        IReadOnlyList<string> pmids = await ExecuteESearchAsync("pubmed", entrezTerm, candidateLimit, sort, ct)
            .ConfigureAwait(false);
        if (pmids.Count == 0)
        {
            return [];
        }

        DateTimeOffset fetchedAtUtc = _timeProvider.GetUtcNow();
        IReadOnlyList<EvidenceChunk> xmlChunks = await TryFetchPubMedXmlChunksAsync(pmids, safeQuery.MaxChunks, fetchedAtUtc, ct)
            .ConfigureAwait(false);
        if (xmlChunks.Count > 0)
        {
            return xmlChunks;
        }

        return await FetchPubMedSummaryFallbackAsync(pmids, safeQuery.MaxChunks, fetchedAtUtc, ct)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Searches NCBI Bookshelf (<c>db=books</c>) restricted strictly to peer-reviewed <c>StatPearls</c> clinical monographs.
    /// </summary>
    /// <param name="query">De-identified biomedical evidence query.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Section-aligned <see cref="EvidenceChunk"/> excerpts (<see cref="EvidenceTier.ConsensusMonograph"/>).</returns>
    public async Task<IReadOnlyList<EvidenceChunk>> SearchStatPearlsAsync(
        BiomedicalEvidenceQuery query,
        CancellationToken ct)
    {
        BiomedicalEvidenceQuery safeQuery = _firewall.EnforceAndNormalize(query);
        string coreTerm = safeQuery.IsPediatricContext && !MentionsPediatricPopulation(safeQuery.CanonicalEnglishQuery)
            ? $"({safeQuery.CanonicalEnglishQuery}) AND (pediatric OR child OR adolescent)"
            : $"({safeQuery.CanonicalEnglishQuery})";
        string booksTerm = $"{coreTerm} AND \"statpearls\"[book]";
        int bookLimit = Math.Clamp(Math.Min(3, safeQuery.MaxChunks), 1, 5);

        IReadOnlyList<string> bookUids = await ExecuteESearchAsync("books", booksTerm, bookLimit, "relevance", ct)
            .ConfigureAwait(false);
        if (bookUids.Count == 0)
        {
            return [];
        }

        DateTimeOffset fetchedAtUtc = _timeProvider.GetUtcNow();
        IReadOnlyList<EvidenceChunk> bookXmlChunks = await TryFetchBookshelfXmlChunksAsync(bookUids, safeQuery.MaxChunks, fetchedAtUtc, ct)
            .ConfigureAwait(false);
        if (bookXmlChunks.Count > 0)
        {
            return bookXmlChunks;
        }

        return await FetchBookshelfSummaryChunksAsync(bookUids, safeQuery.MaxChunks, fetchedAtUtc, ct)
            .ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<EvidenceChunk>> SearchAsync(
        BiomedicalEvidenceQuery query,
        CancellationToken ct)
    {
        BiomedicalEvidenceQuery safeQuery = _firewall.EnforceAndNormalize(query);
        if (safeQuery.RecentPubMedOnly)
        {
            return await SearchPubMedGuidelinesAsync(safeQuery, ct).ConfigureAwait(false);
        }

        var combined = new List<EvidenceChunk>();
        Exception? firstFailure = null;

        try
        {
            IReadOnlyList<EvidenceChunk> pubMedChunks = await SearchPubMedGuidelinesAsync(safeQuery, ct)
                .ConfigureAwait(false);
            combined.AddRange(pubMedChunks);
        }
        catch (Exception ex) when (ex is HttpRequestException or TimeoutException or JsonException or XmlException)
        {
            firstFailure = ex;
        }

        if (combined.Count < safeQuery.MaxChunks)
        {
            try
            {
                BiomedicalEvidenceQuery booksQuery = safeQuery with
                {
                    MaxChunks = Math.Max(1, safeQuery.MaxChunks - combined.Count),
                };
                IReadOnlyList<EvidenceChunk> statPearlsChunks = await SearchStatPearlsAsync(booksQuery, ct)
                    .ConfigureAwait(false);
                combined.AddRange(statPearlsChunks);
            }
            catch (Exception ex) when (ex is HttpRequestException or TimeoutException or JsonException or XmlException)
            {
                if (combined.Count == 0 && firstFailure is not null)
                {
                    throw new HttpRequestException("Both NCBI PubMed and StatPearls retrieval requests failed.", firstFailure);
                }

                if (combined.Count == 0)
                {
                    throw;
                }
            }
        }

        return combined.Count <= safeQuery.MaxChunks
            ? combined
            : combined.Take(safeQuery.MaxChunks).ToArray();
    }

    private async Task<IReadOnlyList<string>> ExecuteESearchAsync(
        string database,
        string term,
        int retMax,
        string sort,
        CancellationToken ct)
    {
        Uri requestUri = BuildEutilsUri(
            "esearch.fcgi",
            $"db={Uri.EscapeDataString(database)}&retmode=json&sort={sort}&retmax={retMax.ToString(CultureInfo.InvariantCulture)}&term={Uri.EscapeDataString(term)}");

        byte[] payload = await _httpExecutor
            .GetBytesWithRetryAsync(requestUri, "application/json", ct)
            .ConfigureAwait(false);

        using var document = JsonDocument.Parse(payload);
        if (!document.RootElement.TryGetProperty("esearchresult", out JsonElement searchResult)
            || !searchResult.TryGetProperty("idlist", out JsonElement idList)
            || idList.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var ids = new List<string>();
        foreach (JsonElement item in idList.EnumerateArray())
        {
            string? uid = item.ValueKind == JsonValueKind.String ? item.GetString() : null;
            if (!string.IsNullOrWhiteSpace(uid) && uid.All(static ch => char.IsAsciiLetterOrDigit(ch)))
            {
                ids.Add(uid);
            }
        }

        return ids;
    }

    private async Task<IReadOnlyList<EvidenceChunk>> TryFetchPubMedXmlChunksAsync(
        IReadOnlyList<string> pmids,
        int maxChunks,
        DateTimeOffset fetchedAtUtc,
        CancellationToken ct)
    {
        string joinedIds = string.Join(',', pmids);
        Uri efetchUri = BuildEutilsUri("efetch.fcgi", $"db=pubmed&id={Uri.EscapeDataString(joinedIds)}&retmode=xml");

        try
        {
            byte[] xmlPayload = await _httpExecutor
                .GetBytesWithRetryAsync(efetchUri, "application/xml", ct)
                .ConfigureAwait(false);
            if (xmlPayload.Length == 0)
            {
                return [];
            }

            XDocument document = await LoadSafeXmlAsync(xmlPayload, ct).ConfigureAwait(false);
            return ParsePubMedArticlesXml(document, maxChunks, fetchedAtUtc);
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            return [];
        }
        catch (XmlException)
        {
            return [];
        }
    }

    private static List<EvidenceChunk> ParsePubMedArticlesXml(
        XDocument document,
        int maxChunks,
        DateTimeOffset fetchedAtUtc)
    {
        var chunks = new List<EvidenceChunk>();
        if (document.Root is null)
        {
            return chunks;
        }

        foreach (XElement articleElement in document.Root.Descendants("PubmedArticle"))
        {
            if (chunks.Count >= maxChunks)
            {
                break;
            }

            AppendPubMedArticleChunks(articleElement, maxChunks, fetchedAtUtc, chunks);
        }

        return chunks;
    }

    private static void AppendPubMedArticleChunks(
        XElement articleElement,
        int maxChunks,
        DateTimeOffset fetchedAtUtc,
        List<EvidenceChunk> chunks)
    {
        string? pmid = articleElement.Descendants("PMID").FirstOrDefault()?.Value?.Trim();
        string? title = articleElement.Descendants("ArticleTitle").FirstOrDefault()?.Value;
        if (string.IsNullOrWhiteSpace(pmid) || string.IsNullOrWhiteSpace(title))
        {
            return;
        }

        string[] publicationTypes = articleElement
            .Descendants("PublicationType")
            .Select(static element => element.Value.Trim())
            .Where(static val => val.Length > 0)
            .ToArray();

        if (!TryClassifyConsensusPublicationTier(publicationTypes, out EvidenceTier resolvedTier))
        {
            return;
        }

        int? publicationYear = ExtractPubMedArticleYear(articleElement);
        string normalizedTitle = EvidenceProvenanceHasher.NormalizeVerbatimText(title);
        string canonicalExternalId = $"PMID:{pmid}";

        foreach ((string heading, string text) in ExtractPubMedAbstractSections(articleElement))
        {
            foreach (string excerpt in EvidenceProvenanceHasher.SplitIntoVerbatimExcerpts(text))
            {
                if (chunks.Count >= maxChunks)
                {
                    return;
                }

                string sha256Hex = EvidenceProvenanceHasher.ComputeSha256Hex(excerpt);
                chunks.Add(new EvidenceChunk(
                    ChunkId: EvidenceProvenanceHasher.CreateDeterministicChunkId(PubMedProviderId, canonicalExternalId, heading, sha256Hex),
                    SourceId: EvidenceProvenanceHasher.CreateDeterministicSourceId(PubMedProviderId, canonicalExternalId),
                    Tier: resolvedTier,
                    Provider: PubMedProviderId,
                    CanonicalExternalId: canonicalExternalId,
                    Title: normalizedTitle,
                    PublicationYear: publicationYear,
                    SectionHeading: heading,
                    VerbatimExcerpt: excerpt,
                    ChunkSha256Hex: sha256Hex,
                    FetchedAtUtc: fetchedAtUtc,
                    SpontaneousReportingSignalOnly: false));
            }
        }
    }

    private static List<(string Heading, string Text)> ExtractPubMedAbstractSections(XElement articleElement)
    {
        var sections = new List<(string Heading, string Text)>();
        var unlabeledParts = new StringBuilder();

        foreach (XElement abstractText in articleElement.Descendants("AbstractText"))
        {
            string value = EvidenceProvenanceHasher.NormalizeVerbatimText(abstractText.Value);
            if (string.IsNullOrWhiteSpace(value))
            {
                continue;
            }

            string? label = abstractText.Attribute("Label")?.Value?.Trim()
                ?? abstractText.Attribute("NlmCategory")?.Value?.Trim();

            if (!string.IsNullOrWhiteSpace(label))
            {
                sections.Add((EvidenceProvenanceHasher.NormalizeVerbatimText(label), value));
            }
            else
            {
                if (unlabeledParts.Length > 0)
                {
                    unlabeledParts.Append(' ');
                }

                unlabeledParts.Append(value);
            }
        }

        if (unlabeledParts.Length > 0)
        {
            sections.Insert(0, ("Abstract", unlabeledParts.ToString()));
        }

        return sections;
    }

    private async Task<IReadOnlyList<EvidenceChunk>> FetchPubMedSummaryFallbackAsync(
        IReadOnlyList<string> pmids,
        int maxChunks,
        DateTimeOffset fetchedAtUtc,
        CancellationToken ct)
    {
        string joinedIds = string.Join(',', pmids);
        Uri summaryUri = BuildEutilsUri("esummary.fcgi", $"db=pubmed&id={Uri.EscapeDataString(joinedIds)}&retmode=json");
        byte[] payload = await _httpExecutor
            .GetBytesWithRetryAsync(summaryUri, "application/json", ct)
            .ConfigureAwait(false);

        using var document = JsonDocument.Parse(payload);
        if (!document.RootElement.TryGetProperty("result", out JsonElement resultObj)
            || resultObj.ValueKind != JsonValueKind.Object)
        {
            return [];
        }

        var chunks = new List<EvidenceChunk>();
        foreach (string pmid in pmids)
        {
            if (chunks.Count >= maxChunks || !resultObj.TryGetProperty(pmid, out JsonElement entry) || entry.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            string[] pubTypes = ReadJsonStringArray(entry, "pubtype");
            if (!TryClassifyConsensusPublicationTier(pubTypes, out EvidenceTier tier))
            {
                continue;
            }

            string? title = ReadJsonString(entry, "title");
            string? sourceJournal = ReadJsonString(entry, "fulljournalname") ?? ReadJsonString(entry, "source");
            int? year = TryExtractYear(ReadJsonString(entry, "pubdate"));
            if (string.IsNullOrWhiteSpace(title))
            {
                continue;
            }

            string cleanTitle = EvidenceProvenanceHasher.NormalizeVerbatimText(title);
            string journalLabel = string.IsNullOrWhiteSpace(sourceJournal) ? "PubMed Indexed Consensus Source" : sourceJournal;
            string excerpt = EvidenceProvenanceHasher.NormalizeVerbatimText(
                $"{cleanTitle} ({journalLabel}{(year.HasValue ? $", {year.Value.ToString(CultureInfo.InvariantCulture)}" : string.Empty)}). Publication classification: {string.Join(", ", pubTypes)}.");
            string sha256Hex = EvidenceProvenanceHasher.ComputeSha256Hex(excerpt);
            string externalId = $"PMID:{pmid}";
            const string heading = "Consensus Bibliographic Summary";

            chunks.Add(new EvidenceChunk(
                ChunkId: EvidenceProvenanceHasher.CreateDeterministicChunkId(PubMedProviderId, externalId, heading, sha256Hex),
                SourceId: EvidenceProvenanceHasher.CreateDeterministicSourceId(PubMedProviderId, externalId),
                Tier: tier,
                Provider: PubMedProviderId,
                CanonicalExternalId: externalId,
                Title: cleanTitle,
                PublicationYear: year,
                SectionHeading: heading,
                VerbatimExcerpt: excerpt,
                ChunkSha256Hex: sha256Hex,
                FetchedAtUtc: fetchedAtUtc,
                SpontaneousReportingSignalOnly: false));
        }

        return chunks;
    }

    private async Task<IReadOnlyList<EvidenceChunk>> TryFetchBookshelfXmlChunksAsync(
        IReadOnlyList<string> bookUids,
        int maxChunks,
        DateTimeOffset fetchedAtUtc,
        CancellationToken ct)
    {
        string joinedIds = string.Join(',', bookUids);
        Uri efetchUri = BuildEutilsUri("efetch.fcgi", $"db=books&id={Uri.EscapeDataString(joinedIds)}&retmode=xml");

        try
        {
            byte[] payload = await _httpExecutor
                .GetBytesWithRetryAsync(efetchUri, "application/xml", ct)
                .ConfigureAwait(false);
            if (payload.Length == 0)
            {
                return [];
            }

            XDocument document = await LoadSafeXmlAsync(payload, ct).ConfigureAwait(false);
            return ParseBookshelfXml(document, maxChunks, fetchedAtUtc);
        }
        catch (HttpRequestException ex) when (ex.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.NotFound)
        {
            return [];
        }
        catch (XmlException)
        {
            return [];
        }
    }

    private static List<EvidenceChunk> ParseBookshelfXml(
        XDocument document,
        int maxChunks,
        DateTimeOffset fetchedAtUtc)
    {
        var chunks = new List<EvidenceChunk>();
        if (document.Root is null)
        {
            return chunks;
        }

        IEnumerable<XElement> bookDocuments = document.Root
            .Descendants()
            .Where(static elem => elem.Name.LocalName is "book-part" or "BookDocument");

        foreach (XElement bookDoc in bookDocuments)
        {
            if (chunks.Count >= maxChunks)
            {
                break;
            }

            AppendBookDocumentChunks(bookDoc, maxChunks, fetchedAtUtc, chunks);
        }

        return chunks;
    }

    private static void AppendBookDocumentChunks(
        XElement bookDoc,
        int maxChunks,
        DateTimeOffset fetchedAtUtc,
        List<EvidenceChunk> chunks)
    {
        string nbkId = ExtractNbkIdentifier(bookDoc);
        string? chapterTitle = bookDoc
            .Descendants()
            .FirstOrDefault(static el => el.Name.LocalName is "title" or "ArticleTitle")
            ?.Value;
        if (string.IsNullOrWhiteSpace(chapterTitle))
        {
            return;
        }

        string cleanChapterTitle = EvidenceProvenanceHasher.NormalizeVerbatimText(chapterTitle);
        int? year = bookDoc
            .Descendants()
            .Where(static el => string.Equals(el.Name.LocalName, "year", StringComparison.OrdinalIgnoreCase))
            .Select(static el => TryExtractYear(el.Value))
            .FirstOrDefault(static parsed => parsed.HasValue);

        foreach (XElement section in bookDoc.Descendants().Where(static el => string.Equals(el.Name.LocalName, "sec", StringComparison.Ordinal)))
        {
            string heading = section.Elements().FirstOrDefault(static el => string.Equals(el.Name.LocalName, "title", StringComparison.Ordinal))?.Value
                ?? "Clinical Monograph Section";
            string cleanHeading = EvidenceProvenanceHasher.NormalizeVerbatimText(heading);
            string paragraphText = string.Join(
                ' ',
                section.Elements()
                    .Where(static el => string.Equals(el.Name.LocalName, "p", StringComparison.Ordinal))
                    .Select(static p => p.Value));

            foreach (string excerpt in EvidenceProvenanceHasher.SplitIntoVerbatimExcerpts(paragraphText))
            {
                if (chunks.Count >= maxChunks)
                {
                    return;
                }

                string sha256Hex = EvidenceProvenanceHasher.ComputeSha256Hex(excerpt);
                chunks.Add(new EvidenceChunk(
                    ChunkId: EvidenceProvenanceHasher.CreateDeterministicChunkId(StatPearlsProviderId, nbkId, cleanHeading, sha256Hex),
                    SourceId: EvidenceProvenanceHasher.CreateDeterministicSourceId(StatPearlsProviderId, nbkId),
                    Tier: EvidenceTier.ConsensusMonograph,
                    Provider: StatPearlsProviderId,
                    CanonicalExternalId: nbkId,
                    Title: cleanChapterTitle,
                    PublicationYear: year,
                    SectionHeading: cleanHeading,
                    VerbatimExcerpt: excerpt,
                    ChunkSha256Hex: sha256Hex,
                    FetchedAtUtc: fetchedAtUtc,
                    SpontaneousReportingSignalOnly: false));
            }
        }
    }

    private async Task<List<EvidenceChunk>> FetchBookshelfSummaryChunksAsync(
        IReadOnlyList<string> bookUids,
        int maxChunks,
        DateTimeOffset fetchedAtUtc,
        CancellationToken ct)
    {
        string joinedIds = string.Join(',', bookUids);
        Uri summaryUri = BuildEutilsUri("esummary.fcgi", $"db=books&id={Uri.EscapeDataString(joinedIds)}&retmode=json");
        byte[] payload = await _httpExecutor
            .GetBytesWithRetryAsync(summaryUri, "application/json", ct)
            .ConfigureAwait(false);

        using var document = JsonDocument.Parse(payload);
        if (!document.RootElement.TryGetProperty("result", out JsonElement resultObj)
            || resultObj.ValueKind != JsonValueKind.Object)
        {
            return [];
        }

        var chunks = new List<EvidenceChunk>();
        foreach (string uid in bookUids)
        {
            if (chunks.Count >= maxChunks)
            {
                break;
            }

            if (resultObj.TryGetProperty(uid, out JsonElement entry) && entry.ValueKind == JsonValueKind.Object)
            {
                AppendBookSummaryEntryChunks(uid, entry, maxChunks, fetchedAtUtc, chunks);
            }
        }

        return chunks;
    }

    private static void AppendBookSummaryEntryChunks(
        string uid,
        JsonElement entry,
        int maxChunks,
        DateTimeOffset fetchedAtUtc,
        List<EvidenceChunk> chunks)
    {
        string nbkId = ReadJsonString(entry, "chapteraccessionid")
            ?? ReadJsonString(entry, "bookaccessionid")
            ?? $"NBK{uid}";
        string? title = ReadJsonString(entry, "title");
        if (string.IsNullOrWhiteSpace(title))
        {
            return;
        }

        string? extraText = ReadJsonString(entry, "text") ?? ReadJsonString(entry, "subtitle");
        int? year = TryExtractYear(ReadJsonString(entry, "pubdate"));
        string cleanTitle = EvidenceProvenanceHasher.NormalizeVerbatimText(title);
        string body = string.IsNullOrWhiteSpace(extraText)
            ? $"StatPearls peer-reviewed clinical monograph chapter: {cleanTitle} ({nbkId})."
            : $"{cleanTitle}: {extraText}";

        foreach (string excerpt in EvidenceProvenanceHasher.SplitIntoVerbatimExcerpts(body))
        {
            if (chunks.Count >= maxChunks)
            {
                return;
            }

            const string heading = "StatPearls Clinical Monograph";
            string sha256Hex = EvidenceProvenanceHasher.ComputeSha256Hex(excerpt);
            chunks.Add(new EvidenceChunk(
                ChunkId: EvidenceProvenanceHasher.CreateDeterministicChunkId(StatPearlsProviderId, nbkId, heading, sha256Hex),
                SourceId: EvidenceProvenanceHasher.CreateDeterministicSourceId(StatPearlsProviderId, nbkId),
                Tier: EvidenceTier.ConsensusMonograph,
                Provider: StatPearlsProviderId,
                CanonicalExternalId: nbkId,
                Title: cleanTitle,
                PublicationYear: year,
                SectionHeading: heading,
                VerbatimExcerpt: excerpt,
                ChunkSha256Hex: sha256Hex,
                FetchedAtUtc: fetchedAtUtc,
                SpontaneousReportingSignalOnly: false));
        }
    }

    /// <summary>
    /// Classifies PubMed publication-type labels into consensus <see cref="EvidenceTier"/> values while hard-rejecting isolated case reports and retractions.
    /// </summary>
    /// <param name="publicationTypes">Publication type descriptors from PubMed.</param>
    /// <param name="tier">Resolved <see cref="EvidenceTier"/> when accepted.</param>
    /// <returns><see langword="true"/> if the article belongs to an approved consensus tier and is not a case report or retraction; otherwise, <see langword="false"/>.</returns>
    public static bool TryClassifyConsensusPublicationTier(
        IReadOnlyList<string> publicationTypes,
        out EvidenceTier tier)
    {
        ArgumentNullException.ThrowIfNull(publicationTypes);
        tier = EvidenceTier.ClinicalReference;

        if (publicationTypes.Count == 0
            || publicationTypes.Any(static pubType => _blockedPublicationTypes.Contains(pubType.Trim())))
        {
            return false;
        }

        if (publicationTypes.Any(static pubType => _guidelinePublicationTypes.Contains(pubType.Trim())))
        {
            tier = EvidenceTier.PracticeGuideline;
            return true;
        }

        if (publicationTypes.Any(static pubType => _systematicReviewPublicationTypes.Contains(pubType.Trim())))
        {
            tier = EvidenceTier.SystematicReview;
            return true;
        }

        return false;
    }

    private Uri BuildEutilsUri(string endpointFileName, string queryParameters)
    {
        var queryBuilder = new StringBuilder(queryParameters);
        if (!string.IsNullOrWhiteSpace(_options.NcbiToolName))
        {
            queryBuilder.Append("&tool=");
            queryBuilder.Append(Uri.EscapeDataString(_options.NcbiToolName));
        }

        if (!string.IsNullOrWhiteSpace(_options.NcbiApiKey))
        {
            queryBuilder.Append("&api_key=");
            queryBuilder.Append(Uri.EscapeDataString(_options.NcbiApiKey));
        }

        return new Uri(_options.NcbiEutilsBaseUri, $"{endpointFileName}?{queryBuilder}");
    }

    private static async Task<XDocument> LoadSafeXmlAsync(byte[] payload, CancellationToken ct)
    {
        using var stream = new MemoryStream(payload, writable: false);
        var settings = new XmlReaderSettings
        {
            Async = true,
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersFromEntities = 1024,
            MaxCharactersInDocument = 2_000_000,
        };

        using var reader = XmlReader.Create(stream, settings);
        return await XDocument.LoadAsync(reader, LoadOptions.None, ct).ConfigureAwait(false);
    }

    private static int? ExtractPubMedArticleYear(XElement articleElement)
    {
        XElement? pubDate = articleElement.Descendants("PubDate").FirstOrDefault();
        if (pubDate is null)
        {
            return null;
        }

        string? yearValue = pubDate.Element("Year")?.Value ?? pubDate.Element("MedlineDate")?.Value;
        return TryExtractYear(yearValue);
    }

    private static string ExtractNbkIdentifier(XElement bookDoc)
    {
        string? attributeId = bookDoc.Attribute("id")?.Value;
        if (!string.IsNullOrWhiteSpace(attributeId) && attributeId.StartsWith("NBK", StringComparison.OrdinalIgnoreCase))
        {
            return attributeId.Trim().ToUpperInvariant();
        }

        string? accession = bookDoc
            .Descendants()
            .FirstOrDefault(static el => el.Name.LocalName is "book-part-id" or "ArticleId" && el.Value.StartsWith("NBK", StringComparison.OrdinalIgnoreCase))
            ?.Value;

        return string.IsNullOrWhiteSpace(accession) ? "NBK-STATPEARLS" : accession.Trim().ToUpperInvariant();
    }

    private static string? ReadJsonString(JsonElement obj, string propertyName) =>
        obj.TryGetProperty(propertyName, out JsonElement prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;

    private static string[] ReadJsonStringArray(JsonElement obj, string propertyName)
    {
        if (!obj.TryGetProperty(propertyName, out JsonElement prop) || prop.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        return prop.EnumerateArray()
            .Where(static el => el.ValueKind == JsonValueKind.String)
            .Select(static el => el.GetString()!)
            .Where(static val => !string.IsNullOrWhiteSpace(val))
            .ToArray();
    }

    private static int? TryExtractYear(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        Match match = YearRegex().Match(raw);
        return match.Success && int.TryParse(match.Value, NumberStyles.None, CultureInfo.InvariantCulture, out int year) && year is >= 1900 and <= 2100
            ? year
            : null;
    }

    private static bool MentionsPediatricPopulation(string query) =>
        PediatricTermRegex().IsMatch(query);

    [GeneratedRegex(@"\b(?:19|20)[0-9]{2}\b", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex YearRegex();

    [GeneratedRegex(@"\b(?:pediatric|paediatric|child|children|adolescent|youth|infant|neonate|neonatal)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex PediatricTermRegex();
}
