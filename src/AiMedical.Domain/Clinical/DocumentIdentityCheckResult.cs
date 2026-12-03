using AiMedical.Domain.Primitives;

namespace AiMedical.Domain.Clinical;

/// <summary>
/// Represents the deterministic pre-commit identity verification outcome for an uploaded clinical PDF or image (ADR-007 &amp; ADR-010).
/// </summary>
public sealed record DocumentIdentityCheckResult
{
    /// <summary>
    /// Minimum Jaro-Winkler / token-subset name similarity required for automatic Branch 1 verification when DateOfBirth matches.
    /// </summary>
    public const decimal VerifiedNameSimilarityThreshold = 0.90m;

    /// <summary>
    /// Initializes a new instance of the <see cref="DocumentIdentityCheckResult"/> record and enforces the Hard Date-of-Birth Mismatch Block invariant.
    /// </summary>
    /// <param name="branch">Evaluated 5-branch decision classification.</param>
    /// <param name="verificationState">Resulting document verification state (<c>Verified</c> only for Branch 1; <c>Quarantine</c> for Branches 2–5).</param>
    /// <param name="activePatientId">UUIDv7 of the patient bound to the Topic where the upload arrived.</param>
    /// <param name="activePatientDateOfBirth">Verified DateOfBirth of the active Topic's patient.</param>
    /// <param name="extractedHeaderName">Optional patient name extracted from the document header.</param>
    /// <param name="extractedHeaderDateOfBirth">Optional DateOfBirth extracted from the document header.</param>
    /// <param name="nameSimilarityScore">Optional normalized name similarity score in <c>[0.0m, 1.0m]</c>.</param>
    /// <param name="suggestedHouseholdPatientId">Optional matching household patient UUIDv7 when <paramref name="branch"/> is <see cref="DocumentIdentityBranch.HouseholdMemberMismatch"/>.</param>
    /// <param name="allowedActions">Permitted resolution actions; must never permit importing into the active patient when DateOfBirth conflicts.</param>
    /// <param name="isActivePatientDemographicsConfirmed">Whether <paramref name="activePatientDateOfBirth"/> has already been confirmed (<see langword="false"/> for instant onboarding placeholders).</param>
    public DocumentIdentityCheckResult(
        DocumentIdentityBranch branch,
        DocumentVerificationState verificationState,
        Guid activePatientId,
        DateOnly activePatientDateOfBirth,
        string? extractedHeaderName,
        DateOnly? extractedHeaderDateOfBirth,
        decimal? nameSimilarityScore,
        Guid? suggestedHouseholdPatientId,
        IReadOnlyList<DocumentResolutionAction> allowedActions,
        bool isActivePatientDemographicsConfirmed = true)
    {
        ArgumentNullException.ThrowIfNull(allowedActions);
        if (activePatientId == Guid.Empty)
        {
            throw new ArgumentException("ActivePatientId must not be empty.", nameof(activePatientId));
        }

        bool hasHardDobConflict = isActivePatientDemographicsConfirmed
            && extractedHeaderDateOfBirth is DateOnly docDob
            && docDob != activePatientDateOfBirth;
        bool isDobConflictBranch = branch is DocumentIdentityBranch.HouseholdMemberMismatch or DocumentIdentityBranch.UnknownPersonDobMismatch;

        if ((hasHardDobConflict || isDobConflictBranch) && verificationState == DocumentVerificationState.Verified)
        {
            throw new ArgumentException(
                "ADR-007 Hard DOB Mismatch Block: a document with a conflicting DateOfBirth or mismatch branch can never be marked Verified for the active patient.",
                nameof(verificationState));
        }

        if ((hasHardDobConflict || isDobConflictBranch)
            && allowedActions.Any(static action => action is DocumentResolutionAction.ConfirmAliasForActivePatient or DocumentResolutionAction.ConfirmMissingHeaderForActivePatient))
        {
            throw new ArgumentException(
                "ADR-007 Hard DOB Mismatch Block: active-patient confirmation/override actions are strictly forbidden when DateOfBirth conflicts.",
                nameof(allowedActions));
        }

        if (branch != DocumentIdentityBranch.VerifiedMatch && verificationState == DocumentVerificationState.Verified)
        {
            throw new ArgumentException("Only Branch 1 (VerifiedMatch) may yield DocumentVerificationState.Verified prior to user resolution.", nameof(verificationState));
        }

        Branch = branch;
        VerificationState = verificationState;
        ActivePatientId = activePatientId;
        ActivePatientDateOfBirth = activePatientDateOfBirth;
        ExtractedHeaderName = extractedHeaderName;
        ExtractedHeaderDateOfBirth = extractedHeaderDateOfBirth;
        NameSimilarityScore = nameSimilarityScore;
        SuggestedHouseholdPatientId = suggestedHouseholdPatientId;
        AllowedActions = allowedActions;
        IsActivePatientDemographicsConfirmed = isActivePatientDemographicsConfirmed;
    }

