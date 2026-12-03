using System.Globalization;
using System.Text;
using AiMedical.Domain.Clinical;
using AiMedical.Domain.Primitives;

namespace AiMedical.Storage.Pdf;

/// <summary>
/// Evaluates the deterministic 5-branch PDF Name + Date-of-Birth identity guard (ADR-003, ADR-007 &amp; ADR-010),
/// enforcing the Hard DOB Mismatch Block so a document with a conflicting <see cref="DateOnly"/> can never be imported
/// into the active patient profile.
/// </summary>
public static class PdfPatientIdentityEvaluator
{
    private const decimal HouseholdDobAndNameMatchThreshold = 0.85m;
    private const decimal HouseholdStrongNameOnlyThreshold = 0.92m;

    private static readonly HashSet<string> _ignoredHonorificTokens = new(StringComparer.Ordinal)
    {
        "pan", "pani", "slečna", "slecna", "dite", "pacient", "pacientka",
        "mudr", "mvdr", "mdr", "ing", "mgr", "bc", "judr", "phdr", "rndr", "prof", "doc", "csc", "phd",
        "mr", "mrs", "ms", "miss", "dr", "patient",
        "г-н", "г-жа", "гр",
    };

    private static readonly Dictionary<char, string> _cyrillicTransliteration = new()
    {
        ['а'] = "a",
        ['б'] = "b",
        ['в'] = "v",
        ['г'] = "g",
        ['д'] = "d",
        ['е'] = "e",
        ['ё'] = "e",
        ['ж'] = "zh",
        ['з'] = "z",
        ['и'] = "i",
        ['й'] = "i",
        ['к'] = "k",
        ['л'] = "l",
        ['м'] = "m",
        ['н'] = "n",
        ['о'] = "o",
        ['п'] = "p",
        ['р'] = "r",
        ['с'] = "s",
        ['т'] = "t",
        ['у'] = "u",
        ['ф'] = "f",
        ['х'] = "kh",
        ['ц'] = "ts",
        ['ч'] = "ch",
        ['ш'] = "sh",
        ['щ'] = "shch",
        ['ъ'] = string.Empty,
        ['ы'] = "y",
        ['ь'] = string.Empty,
        ['э'] = "e",
        ['ю'] = "iu",
        ['я'] = "ia",
    };

    /// <summary>
    /// Evaluates extracted document header identity fields against <paramref name="activePatient"/> and <paramref name="householdPatients"/>
    /// across the 5 canonical ADR-007 decision branches.
    /// </summary>
    /// <param name="activePatient">Patient bound to the Topic where the upload arrived.</param>
    /// <param name="householdPatients">All household patient profiles under the user's vault.</param>
    /// <param name="extractedHeaderName">Optional patient name extracted from the PDF header.</param>
    /// <param name="extractedHeaderDateOfBirth">Optional DateOfBirth extracted from the PDF header (or decoded from a redacted national ID).</param>
    /// <returns>A validated <see cref="DocumentIdentityCheckResult"/> honoring the Hard DOB Mismatch Block.</returns>
    public static DocumentIdentityCheckResult Evaluate(
        PatientProfile activePatient,
        IReadOnlyList<PatientProfile> householdPatients,
        string? extractedHeaderName,
        DateOnly? extractedHeaderDateOfBirth)
    {
        ArgumentNullException.ThrowIfNull(activePatient);
        ArgumentNullException.ThrowIfNull(householdPatients);

        string? normalizedExtractedName = string.IsNullOrWhiteSpace(extractedHeaderName)
            ? null
            : extractedHeaderName.Trim();

        decimal? activeNameScore = normalizedExtractedName is not null
            ? ComputeBestPatientNameSimilarity(normalizedExtractedName, activePatient)
            : null;

        bool isSingleSelfHousehold = activePatient.Relationship == PatientRelationship.Self
            && !householdPatients.Any(p => !p.IsArchived && p.PatientId != activePatient.PatientId);

        if (extractedHeaderDateOfBirth is DateOnly docDob)
        {
            if (!activePatient.IsDemographicsConfirmed)
            {
                return EvaluateUnconfirmedPatientDobBranch(activePatient, householdPatients, normalizedExtractedName, docDob, activeNameScore, isSingleSelfHousehold);
            }

            return docDob == activePatient.DateOfBirth
                ? EvaluateMatchingDobBranch(activePatient, householdPatients, normalizedExtractedName, docDob, activeNameScore, isSingleSelfHousehold)
                : EvaluateConflictingDobBranch(activePatient, householdPatients, normalizedExtractedName, docDob, activeNameScore);
        }

        return EvaluateMissingDobBranch(activePatient, householdPatients, normalizedExtractedName, activeNameScore, isSingleSelfHousehold);
    }

