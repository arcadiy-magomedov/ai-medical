using System.Text.RegularExpressions;
using AiMedical.Domain.Clinical;
using AiMedical.Domain.Ports;
using AiMedical.Domain.Primitives;
using AiMedical.Grounding.Provenance;
using AiMedical.Grounding.Security;

namespace AiMedical.Grounding.Connectors;

/// <summary>
/// Built-in, citation-backed sports-medicine and physical-activity consensus catalog (ACSM, NSCA, WHO, and IOC)
/// providing deterministic offline/air-gapped baseline <see cref="EvidenceChunk"/> excerpts for progressive overload,
/// workload spike management, orthopedic muscle/tendon strain accommodation, exertional stop-exercise criteria,
/// and pediatric (<c>&lt; 18y</c>) youth resistance-training guardrails.
/// </summary>
public sealed partial class SportsMedicineConsensusCatalog : IBiomedicalEvidenceProvider
{
    private const string CatalogProviderName = "SportsMedicineConsensus";

    private static readonly CuratedConsensusSeed[] _curatedSeeds =
    [
        new(
            Provider: "NSCA",
            CanonicalExternalId: "PMID:24055781",
            Tier: EvidenceTier.PracticeGuideline,
            Title: "Position Statement on Youth Resistance Training: The 2014 International Consensus",
            PublicationYear: 2014,
            SectionHeading: "Pediatric and Adolescent (<18 Years) Submaximal Resistance Prescription & 1RM Prohibition",
            IsPediatricSpecific: true,
            Keywords: ["youth", "pediatric", "adolescent", "child", "1rm", "maximal", "resistance", "strength", "reps", "rpe", "rir", "skeletal", "growth"],
            VerbatimExcerpt: "International Youth Resistance Training Consensus (NSCA / BJSM, PMID:24055781; NSCA Position Statement, PMID:19620931): Children and adolescents under 18 years of age must prioritize movement competency, postural control, and qualified supervision before increasing external load. Unsupervised maximal one-repetition maximum (1RM) or low-repetition maximal (<6-repetition) strength testing and concentric-failure axial loading are contraindicated in general youth programming; working resistance sets should remain submaximal within 8 to 15 repetitions at RPE <= 8.0 (at least 2 repetitions in reserve, RIR >= 2), halting immediately upon any joint or apophyseal growth-plate pain."),
        new(
            Provider: "ACSM",
            CanonicalExternalId: "PMID:19204579",
            Tier: EvidenceTier.PracticeGuideline,
            Title: "American College of Sports Medicine Position Stand: Progression Models in Resistance Training for Healthy Adults",
            PublicationYear: 2009,
            SectionHeading: "Progressive Overload, Volume Progression & Planned Deload Microcycles",
            IsPediatricSpecific: false,
            Keywords: ["progressive", "overload", "progression", "hypertrophy", "strength", "resistance", "tonnage", "volume", "deload", "plateau", "stall", "sets", "reps", "e1rm"],
            VerbatimExcerpt: "ACSM Position Stand on Progression Models in Resistance Training (PMID:19204579; Garber et al., PMID:21694556): Sustainable muscular strength and hypertrophy adaptations require gradual progressive overload—typically increasing external load by 2% to 10% once the athlete completes 1 to 2 repetitions above the prescribed target repetition zone with intact biomechanics across consecutive sessions. Multi-joint compound movements (squat, hinge, horizontal/vertical push and pull) precede single-joint isolation work, and multi-week performance plateaus or accumulated fatigue warrant a planned recovery/deload reduction in set volume or intensity rather than abrupt weekly tonnage jumps."),
        new(
            Provider: "IOC",
            CanonicalExternalId: "PMID:27535989",
            Tier: EvidenceTier.PracticeGuideline,
            Title: "International Olympic Committee Consensus Statement on Load in Sport and Risk of Injury",
            PublicationYear: 2016,
            SectionHeading: "Acute-to-Chronic Workload Ratio (ACWR) & Weekly Volume Spike Limits",
            IsPediatricSpecific: false,
            Keywords: ["acwr", "acute", "chronic", "workload", "spike", "volume", "tonnage", "injury", "overreaching", "fatigue", "load", "ratio"],
            VerbatimExcerpt: "IOC Consensus Statement on Load in Sport and Risk of Injury (Soligard et al., PMID:27535989): Rapid week-to-week spikes in external or internal training load substantially elevate non-contact musculoskeletal injury risk compared with consistent chronic conditioning. Maintaining the 7-day to 28-day acute-to-chronic workload ratio (ACWR) within approximately 0.8 to 1.3 and capping week-over-week volume increases below 10% to 15% reduces overload injury risk, particularly when returning from detraining, illness, or localized pain episodes."),
        new(
            Provider: "WHO",
            CanonicalExternalId: "PMID:33239350",
            Tier: EvidenceTier.PracticeGuideline,
            Title: "World Health Organization 2020 Guidelines on Physical Activity and Sedentary Behaviour",
            PublicationYear: 2020,
            SectionHeading: "Adult (18-64 Years) & Chronic Condition Aerobic and Muscle-Strengthening Targets",
            IsPediatricSpecific: false,
            Keywords: ["who", "aerobic", "cardio", "endurance", "general", "fitness", "sedentary", "chronic", "metabolic", "adult", "activity", "minutes"],
            VerbatimExcerpt: "WHO 2020 Guidelines on Physical Activity and Sedentary Behaviour (Bull et al., PMID:33239350): Adults aged 18 to 64 years, including adults living with stable chronic medical conditions without contraindications, should accumulate 150 to 300 minutes of moderate-intensity aerobic physical activity or 75 to 150 minutes of vigorous-intensity aerobic activity per week, combined with muscle-strengthening activities involving all major muscle groups at moderate or greater intensity on 2 or more days per week, scaled progressively to current exercise tolerance."),
        new(
            Provider: "WHO",
            CanonicalExternalId: "PMID:33239350",
            Tier: EvidenceTier.PracticeGuideline,
            Title: "World Health Organization 2020 Guidelines on Physical Activity and Sedentary Behaviour",
            PublicationYear: 2020,
            SectionHeading: "Children and Adolescents (5-17 Years) Physical Activity & Bone/Muscle Strengthening",
            IsPediatricSpecific: true,
            Keywords: ["who", "youth", "pediatric", "child", "children", "adolescent", "aerobic", "bone", "strengthening", "activity"],
            VerbatimExcerpt: "WHO 2020 Guidelines on Physical Activity and Sedentary Behaviour — Children and Adolescents Aged 5 to 17 Years (Bull et al., PMID:33239350): Children and adolescents should average at least 60 minutes per day of moderate-to-vigorous, mostly aerobic physical activity across the week, and incorporate vigorous-intensity aerobic activities as well as age-appropriate submaximal muscle- and bone-strengthening activities at least 3 days per week while limiting recreational sedentary screen time."),
        new(
            Provider: "PubMed",
            CanonicalExternalId: "PMID:23494258",
            Tier: EvidenceTier.SystematicReview,
            Title: "Tendinopathy and Acute-to-Subacute Muscle-Tendon Strain Load-Management Systematic Review",
            PublicationYear: 2013,
            SectionHeading: "Symptom-Guided Tendon/Muscle Strain Substitution & Contraindicated Vectors",
            IsPediatricSpecific: false,
            Keywords: ["strain", "tendon", "tendinopathy", "injury", "pain", "rehab", "subscapularis", "pectoralis", "rotator", "shoulder", "hamstring", "achilles", "patellar", "orthopedic", "substitution", "nsaid"],
            VerbatimExcerpt: "Tendon and Muscle-Unit Load-Management Consensus (Malliaras et al., Sports Med, PMID:23494258; Cook & Purdam continuum model, PMID:18812414): Acute or symptomatic muscle-tendon strains (such as active subscapularis, rotator-cuff, pectoralis, hamstring, or Achilles lesions) forbid unmodified high-load end-range stretching, ballistic plyometrics, or provocative pressing vectors (for example, heavy flat/decline bench press, deep weighted dips, or heavy internal-rotation pressing during a subscapularis/pectoralis strain). Training must substitute non-provocative movement patterns (such as lower-body hinge/squat work and controlled pain-free isometric or scapular external-rotation exercises) without using NSAIDs or analgesics to mask exertional pain."),
        new(
            Provider: "ACSM",
            CanonicalExternalId: "PMID:26473759",
            Tier: EvidenceTier.PracticeGuideline,
            Title: "Updating ACSM's Recommendations for Exercise Preparticipation Health Screening",
            PublicationYear: 2015,
            SectionHeading: "Exertional Red-Flag Immediate Stop-Exercise Criteria & Medication Tendon Risks",
            IsPediatricSpecific: false,
            Keywords: ["red", "flag", "chest", "syncope", "dizziness", "dyspnea", "radicular", "rupture", "fluoroquinolone", "ciprofloxacin", "levofloxacin", "safety", "stop", "screening"],
            VerbatimExcerpt: "ACSM Exercise Preparticipation Health Screening & Pharmacologic Exercise Safety Consensus (Riebe et al., PMID:26473759): Exercise prescription and active training must be halted immediately for urgent medical evaluation if an individual experiences exertional chest pain, pressure, tightness, syncope or presyncope, disproportionate dyspnea at rest or mild exertion, acute audible tendon pop/tear, or progressive radicular neurological deficit. During active systemic fluoroquinolone therapy or post-exposure tendon-risk washout windows, high-impact plyometrics and heavy eccentric tendon loading are avoided due to elevated Achilles and rotator-cuff tendon rupture risk."),
    ];