    /// <summary>
    /// Gets the evaluated 5-branch decision classification.
    /// </summary>
    public DocumentIdentityBranch Branch { get; }

    /// <summary>
    /// Gets the pre-commit <see cref="DocumentVerificationState"/>.
    /// </summary>
    public DocumentVerificationState VerificationState { get; }

    /// <summary>
    /// Gets the UUIDv7 of the patient bound to the active clinical Topic.
    /// </summary>
    public Guid ActivePatientId { get; }

    /// <summary>
    /// Gets the verified DateOfBirth of the active Topic's patient.
    /// </summary>
    public DateOnly ActivePatientDateOfBirth { get; }

    /// <summary>
    /// Gets the optional patient name extracted from the document header.
    /// </summary>
    public string? ExtractedHeaderName { get; }

    /// <summary>
    /// Gets the optional DateOfBirth extracted from the document header.
    /// </summary>
    public DateOnly? ExtractedHeaderDateOfBirth { get; }

    /// <summary>
    /// Gets the normalized name similarity score in <c>[0.0m, 1.0m]</c> when evaluated.
    /// </summary>
    public decimal? NameSimilarityScore { get; }

    /// <summary>
    /// Gets the suggested household patient UUIDv7 when matched in Branch 2 (<see cref="DocumentIdentityBranch.HouseholdMemberMismatch"/>).
    /// </summary>
    public Guid? SuggestedHouseholdPatientId { get; }

    /// <summary>
    /// Gets the safe user resolution actions offered while quarantined (empty when <see cref="CanCommitDirectlyToActivePatient"/> is <see langword="true"/>).
    /// </summary>
    public IReadOnlyList<DocumentResolutionAction> AllowedActions { get; }

    /// <summary>
    /// Gets a value indicating whether <see cref="ActivePatientDateOfBirth"/> was already confirmed prior to evaluating this upload.
    /// </summary>
    public bool IsActivePatientDemographicsConfirmed { get; }

    /// <summary>
    /// Gets a value indicating whether an extracted DateOfBirth conflicts with a confirmed <see cref="ActivePatientDateOfBirth"/>.
    /// </summary>
    public bool HasHardDobConflict =>
        IsActivePatientDemographicsConfirmed
        && ExtractedHeaderDateOfBirth is DateOnly docDob
        && docDob != ActivePatientDateOfBirth;

    /// <summary>
    /// Gets a value indicating whether the upload may be committed immediately to the active patient without quarantine.
    /// </summary>
    public bool CanCommitDirectlyToActivePatient =>
        Branch == DocumentIdentityBranch.VerifiedMatch
        && VerificationState == DocumentVerificationState.Verified
        && !HasHardDobConflict;

    /// <summary>
    /// Gets a value indicating whether the host should adopt <see cref="ExtractedHeaderDateOfBirth"/> onto the unconfirmed active patient profile upon commit.
    /// </summary>
    public bool ShouldAdoptExtractedDemographicsForActivePatient =>
        !IsActivePatientDemographicsConfirmed
        && CanCommitDirectlyToActivePatient
        && ExtractedHeaderDateOfBirth.HasValue;

    /// <summary>
    /// Gets a value indicating whether the user may confirm importing this document into the active patient.
    /// Always <see langword="false"/> whenever <see cref="HasHardDobConflict"/> is <see langword="true"/> or on Branch 2 / Branch 3 (ADR-007).
    /// </summary>
    public bool AllowsActivePatientConfirmation =>
        !HasHardDobConflict
        && Branch is DocumentIdentityBranch.SameDobUnrecognizedNameVariant or DocumentIdentityBranch.MissingHeaderIdentity;