    private static DocumentIdentityCheckResult EvaluateUnconfirmedPatientDobBranch(
        PatientProfile activePatient,
        IReadOnlyList<PatientProfile> householdPatients,
        string? normalizedExtractedName,
        DateOnly docDob,
        decimal? activeNameScore,
        bool isSingleSelfHousehold)
    {
        PatientProfile? matchedHouseholdMember = FindMatchingHouseholdMember(
            activePatient.PatientId,
            householdPatients,
            normalizedExtractedName,
            docDob);

        if (matchedHouseholdMember is not null)
        {
            return DocumentIdentityCheckResult.CreateHouseholdMemberMismatch(
                activePatientId: activePatient.PatientId,
                activePatientDateOfBirth: activePatient.DateOfBirth,
                suggestedHouseholdPatientId: matchedHouseholdMember.PatientId,
                extractedHeaderName: normalizedExtractedName,
                extractedHeaderDateOfBirth: docDob,
                nameSimilarityScore: activeNameScore,
                isActivePatientDemographicsConfirmed: false);
        }

        if (!isSingleSelfHousehold
            && normalizedExtractedName is not null
            && (activeNameScore ?? 0m) < DocumentIdentityCheckResult.VerifiedNameSimilarityThreshold)
        {
            return DocumentIdentityCheckResult.CreateUnknownPersonDobMismatch(
                activePatientId: activePatient.PatientId,
                activePatientDateOfBirth: activePatient.DateOfBirth,
                extractedHeaderName: normalizedExtractedName,
                conflictingDateOfBirth: docDob,
                nameSimilarityScore: activeNameScore,
                isActivePatientDemographicsConfirmed: false);
        }

        return DocumentIdentityCheckResult.CreateVerifiedUnconfirmedPatientAdoption(
            activePatientId: activePatient.PatientId,
            placeholderDateOfBirth: activePatient.DateOfBirth,
            extractedHeaderName: normalizedExtractedName,
            extractedDateOfBirth: docDob,
            nameSimilarityScore: activeNameScore);
    }

    private static DocumentIdentityCheckResult EvaluateMatchingDobBranch(
        PatientProfile activePatient,
        IReadOnlyList<PatientProfile> householdPatients,
        string? normalizedExtractedName,
        DateOnly docDob,
        decimal? activeNameScore,
        bool isSingleSelfHousehold)
    {
        if (normalizedExtractedName is not null
            && activeNameScore is decimal score
            && score >= DocumentIdentityCheckResult.VerifiedNameSimilarityThreshold)
        {
            return DocumentIdentityCheckResult.CreateVerifiedMatch(
                activePatientId: activePatient.PatientId,
                dateOfBirth: docDob,
                extractedHeaderName: normalizedExtractedName,
                nameSimilarityScore: score);
        }

        PatientProfile? sameDobSibling = FindMatchingHouseholdMember(
            activePatient.PatientId,
            householdPatients,
            normalizedExtractedName,
            docDob);
        if (sameDobSibling is not null)
        {
            return DocumentIdentityCheckResult.CreateHouseholdMemberMismatch(
                activePatientId: activePatient.PatientId,
                activePatientDateOfBirth: activePatient.DateOfBirth,
                suggestedHouseholdPatientId: sameDobSibling.PatientId,
                extractedHeaderName: normalizedExtractedName,
                extractedHeaderDateOfBirth: docDob,
                nameSimilarityScore: activeNameScore);
        }

        if (isSingleSelfHousehold)
        {
            return DocumentIdentityCheckResult.CreateVerifiedSinglePatientHouseholdMatch(
                activePatientId: activePatient.PatientId,
                activePatientDateOfBirth: docDob,
                extractedHeaderName: normalizedExtractedName,
                extractedDateOfBirth: docDob,
                nameSimilarityScore: activeNameScore,
                isActivePatientDemographicsConfirmed: true);
        }

        return DocumentIdentityCheckResult.CreateSameDobNameVariant(
            activePatientId: activePatient.PatientId,
            matchingDateOfBirth: docDob,
            extractedHeaderName: normalizedExtractedName,
            nameSimilarityScore: activeNameScore ?? 0m);
    }