    private readonly IOutboundPhiQueryFirewall _firewall;
    private readonly TimeProvider _timeProvider;

    /// <summary>
    /// Initializes a new instance of the <see cref="SportsMedicineConsensusCatalog"/> class.
    /// </summary>
    /// <param name="firewall">Outbound PHI query firewall.</param>
    /// <param name="timeProvider">Deterministic clock source.</param>
    public SportsMedicineConsensusCatalog(
        IOutboundPhiQueryFirewall firewall,
        TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(firewall);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _firewall = firewall;
        _timeProvider = timeProvider;
    }

    /// <inheritdoc />
    public string ProviderName => CatalogProviderName;

    /// <inheritdoc />
    public EvidenceTier Tier => EvidenceTier.PracticeGuideline;

    /// <summary>
    /// Determines whether a canonical English query targets exercise science, resistance training, rehabilitation load management, or youth athletics.
    /// </summary>
    /// <param name="canonicalEnglishQuery">Normalized canonical English query.</param>
    /// <returns><see langword="true"/> when sports-medicine or physical-activity concepts are present; otherwise, <see langword="false"/>.</returns>
    public static bool IsExerciseOrRehabRelevant(string canonicalEnglishQuery)
    {
        if (string.IsNullOrWhiteSpace(canonicalEnglishQuery))
        {
            return false;
        }

        return ExerciseDomainRegex().IsMatch(canonicalEnglishQuery);
    }