    /// <summary>
    /// Creates a Branch 1 (<see cref="DocumentIdentityBranch.VerifiedMatch"/>) result permitting atomic commit to the active patient.
    /// </summary>
    /// <param name="activePatientId">Active patient UUIDv7.</param>
    /// <param name="dateOfBirth">Verified matching DateOfBirth.</param>
    /// <param name="extractedHeaderName">Extracted header name.</param>
    /// <param name="nameSimilarityScore">Computed name similarity (<c>&gt;= 0.90m</c>).</param>
    /// <returns>A verified <see cref="DocumentIdentityCheckResult"/>.</returns>
    public static DocumentIdentityCheckResult CreateVerifiedMatch(
        Guid activePatientId,
        DateOnly dateOfBirth,
        string extractedHeaderName,
        decimal nameSimilarityScore) =>
        new(
            branch: DocumentIdentityBranch.VerifiedMatch,
            verificationState: DocumentVerificationState.Verified,
            activePatientId: activePatientId,
            activePatientDateOfBirth: dateOfBirth,
            extractedHeaderName: extractedHeaderName,
            extractedHeaderDateOfBirth: dateOfBirth,
            nameSimilarityScore: nameSimilarityScore,
            suggestedHouseholdPatientId: null,
            allowedActions: [],
            isActivePatientDemographicsConfirmed: true);

    /// <summary>
    /// Creates a verified result for an unconfirmed active patient profile whose first clinical document supplies a DateOfBirth
    /// not owned by any other household member (ADR-012).
    /// </summary>
    /// <param name="activePatientId">Active patient UUIDv7.</param>
    /// <param name="placeholderDateOfBirth">Current unconfirmed placeholder DateOfBirth on the active patient.</param>
    /// <param name="extractedHeaderName">Optional extracted header name.</param>
    /// <param name="extractedDateOfBirth">DateOfBirth extracted from the uploaded document.</param>
    /// <param name="nameSimilarityScore">Optional name similarity score.</param>
    /// <returns>A verified <see cref="DocumentIdentityCheckResult"/> flagging demographic adoption.</returns>
    public static DocumentIdentityCheckResult CreateVerifiedUnconfirmedPatientAdoption(
        Guid activePatientId,
        DateOnly placeholderDateOfBirth,
        string? extractedHeaderName,
        DateOnly extractedDateOfBirth,
        decimal? nameSimilarityScore) =>
        new(
            branch: DocumentIdentityBranch.VerifiedMatch,
            verificationState: DocumentVerificationState.Verified,
            activePatientId: activePatientId,
            activePatientDateOfBirth: placeholderDateOfBirth,
            extractedHeaderName: extractedHeaderName,
            extractedHeaderDateOfBirth: extractedDateOfBirth,
            nameSimilarityScore: nameSimilarityScore,
            suggestedHouseholdPatientId: null,
            allowedActions: [],
            isActivePatientDemographicsConfirmed: false);

    /// <summary>
    /// Creates a verified result for a single-patient (<c>Self</c>-only) household when an uploaded document has no conflicting DateOfBirth (ADR-012).
    /// </summary>
    /// <param name="activePatientId">Active patient UUIDv7.</param>
    /// <param name="activePatientDateOfBirth">Active patient DateOfBirth.</param>
    /// <param name="extractedHeaderName">Optional extracted header name.</param>
    /// <param name="extractedDateOfBirth">Optional matching DateOfBirth when present.</param>
    /// <param name="nameSimilarityScore">Optional name similarity score.</param>
    /// <param name="isActivePatientDemographicsConfirmed">Whether the active patient's demographics are already confirmed.</param>
    /// <returns>A verified <see cref="DocumentIdentityCheckResult"/> permitting immediate commit.</returns>
    public static DocumentIdentityCheckResult CreateVerifiedSinglePatientHouseholdMatch(
        Guid activePatientId,
        DateOnly activePatientDateOfBirth,
        string? extractedHeaderName,
        DateOnly? extractedDateOfBirth,
        decimal? nameSimilarityScore,
        bool isActivePatientDemographicsConfirmed = true) =>
        new(
            branch: DocumentIdentityBranch.VerifiedMatch,
            verificationState: DocumentVerificationState.Verified,
            activePatientId: activePatientId,
            activePatientDateOfBirth: activePatientDateOfBirth,
            extractedHeaderName: extractedHeaderName,
            extractedHeaderDateOfBirth: extractedDateOfBirth,
            nameSimilarityScore: nameSimilarityScore,
            suggestedHouseholdPatientId: null,
            allowedActions: [],
            isActivePatientDemographicsConfirmed: isActivePatientDemographicsConfirmed);