    private static DocumentIdentityCheckResult EvaluateConflictingDobBranch(
        PatientProfile activePatient,
        IReadOnlyList<PatientProfile> householdPatients,
        string? normalizedExtractedName,
        DateOnly conflictingDob,
        decimal? activeNameScore)
    {
        PatientProfile? matchedHouseholdMember = FindMatchingHouseholdMember(
            activePatient.PatientId,
            householdPatients,
            normalizedExtractedName,
            conflictingDob);

        if (matchedHouseholdMember is not null)
        {
            return DocumentIdentityCheckResult.CreateHouseholdMemberMismatch(
                activePatientId: activePatient.PatientId,
                activePatientDateOfBirth: activePatient.DateOfBirth,
                suggestedHouseholdPatientId: matchedHouseholdMember.PatientId,
                extractedHeaderName: normalizedExtractedName,
                extractedHeaderDateOfBirth: conflictingDob,
                nameSimilarityScore: activeNameScore);
        }

        return DocumentIdentityCheckResult.CreateUnknownPersonDobMismatch(
            activePatientId: activePatient.PatientId,
            activePatientDateOfBirth: activePatient.DateOfBirth,
            extractedHeaderName: normalizedExtractedName,
            conflictingDateOfBirth: conflictingDob,
            nameSimilarityScore: activeNameScore);
    }

    private static DocumentIdentityCheckResult EvaluateMissingDobBranch(
        PatientProfile activePatient,
        IReadOnlyList<PatientProfile> householdPatients,
        string? normalizedExtractedName,
        decimal? activeNameScore,
        bool isSingleSelfHousehold)
    {
        if (normalizedExtractedName is not null && (activeNameScore ?? 0m) < 0.75m)
        {
            PatientProfile? nameMatchedMember = FindMatchingHouseholdMember(
                activePatient.PatientId,
                householdPatients,
                normalizedExtractedName,
                extractedDob: null);
            if (nameMatchedMember is not null)
            {
                return DocumentIdentityCheckResult.CreateHouseholdMemberMismatch(
                    activePatientId: activePatient.PatientId,
                    activePatientDateOfBirth: activePatient.DateOfBirth,
                    suggestedHouseholdPatientId: nameMatchedMember.PatientId,
                    extractedHeaderName: normalizedExtractedName,
                    extractedHeaderDateOfBirth: null,
                    nameSimilarityScore: activeNameScore,
                    isActivePatientDemographicsConfirmed: activePatient.IsDemographicsConfirmed);
            }
        }

        if (isSingleSelfHousehold)
        {
            return DocumentIdentityCheckResult.CreateVerifiedSinglePatientHouseholdMatch(
                activePatientId: activePatient.PatientId,
                activePatientDateOfBirth: activePatient.DateOfBirth,
                extractedHeaderName: normalizedExtractedName,
                extractedDateOfBirth: null,
                nameSimilarityScore: activeNameScore,
                isActivePatientDemographicsConfirmed: activePatient.IsDemographicsConfirmed);
        }

        if (normalizedExtractedName is null)
        {
            return DocumentIdentityCheckResult.CreateMissingHeaderIdentity(
                activePatientId: activePatient.PatientId,
                activePatientDateOfBirth: activePatient.DateOfBirth);
        }

        return new DocumentIdentityCheckResult(
            branch: DocumentIdentityBranch.MissingHeaderIdentity,
            verificationState: DocumentVerificationState.Quarantine,
            activePatientId: activePatient.PatientId,
            activePatientDateOfBirth: activePatient.DateOfBirth,
            extractedHeaderName: normalizedExtractedName,
            extractedHeaderDateOfBirth: null,
            nameSimilarityScore: activeNameScore,
            suggestedHouseholdPatientId: null,
            allowedActions:
            [
                DocumentResolutionAction.ConfirmMissingHeaderForActivePatient,
                DocumentResolutionAction.RouteToMatchingDependantTopic,
                DocumentResolutionAction.CreateNewDependantProfile,
                DocumentResolutionAction.DiscardUpload,
            ],
            isActivePatientDemographicsConfirmed: activePatient.IsDemographicsConfirmed);
    }

