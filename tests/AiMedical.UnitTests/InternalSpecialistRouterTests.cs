using AiMedical.Domain.Clinical;
using AiMedical.Domain.Primitives;
using AiMedical.Harness.Clinical;
using Xunit;

namespace AiMedical.UnitTests;

public sealed class InternalSpecialistRouterTests
{
    private static readonly ExactClinicalAge _adultAge = ExactClinicalAge.FromBirthDate(
        new DateOnly(1988, 5, 10),
        new DateOnly(2026, 6, 1));

    private static readonly ExactClinicalAge _pediatricAge = ExactClinicalAge.FromBirthDate(
        new DateOnly(2016, 5, 10),
        new DateOnly(2026, 6, 1));

    [Theory]
    [InlineData("My HbA1c increased to 6.4% and fasting glucose is elevated", "en", ClinicalSpecialistFocus.Diabetologist)]
    [InlineData("У меня повышен гликированный гемоглобин и сахар в крови натощак", "ru", ClinicalSpecialistFocus.Diabetologist)]
    [InlineData("Jak mám upravit jídelníček a příjem bílkovin?", "cs", ClinicalSpecialistFocus.Nutritionist)]
    [InlineData("Need a meal plan with calories and protein targets for weight loss", "en", ClinicalSpecialistFocus.Nutritionist)]
    [InlineData("Itchy red skin rash around the mouth after steroid cream", "en", ClinicalSpecialistFocus.Dermatology)]
    [InlineData("Появилась зудящая сыпь на коже и покраснение", "ru", ClinicalSpecialistFocus.Dermatology)]
    [InlineData("Chronic reflux, heartburn, and elevated bilirubin", "en", ClinicalSpecialistFocus.Gastroenterology)]
    [InlineData("Please review my annual checkup and fatigue", "en", ClinicalSpecialistFocus.GeneralPhysician)]
    public void Route_ClassifiesMultilingualClinicalIntentsDeterministically(
        string message,
        string locale,
        ClinicalSpecialistFocus expectedFocus)
    {
        var ledger = new ClinicalTurnLedger();

        InternalSpecialistRoute route = InternalSpecialistRouter.Route(
            message,
            _adultAge,
            ledger,
            hasImageAttachments: false,
            locale);

        Assert.Equal(expectedFocus, route.PrimaryFocus);
        Assert.False(route.IncludePediatrics);
        Assert.False(string.IsNullOrWhiteSpace(route.DisplayTitleLocalized));
    }

    [Fact]
    public void Route_WithImageAttachmentAndNeutralText_SelectsDermatology()
    {
        var ledger = new ClinicalTurnLedger();

        InternalSpecialistRoute route = InternalSpecialistRouter.Route(
            "What do you think about this photo?",
            _adultAge,
            ledger,
            hasImageAttachments: true,
            "en");

        Assert.Equal(ClinicalSpecialistFocus.Dermatology, route.PrimaryFocus);
        Assert.False(route.IncludePediatrics);
    }

    [Fact]
    public void Route_ForPatientUnder18_AlwaysEnablesPediatricsOverlay_AndIncludesConcisePromptContract()
    {
        var ledger = new ClinicalTurnLedger();

        InternalSpecialistRoute route = InternalSpecialistRouter.Route(
            "Fasting glucose and HbA1c checkup",
            _pediatricAge,
            ledger,
            hasImageAttachments: false,
            "en");

        Assert.Equal(ClinicalSpecialistFocus.Diabetologist, route.PrimaryFocus);
        Assert.True(route.IncludePediatrics);

        var childProfile = new PatientProfile(
            PatientId: Guid.NewGuid(),
            Relationship: PatientRelationship.Child,
            DisplayName: "Alex",
            LegalFullName: "Alex Example",
            VerifiedNameAliases: [],
            SexAtBirth: SexAtBirth.Male,
            DateOfBirth: new DateOnly(2016, 5, 10),
            GestationalAgeAtBirthWeeks: null,
            KnownAllergies: [],
            ChronicConditions: [],
            IsArchived: false,
            CreatedAtUtc: new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero),
            UpdatedAtUtc: new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero),
            IsDemographicsConfirmed: true);

        string prompt = InternalSpecialistRouter.BuildFocusedSystemInstructions(
            route,
            childProfile,
            _pediatricAge,
            "en",
            hasImageAttachments: false);
        Assert.Contains("MANDATORY PEDIATRICS (<18y) OVERLAY", prompt, StringComparison.Ordinal);
        Assert.Contains("RESPONSE STYLE CONTRACT", prompt, StringComparison.Ordinal);
        Assert.Contains("1-3 short sentences", prompt, StringComparison.Ordinal);
        Assert.Contains("at most one", prompt, StringComparison.Ordinal);
        Assert.Contains("search_biomedical_evidence", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("150-350 words", prompt, StringComparison.Ordinal);
    }
}