    /// <summary>
    /// Creates a Branch 2 (<see cref="DocumentIdentityBranch.HouseholdMemberMismatch"/>) result hard-blocking active-patient import and offering routing to the matched household member.
    /// </summary>
    /// <param name="activePatientId">Active patient UUIDv7.</param>
    /// <param name="activePatientDateOfBirth">Active patient DateOfBirth.</param>
    /// <param name="suggestedHouseholdPatientId">Matched household patient UUIDv7.</param>
    /// <param name="extractedHeaderName">Optional extracted header name.</param>
    /// <param name="extractedHeaderDateOfBirth">Optional extracted header DateOfBirth.</param>
    /// <param name="nameSimilarityScore">Optional similarity score against the active patient.</param>
    /// <param name="isActivePatientDemographicsConfirmed">Whether the active patient's demographics are already confirmed.</param>
    /// <returns>A quarantined Branch 2 <see cref="DocumentIdentityCheckResult"/>.</returns>
    public static DocumentIdentityCheckResult CreateHouseholdMemberMismatch(
        Guid activePatientId,
        DateOnly activePatientDateOfBirth,
        Guid suggestedHouseholdPatientId,
        string? extractedHeaderName,
        DateOnly? extractedHeaderDateOfBirth,
        decimal? nameSimilarityScore,
        bool isActivePatientDemographicsConfirmed = true)
    {
        if (suggestedHouseholdPatientId == Guid.Empty || suggestedHouseholdPatientId == activePatientId)
        {
            throw new ArgumentException("SuggestedHouseholdPatientId must reference a distinct non-empty household patient.", nameof(suggestedHouseholdPatientId));
        }

        return new DocumentIdentityCheckResult(
            branch: DocumentIdentityBranch.HouseholdMemberMismatch,
            verificationState: DocumentVerificationState.Quarantine,
            activePatientId: activePatientId,
            activePatientDateOfBirth: activePatientDateOfBirth,
            extractedHeaderName: extractedHeaderName,
            extractedHeaderDateOfBirth: extractedHeaderDateOfBirth,
            nameSimilarityScore: nameSimilarityScore,
            suggestedHouseholdPatientId: suggestedHouseholdPatientId,
            allowedActions:
            [
                DocumentResolutionAction.RouteToMatchingDependantTopic,
                DocumentResolutionAction.CreateNewDependantProfile,
                DocumentResolutionAction.DiscardUpload,
            ],
            isActivePatientDemographicsConfirmed: isActivePatientDemographicsConfirmed);
    }

