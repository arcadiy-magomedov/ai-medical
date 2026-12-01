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
/// Read-only connector for NLM MedlinePlus Connect (<c>connect.medlineplus.gov/service</c>),
/// resolving <see cref="LoincCode"/> (<c>2.16.840.1.113883.6.1</c>) and <see cref="RxCui"/> (<c>2.16.840.1.113883.6.88</c>)
/// identifiers via JSON or Atom 1.0 XML responses into SHA-256 provenance-hashed <see cref="EvidenceChunk"/> records.
/// </summary>
public sealed partial class MedlinePlusConnectClient : IBiomedicalEvidenceProvider
{
    /// <summary>
    /// HL7 OID for Logical Observation Identifiers Names and Codes (LOINC).
    /// </summary>
    public const string LoincCodeSystemOid = "2.16.840.1.113883.6.1";

    /// <summary>
    /// HL7 OID for RxNorm Concept Unique Identifiers (RxCUI).
    /// </summary>
    public const string RxNormCodeSystemOid = "2.16.840.1.113883.6.88";

    private const string ProviderId = "MedlinePlus";
    private static readonly XNamespace _atomNamespace = "http://www.w3.org/2005/Atom";

    private readonly GroundingHttpExecutor _httpExecutor;
    private readonly IOutboundPhiQueryFirewall _firewall;
    private readonly TimeProvider _timeProvider;
    private readonly GroundingConnectorOptions _options;