    /// <summary>
    /// Computes normalized order-independent multilingual name similarity in <c>[0.0m, 1.0m]</c> across Latin/Czech diacritics and Cyrillic transliteration.
    /// </summary>
    /// <param name="candidateName">Candidate name extracted from a document.</param>
    /// <param name="referenceName">Reference patient legal name or verified alias.</param>
    /// <returns>Deterministic similarity score in <c>[0.0m, 1.0m]</c>.</returns>
    public static decimal ComputeNameSimilarity(string candidateName, string referenceName)
    {
        if (string.IsNullOrWhiteSpace(candidateName) || string.IsNullOrWhiteSpace(referenceName))
        {
            return 0m;
        }

        List<string> candidateTokens = TokenizeAndCanonicalizeName(candidateName);
        List<string> referenceTokens = TokenizeAndCanonicalizeName(referenceName);

        if (candidateTokens.Count == 0 || referenceTokens.Count == 0)
        {
            return 0m;
        }

        List<string> shorter = candidateTokens.Count <= referenceTokens.Count ? candidateTokens : referenceTokens;
        List<string> longer = candidateTokens.Count <= referenceTokens.Count ? referenceTokens : candidateTokens;

        bool[] usedLonger = new bool[longer.Count];
        decimal sumSimilarity = 0m;

        foreach (string shortToken in shorter)
        {
            int bestIdx = -1;
            decimal bestScore = -1m;
            for (int i = 0; i < longer.Count; i++)
            {
                if (usedLonger[i])
                {
                    continue;
                }

                decimal sim = ComputeTokenSimilarity(shortToken, longer[i]);
                if (sim > bestScore)
                {
                    bestScore = sim;
                    bestIdx = i;
                }
            }

            if (bestIdx >= 0)
            {
                usedLonger[bestIdx] = true;
                sumSimilarity += bestScore;
            }
        }

        decimal coverage = sumSimilarity / shorter.Count;
        // Apply small penalty only when one name is single-token vs multi-token without patronymic pattern
        if (shorter.Count == 1 && longer.Count >= 2)
        {
            coverage *= 0.85m;
        }

        return Math.Round(Math.Clamp(coverage, 0m, 1m), 4, MidpointRounding.AwayFromZero);
    }

    /// <summary>
    /// Canonicalizes a multilingual personal name into sorted, ASCII-folded, honorific-stripped lowercase Latin tokens.
    /// </summary>
    /// <param name="rawName">Raw personal name string.</param>
    /// <returns>Canonicalized name tokens.</returns>
    public static IReadOnlyList<string> CanonicalizeNameTokens(string rawName)
    {
        ArgumentNullException.ThrowIfNull(rawName);
        return TokenizeAndCanonicalizeName(rawName);
    }

    private static decimal ComputeBestPatientNameSimilarity(string extractedName, PatientProfile patient)
    {
        decimal best = ComputeNameSimilarity(extractedName, patient.LegalFullName);
        decimal displayScore = ComputeNameSimilarity(extractedName, patient.DisplayName);
        if (displayScore > best)
        {
            best = displayScore;
        }

        foreach (string alias in patient.VerifiedNameAliases)
        {
            decimal aliasScore = ComputeNameSimilarity(extractedName, alias);
            if (aliasScore > best)
            {
                best = aliasScore;
            }
        }

        return best;
    }

    private static PatientProfile? FindMatchingHouseholdMember(
        Guid activePatientId,
        IReadOnlyList<PatientProfile> householdPatients,
        string? extractedName,
        DateOnly? extractedDob)
    {
        List<PatientProfile> others = householdPatients
            .Where(p => !p.IsArchived && p.PatientId != activePatientId)
            .ToList();

        if (others.Count == 0)
        {
            return null;
        }

        if (extractedDob is DateOnly targetDob)
        {
            return FindHouseholdMemberByDob(others, extractedName, targetDob);
        }

        return extractedName is not null
            ? FindHouseholdMemberByStrongName(others, extractedName)
            : null;
    }

    private static PatientProfile? FindHouseholdMemberByDob(
        List<PatientProfile> others,
        string? extractedName,
        DateOnly targetDob)
    {
        List<PatientProfile> dobMatches = others
            .Where(p => p.IsDemographicsConfirmed && p.DateOfBirth == targetDob)
            .ToList();
        if (dobMatches.Count == 0)
        {
            return null;
        }

        if (extractedName is null)
        {
            return dobMatches.Count == 1 ? dobMatches[0] : null;
        }

        (PatientProfile? bestCandidate, decimal bestScore) = FindHighestScoringCandidate(dobMatches, extractedName);
        return bestCandidate is not null && (bestScore >= HouseholdDobAndNameMatchThreshold || dobMatches.Count == 1)
            ? bestCandidate
            : null;
    }

    private static PatientProfile? FindHouseholdMemberByStrongName(List<PatientProfile> others, string extractedName)
    {
        (PatientProfile? bestCandidate, decimal bestScore) = FindHighestScoringCandidate(others, extractedName);
        return bestCandidate is not null && bestScore >= HouseholdStrongNameOnlyThreshold
            ? bestCandidate
            : null;
    }