    /// <summary>
    /// Creates a Branch 3 (<see cref="DocumentIdentityBranch.UnknownPersonDobMismatch"/>) result hard-blocking active-patient import with zero override option.
    /// </summary>
    /// <param name="activePatientId">Active patient UUIDv7.</param>
    /// <param name="activePatientDateOfBirth">Active patient DateOfBirth.</param>
    /// <param name="extractedHeaderName">Optional extracted header name.</param>
    /// <param name="conflictingDateOfBirth">Conflicting DateOfBirth printed on the document.</param>
    /// <param name="nameSimilarityScore">Optional similarity score.</param>
    /// <param name="isActivePatientDemographicsConfirmed">Whether the active patient's demographics are already confirmed.</param>
    /// <returns>A quarantined Branch 3 <see cref="DocumentIdentityCheckResult"/>.</returns>
    public static DocumentIdentityCheckResult CreateUnknownPersonDobMismatch(
        Guid activePatientId,
        DateOnly activePatientDateOfBirth,
        string? extractedHeaderName,
        DateOnly conflictingDateOfBirth,
        decimal? nameSimilarityScore,
        bool isActivePatientDemographicsConfirmed = true)
    {
        if (isActivePatientDemographicsConfirmed && conflictingDateOfBirth == activePatientDateOfBirth)
        {
            throw new ArgumentException("Conflicting DateOfBirth must differ from ActivePatientDateOfBirth for Branch 3.", nameof(conflictingDateOfBirth));
        }

        return new DocumentIdentityCheckResult(
            branch: DocumentIdentityBranch.UnknownPersonDobMismatch,
            verificationState: DocumentVerificationState.Quarantine,
            activePatientId: activePatientId,
            activePatientDateOfBirth: activePatientDateOfBirth,
            extractedHeaderName: extractedHeaderName,
            extractedHeaderDateOfBirth: conflictingDateOfBirth,
            nameSimilarityScore: nameSimilarityScore,
            suggestedHouseholdPatientId: null,
            allowedActions:
            [
                DocumentResolutionAction.CreateNewDependantProfile,
                DocumentResolutionAction.DiscardUpload,
            ],
            isActivePatientDemographicsConfirmed: isActivePatientDemographicsConfirmed);
    }

    /// <summary>
    /// Creates a Branch 4 (<see cref="DocumentIdentityBranch.SameDobUnrecognizedNameVariant"/>) result quarantining an exact-DOB upload pending name-alias confirmation.
    /// </summary>
    /// <param name="activePatientId">Active patient UUIDv7.</param>
    /// <param name="matchingDateOfBirth">Matching DateOfBirth.</param>
    /// <param name="extractedHeaderName">Unrecognized name variant printed on the document.</param>
    /// <param name="nameSimilarityScore">Computed name similarity (<c>&lt; 0.90m</c>).</param>
    /// <returns>A quarantined Branch 4 <see cref="DocumentIdentityCheckResult"/>.</returns>
    public static DocumentIdentityCheckResult CreateSameDobNameVariant(
        Guid activePatientId,
        DateOnly matchingDateOfBirth,
        string? extractedHeaderName,
        decimal nameSimilarityScore) =>
        new(
            branch: DocumentIdentityBranch.SameDobUnrecognizedNameVariant,
            verificationState: DocumentVerificationState.Quarantine,
            activePatientId: activePatientId,
            activePatientDateOfBirth: matchingDateOfBirth,
            extractedHeaderName: extractedHeaderName,
            extractedHeaderDateOfBirth: matchingDateOfBirth,
            nameSimilarityScore: nameSimilarityScore,
            suggestedHouseholdPatientId: null,
            allowedActions:
            [
                DocumentResolutionAction.ConfirmAliasForActivePatient,
                DocumentResolutionAction.DiscardUpload,
            ]);

    /// <summary>
    /// Creates a Branch 5 (<see cref="DocumentIdentityBranch.MissingHeaderIdentity"/>) result quarantining a cropped document with neither Name nor DateOfBirth.
    /// </summary>
    /// <param name="activePatientId">Active patient UUIDv7.</param>
    /// <param name="activePatientDateOfBirth">Active patient DateOfBirth.</param>
    /// <returns>A quarantined Branch 5 <see cref="DocumentIdentityCheckResult"/>.</returns>
    public static DocumentIdentityCheckResult CreateMissingHeaderIdentity(
        Guid activePatientId,
        DateOnly activePatientDateOfBirth) =>
        new(
            branch: DocumentIdentityBranch.MissingHeaderIdentity,
            verificationState: DocumentVerificationState.Quarantine,
            activePatientId: activePatientId,
            activePatientDateOfBirth: activePatientDateOfBirth,
            extractedHeaderName: null,
            extractedHeaderDateOfBirth: null,
            nameSimilarityScore: null,
            suggestedHouseholdPatientId: null,
            allowedActions:
            [
                DocumentResolutionAction.ConfirmMissingHeaderForActivePatient,
                DocumentResolutionAction.RouteToMatchingDependantTopic,
                DocumentResolutionAction.CreateNewDependantProfile,
                DocumentResolutionAction.DiscardUpload,
            ]);
}