    /// <summary>
    /// Initializes a new instance of the <see cref="MedlinePlusConnectClient"/> class.
    /// </summary>
    /// <param name="httpClient">Configured read-only <see cref="HttpClient"/>.</param>
    /// <param name="firewall">Outbound PHI query firewall.</param>
    /// <param name="timeProvider">Deterministic clock source.</param>
    /// <param name="options">Optional connector configuration.</param>
    public MedlinePlusConnectClient(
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
    public EvidenceTier Tier => EvidenceTier.ConsensusMonograph;

    /// <summary>
    /// Queries MedlinePlus Connect directly for a validated <see cref="LoincCode"/> using <c>mainSearchCriteria.v.cs=2.16.840.1.113883.6.1</c>.
    /// </summary>
    /// <param name="loincCode">Target LOINC laboratory identifier.</param>
    /// <param name="maxChunks">Maximum <see cref="EvidenceChunk"/> excerpts to emit.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Provenance-hashed <see cref="EvidenceChunk"/> excerpts.</returns>
    public async Task<IReadOnlyList<EvidenceChunk>> SearchByLoincAsync(
        LoincCode loincCode,
        int maxChunks,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(loincCode);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(maxChunks, 0);

        return await FetchByCodeSystemAsync(
            codeSystemOid: LoincCodeSystemOid,
            codeValue: loincCode.Value,
            externalIdPrefix: "LOINC",
            maxChunks: maxChunks,
            ct: ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<EvidenceChunk>> SearchAsync(
        BiomedicalEvidenceQuery query,
        CancellationToken ct)
    {
        BiomedicalEvidenceQuery safeQuery = _firewall.EnforceAndNormalize(query);
        if (safeQuery.LoincCodes.Count == 0 && safeQuery.RxCuis.Count == 0)
        {
            return [];
        }

        var results = new List<EvidenceChunk>();

        foreach (LoincCode loincCode in safeQuery.LoincCodes)
        {
            if (results.Count >= safeQuery.MaxChunks)
            {
                break;
            }

            IReadOnlyList<EvidenceChunk> loincChunks = await FetchByCodeSystemAsync(
                codeSystemOid: LoincCodeSystemOid,
                codeValue: loincCode.Value,
                externalIdPrefix: "LOINC",
                maxChunks: safeQuery.MaxChunks - results.Count,
                ct: ct).ConfigureAwait(false);
            results.AddRange(loincChunks);
        }

        foreach (RxCui rxCui in safeQuery.RxCuis)
        {
            if (results.Count >= safeQuery.MaxChunks)
            {
                break;
            }

            IReadOnlyList<EvidenceChunk> rxChunks = await FetchByCodeSystemAsync(
                codeSystemOid: RxNormCodeSystemOid,
                codeValue: rxCui.Value,
                externalIdPrefix: "RxCUI",
                maxChunks: safeQuery.MaxChunks - results.Count,
                ct: ct).ConfigureAwait(false);
            results.AddRange(rxChunks);
        }

        return results;
    }

    private async Task<IReadOnlyList<EvidenceChunk>> FetchByCodeSystemAsync(
        string codeSystemOid,
        string codeValue,
        string externalIdPrefix,
        int maxChunks,
        CancellationToken ct)
    {
        Uri requestUri = BuildServiceUri(codeSystemOid, codeValue);
        byte[] payload = await _httpExecutor
            .GetBytesWithRetryAsync(requestUri, "application/json", ct)
            .ConfigureAwait(false);

        if (payload.Length == 0)
        {
            return [];
        }

        DateTimeOffset fetchedAtUtc = _timeProvider.GetUtcNow();
        string canonicalExternalId = $"{externalIdPrefix}:{codeValue}";

        IReadOnlyList<ParsedEntry> entries = LooksLikeXml(payload)
            ? await ParseAtomXmlEntriesAsync(payload, ct).ConfigureAwait(false)
            : ParseJsonEntries(payload);

        var chunks = new List<EvidenceChunk>();
        foreach (ParsedEntry entry in entries)
        {
            IReadOnlyList<string> excerpts = EvidenceProvenanceHasher.SplitIntoVerbatimExcerpts(entry.CleanSummaryText);
            int partNumber = 1;

            foreach (string excerpt in excerpts)
            {
                if (chunks.Count >= maxChunks)
                {
                    return chunks;
                }

                string heading = excerpts.Count == 1
                    ? entry.Title
                    : string.Create(CultureInfo.InvariantCulture, $"{entry.Title} (Part {partNumber})");
                string sha256Hex = EvidenceProvenanceHasher.ComputeSha256Hex(excerpt);

                chunks.Add(new EvidenceChunk(
                    ChunkId: EvidenceProvenanceHasher.CreateDeterministicChunkId(ProviderId, canonicalExternalId, heading, sha256Hex),
                    SourceId: EvidenceProvenanceHasher.CreateDeterministicSourceId(ProviderId, canonicalExternalId),
                    Tier: EvidenceTier.ConsensusMonograph,
                    Provider: ProviderId,
                    CanonicalExternalId: canonicalExternalId,
                    Title: entry.Title,
                    PublicationYear: entry.UpdatedYear,
                    SectionHeading: heading,
                    VerbatimExcerpt: excerpt,
                    ChunkSha256Hex: sha256Hex,
                    FetchedAtUtc: fetchedAtUtc,
                    SpontaneousReportingSignalOnly: false));

                partNumber++;
            }
        }

        return chunks;
    }

    private Uri BuildServiceUri(string codeSystemOid, string codeValue)
    {
        var builder = new UriBuilder(_options.MedlinePlusConnectUri)
        {
            Query = $"mainSearchCriteria.v.cs={Uri.EscapeDataString(codeSystemOid)}&mainSearchCriteria.v.c={Uri.EscapeDataString(codeValue)}&informationRecipient.languageCode.c=en&knowledgeResponseType=application/json",
        };
        return builder.Uri;
    }

    private static bool LooksLikeXml(ReadOnlySpan<byte> payload)
    {
        foreach (byte current in payload)
        {
            if (current is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n' or 0xEF or 0xBB or 0xBF)
            {
                continue;
            }

            return current == (byte)'<';
        }

        return false;
    }

    private static List<ParsedEntry> ParseJsonEntries(byte[] payload)
    {
        using var document = JsonDocument.Parse(payload);
        var entries = new List<ParsedEntry>();

        if (!document.RootElement.TryGetProperty("feed", out JsonElement feed)
            || feed.ValueKind != JsonValueKind.Object)
        {
            return entries;
        }

        int? feedUpdatedYear = TryParseYear(ExtractMedlineJsonString(feed, "updated"));
        if (!feed.TryGetProperty("entry", out JsonElement entryArray)
            || entryArray.ValueKind != JsonValueKind.Array)
        {
            return entries;
        }

        foreach (JsonElement entry in entryArray.EnumerateArray())
        {
            string? title = ExtractMedlineJsonString(entry, "title");
            string? rawSummary = ExtractMedlineJsonString(entry, "summary");
            int? updatedYear = TryParseYear(ExtractMedlineJsonString(entry, "updated")) ?? feedUpdatedYear;

            if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(rawSummary))
            {
                continue;
            }

            string cleanSummary = StripHtmlToPlainText(rawSummary);
            if (!string.IsNullOrWhiteSpace(cleanSummary))
            {
                entries.Add(new ParsedEntry(
                    Title: StripHtmlToPlainText(title),
                    CleanSummaryText: cleanSummary,
                    UpdatedYear: updatedYear));
            }
        }

        return entries;
    }

    private static async Task<IReadOnlyList<ParsedEntry>> ParseAtomXmlEntriesAsync(
        byte[] payload,
        CancellationToken ct)
    {
        using var memoryStream = new MemoryStream(payload, writable: false);
        var readerSettings = new XmlReaderSettings
        {
            Async = true,
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersFromEntities = 1024,
            MaxCharactersInDocument = 2_000_000,
        };

        using var xmlReader = XmlReader.Create(memoryStream, readerSettings);
        XDocument document = await XDocument.LoadAsync(xmlReader, LoadOptions.None, ct).ConfigureAwait(false);
        XElement? root = document.Root;
        if (root is null)
        {
            return [];
        }

        int? feedYear = TryParseYear(GetAtomElementValue(root, "updated"));
        var entries = new List<ParsedEntry>();

        foreach (XElement entryElement in EnumerateAtomEntries(root))
        {
            string? title = GetAtomElementValue(entryElement, "title");
            string? summary = GetAtomElementValue(entryElement, "summary") ?? GetAtomElementValue(entryElement, "content");
            int? entryYear = TryParseYear(GetAtomElementValue(entryElement, "updated")) ?? feedYear;

            if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(summary))
            {
                continue;
            }

            string cleanSummary = StripHtmlToPlainText(summary);
            if (!string.IsNullOrWhiteSpace(cleanSummary))
            {
                entries.Add(new ParsedEntry(
                    Title: StripHtmlToPlainText(title),
                    CleanSummaryText: cleanSummary,
                    UpdatedYear: entryYear));
            }
        }

        return entries;
    }

    private static IEnumerable<XElement> EnumerateAtomEntries(XElement root)
    {
        IEnumerable<XElement> namespaced = root.Elements(_atomNamespace + "entry");
        return namespaced.Any()
            ? namespaced
            : root.Elements().Where(static elem => string.Equals(elem.Name.LocalName, "entry", StringComparison.Ordinal));
    }

    private static string? GetAtomElementValue(XElement parent, string localName)
    {
        XElement? element = parent.Element(_atomNamespace + localName)
            ?? parent.Elements().FirstOrDefault(candidate => string.Equals(candidate.Name.LocalName, localName, StringComparison.Ordinal));
        return element?.Value;
    }

    private static string? ExtractMedlineJsonString(JsonElement parent, string propertyName)
    {
        if (!parent.TryGetProperty(propertyName, out JsonElement prop))
        {
            return null;
        }

        if (prop.ValueKind == JsonValueKind.String)
        {
            return prop.GetString();
        }

        if (prop.ValueKind == JsonValueKind.Object && prop.TryGetProperty("_value", out JsonElement inner) && inner.ValueKind == JsonValueKind.String)
        {
            return inner.GetString();
        }

        return null;
    }

    private static string StripHtmlToPlainText(string rawHtml)
    {
        string withBlockSpaces = HtmlBlockBreakRegex().Replace(rawHtml, " ");
        string withoutTags = HtmlTagRegex().Replace(withBlockSpaces, string.Empty);
        string decoded = WebUtility.HtmlDecode(withoutTags);
        return EvidenceProvenanceHasher.NormalizeVerbatimText(decoded);
    }

    private static int? TryParseYear(string? rawTimestamp)
    {
        if (string.IsNullOrWhiteSpace(rawTimestamp))
        {
            return null;
        }

        Match match = FourDigitYearRegex().Match(rawTimestamp);
        if (match.Success && int.TryParse(match.Value, NumberStyles.None, CultureInfo.InvariantCulture, out int year) && year is >= 1900 and <= 2100)
        {
            return year;
        }

        return null;
    }

    [GeneratedRegex(@"</?(?:p|div|li|ul|ol|br|tr|td|th|h[1-6])\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex HtmlBlockBreakRegex();

    [GeneratedRegex(@"<[^>]+>", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex HtmlTagRegex();

    [GeneratedRegex(@"\b(?:19|20)[0-9]{2}\b", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex FourDigitYearRegex();

    private sealed record ParsedEntry(string Title, string CleanSummaryText, int? UpdatedYear);
}