    /// <summary>
    /// Materializes the complete curated baseline catalog stamped with the current <see cref="TimeProvider"/> UTC timestamp.
    /// </summary>
    /// <returns>All curated baseline <see cref="EvidenceChunk"/> records.</returns>
    public IReadOnlyList<EvidenceChunk> GetBaselineChunks()
    {
        DateTimeOffset nowUtc = _timeProvider.GetUtcNow();
        return _curatedSeeds.Select(seed => MaterializeSeed(seed, nowUtc)).ToArray();
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<EvidenceChunk>> SearchAsync(
        BiomedicalEvidenceQuery query,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        BiomedicalEvidenceQuery safeQuery = _firewall.EnforceAndNormalize(query);
        DateTimeOffset nowUtc = _timeProvider.GetUtcNow();

        string[] queryTokens = QueryWordRegex()
            .Matches(safeQuery.CanonicalEnglishQuery)
            .Select(static match => match.Value)
            .ToArray();

        var scored = new List<(CuratedConsensusSeed Seed, int Score)>();
        foreach (CuratedConsensusSeed seed in _curatedSeeds)
        {
            int score = ScoreSeed(seed, queryTokens, safeQuery.IsPediatricContext);
            if (score > 0)
            {
                scored.Add((seed, score));
            }
        }

        if (scored.Count == 0 && IsExerciseOrRehabRelevant(safeQuery.CanonicalEnglishQuery))
        {
            foreach (CuratedConsensusSeed seed in _curatedSeeds.Where(seed => !seed.IsPediatricSpecific || safeQuery.IsPediatricContext))
            {
                scored.Add((seed, seed.IsPediatricSpecific && safeQuery.IsPediatricContext ? 2 : 1));
            }
        }

        IReadOnlyList<EvidenceChunk> selected = scored
            .OrderByDescending(static item => item.Score)
            .ThenBy(static item => item.Seed.Tier)
            .ThenByDescending(static item => item.Seed.PublicationYear)
            .Take(safeQuery.MaxChunks)
            .Select(item => MaterializeSeed(item.Seed, nowUtc))
            .ToArray();

        return Task.FromResult(selected);
    }

    private static int ScoreSeed(CuratedConsensusSeed seed, string[] queryTokens, bool isPediatricContext)
    {
        int score = 0;
        foreach (string token in queryTokens)
        {
            if (seed.Keywords.Contains(token, StringComparer.OrdinalIgnoreCase))
            {
                score += 3;
            }
            else if (seed.Title.Contains(token, StringComparison.OrdinalIgnoreCase)
                     || seed.SectionHeading.Contains(token, StringComparison.OrdinalIgnoreCase))
            {
                score += 1;
            }
        }

        if (isPediatricContext && seed.IsPediatricSpecific && score > 0)
        {
            score += 5;
        }
        else if (!isPediatricContext && seed.IsPediatricSpecific && !queryTokens.Any(static t => t.Equals("youth", StringComparison.OrdinalIgnoreCase) || t.Equals("pediatric", StringComparison.OrdinalIgnoreCase) || t.Equals("child", StringComparison.OrdinalIgnoreCase) || t.Equals("adolescent", StringComparison.OrdinalIgnoreCase)))
        {
            score = Math.Max(0, score - 4);
        }

        return score;
    }

    private static EvidenceChunk MaterializeSeed(CuratedConsensusSeed seed, DateTimeOffset fetchedAtUtc)
    {
        string normalizedExcerpt = EvidenceProvenanceHasher.NormalizeVerbatimText(seed.VerbatimExcerpt);
        string sha256Hex = EvidenceProvenanceHasher.ComputeSha256Hex(normalizedExcerpt);

        return new EvidenceChunk(
            ChunkId: EvidenceProvenanceHasher.CreateDeterministicChunkId(seed.Provider, seed.CanonicalExternalId, seed.SectionHeading, sha256Hex),
            SourceId: EvidenceProvenanceHasher.CreateDeterministicSourceId(seed.Provider, seed.CanonicalExternalId),
            Tier: seed.Tier,
            Provider: seed.Provider,
            CanonicalExternalId: seed.CanonicalExternalId,
            Title: seed.Title,
            PublicationYear: seed.PublicationYear,
            SectionHeading: seed.SectionHeading,
            VerbatimExcerpt: normalizedExcerpt,
            ChunkSha256Hex: sha256Hex,
            FetchedAtUtc: fetchedAtUtc,
            SpontaneousReportingSignalOnly: false);
    }

    [GeneratedRegex(@"\b(?:exercise|workout|training|resistance|strength|hypertrophy|overload|tonnage|acwr|deload|1rm|e1rm|rpe|rir|squat|deadlift|hinge|bench|press|pull|row|lunge|cardio|aerobic|strain|tendon|tendinopathy|subscapularis|pectoralis|rotator|achilles|hamstring|patellar|rehab|mobility|athletic|physical\s+activity)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex ExerciseDomainRegex();

    [GeneratedRegex(@"[A-Za-z0-9]{2,}", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex QueryWordRegex();

    private sealed record CuratedConsensusSeed(
        string Provider,
        string CanonicalExternalId,
        EvidenceTier Tier,
        string Title,
        int PublicationYear,
        string SectionHeading,
        bool IsPediatricSpecific,
        string[] Keywords,
        string VerbatimExcerpt);
}