    private static (PatientProfile? Candidate, decimal Score) FindHighestScoringCandidate(
        List<PatientProfile> candidates,
        string extractedName)
    {
        PatientProfile? best = null;
        decimal bestScore = 0m;
        foreach (PatientProfile candidate in candidates)
        {
            decimal score = ComputeBestPatientNameSimilarity(extractedName, candidate);
            if (score > bestScore)
            {
                bestScore = score;
                best = candidate;
            }
        }

        return (best, bestScore);
    }

    private static List<string> TokenizeAndCanonicalizeName(string rawName)
    {
        string decomposed = rawName.Normalize(NormalizationForm.FormKD);
        StringBuilder asciiBuilder = new(decomposed.Length * 2);

        foreach (char ch in decomposed)
        {
            UnicodeCategory category = CharUnicodeInfo.GetUnicodeCategory(ch);
            if (category == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            char lower = char.ToLowerInvariant(ch);
            if (_cyrillicTransliteration.TryGetValue(lower, out string? transliterated))
            {
                asciiBuilder.Append(transliterated);
            }
            else if (char.IsAsciiLetter(lower))
            {
                asciiBuilder.Append(lower);
            }
            else
            {
                asciiBuilder.Append(' ');
            }
        }

        string[] rawTokens = asciiBuilder.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        List<string> filtered = [];
        foreach (string token in rawTokens)
        {
            if (token.Length > 1 && !_ignoredHonorificTokens.Contains(token))
            {
                filtered.Add(token);
            }
        }

        return filtered;
    }

    private static decimal ComputeTokenSimilarity(string left, string right)
    {
        if (string.Equals(left, right, StringComparison.Ordinal))
        {
            return 1.0m;
        }

        // Handle Yana / Iana / Jana initial glide equivalence in Cyrillic <-> Czech/English transliteration
        string normLeft = NormalizeInitialGlide(left);
        string normRight = NormalizeInitialGlide(right);
        if (string.Equals(normLeft, normRight, StringComparison.Ordinal))
        {
            return 0.98m;
        }

        return ComputeJaroWinkler(normLeft, normRight);
    }

    private static string NormalizeInitialGlide(string token)
    {
        if (token.StartsWith("ia", StringComparison.Ordinal) || token.StartsWith("ya", StringComparison.Ordinal))
        {
            return string.Concat("ja", token.AsSpan(2));
        }

        if (token.StartsWith("iu", StringComparison.Ordinal) || token.StartsWith("yu", StringComparison.Ordinal))
        {
            return string.Concat("ju", token.AsSpan(2));
        }

        return token;
    }

    private static decimal ComputeJaroWinkler(string s1, string s2)
    {
        if (s1.Length == 0 || s2.Length == 0)
        {
            return 0m;
        }

        (int matches, int transpositions) = CountJaroMatchesAndTranspositions(s1, s2);
        if (matches == 0)
        {
            return 0m;
        }

        decimal m = matches;
        decimal jaro = ((m / s1.Length) + (m / s2.Length) + ((m - (transpositions / 2m)) / m)) / 3m;

        int prefixLength = 0;
        int maxPrefix = Math.Min(4, Math.Min(s1.Length, s2.Length));
        while (prefixLength < maxPrefix && s1[prefixLength] == s2[prefixLength])
        {
            prefixLength++;
        }

        return jaro + (prefixLength * 0.1m * (1m - jaro));
    }

    private static (int Matches, int Transpositions) CountJaroMatchesAndTranspositions(string s1, string s2)
    {
        int matchDistance = Math.Max(0, (Math.Max(s1.Length, s2.Length) / 2) - 1);
        bool[] s1Matches = new bool[s1.Length];
        bool[] s2Matches = new bool[s2.Length];
        int matches = 0;

        for (int i = 0; i < s1.Length; i++)
        {
            int start = Math.Max(0, i - matchDistance);
            int end = Math.Min(i + matchDistance + 1, s2.Length);
            for (int j = start; j < end; j++)
            {
                if (!s2Matches[j] && s1[i] == s2[j])
                {
                    s1Matches[i] = true;
                    s2Matches[j] = true;
                    matches++;
                    break;
                }
            }
        }

        int transpositions = 0;
        int k = 0;
        for (int i = 0; i < s1.Length; i++)
        {
            if (!s1Matches[i])
            {
                continue;
            }

            while (!s2Matches[k])
            {
                k++;
            }

            if (s1[i] != s2[k])
            {
                transpositions++;
            }

            k++;
        }

        return (matches, transpositions);
    }
}
