using System.Collections.Frozen;

namespace AiMedical.ClinicalEngine.Calculators;

internal static class PediatricFormularyCatalog
{
    public const string DefaultCitation =
        "BNF for Children (BNFC) 2025-2026; AAP Harriet Lane Handbook, 23rd ed.; FDA Pediatric Labeling & Boxed Safety Communications.";

    private static readonly FrozenDictionary<string, PediatricDrugRule> _dosingRules = BuildDosingRules();
    private static readonly FrozenDictionary<string, ContraindicatedAgentSpec> _contraindicatedAgents = BuildContraindicatedAgents();

    public static bool TryGetContraindication(string rawKey, int patientAgeYears, int patientAgeDays, out string errorCode, out string errorMessage)
    {
        string normalized = NormalizeAgentKey(rawKey);
        if (_contraindicatedAgents.TryGetValue(normalized, out ContraindicatedAgentSpec? spec)
            && patientAgeYears < spec.BlockedUnderYears
            && patientAgeDays < spec.BlockedUnderDays)
        {
            errorCode = spec.ErrorCode;
            errorMessage = spec.ErrorMessage;
            return true;
        }

        errorCode = string.Empty;
        errorMessage = string.Empty;
        return false;
    }

    public static bool TryGetDrugRule(string rawKey, out PediatricDrugRule? rule) =>
        _dosingRules.TryGetValue(NormalizeAgentKey(rawKey), out rule);

    private static string NormalizeAgentKey(string rawKey) =>
        rawKey.Trim()
            .Replace("-", "_", StringComparison.Ordinal)
            .Replace(" ", "_", StringComparison.Ordinal)
            .ToUpperInvariant();

    private static FrozenDictionary<string, PediatricDrugRule> BuildDosingRules()
    {
        var map = new Dictionary<string, PediatricDrugRule>(StringComparer.Ordinal);

        var paracetamol = new PediatricDrugRule(
            SubstanceKey: "paracetamol",
            CanonicalNameEn: "Acetaminophen (Paracetamol)",
            MinMgPerKgPerDose: 10m,
            MaxMgPerKgPerDose: 15m,
            MaxMgPerKgPerDay: 60m,
            AdultMaxSingleDoseMg: 1000m,
            AdultMaxDailyDoseMg: 4000m,
            MinimumAgeDays: 0,
            MinimumEgfrMlMinPer173M2: 30m,
            Citation: DefaultCitation);
        RegisterDrug(map, paracetamol, ["PARACETAMOL", "ACETAMINOPHEN", "161", "PARALEN", "PANADOL", "TYLENOL"]);

        var ibuprofen = new PediatricDrugRule(
            SubstanceKey: "ibuprofen",
            CanonicalNameEn: "Ibuprofen",
            MinMgPerKgPerDose: 5m,
            MaxMgPerKgPerDose: 10m,
            MaxMgPerKgPerDay: 40m,
            AdultMaxSingleDoseMg: 400m,
            AdultMaxDailyDoseMg: 1200m,
            MinimumAgeDays: 180,
            MinimumEgfrMlMinPer173M2: 60m,
            Citation: DefaultCitation);
        RegisterDrug(map, ibuprofen, ["IBUPROFEN", "5640", "NUROFEN", "IBALGIN", "ADVIL"]);

        var amoxicillin = new PediatricDrugRule(
            SubstanceKey: "amoxicillin",
            CanonicalNameEn: "Amoxicillin",
            MinMgPerKgPerDose: 20m,
            MaxMgPerKgPerDose: 45m,
            MaxMgPerKgPerDay: 90m,
            AdultMaxSingleDoseMg: 1000m,
            AdultMaxDailyDoseMg: 3000m,
            MinimumAgeDays: 29,
            MinimumEgfrMlMinPer173M2: 30m,
            Citation: DefaultCitation);
        RegisterDrug(map, amoxicillin, ["AMOXICILLIN", "723", "OSPAMOX"]);

        var cetirizine = new PediatricDrugRule(
            SubstanceKey: "cetirizine",
            CanonicalNameEn: "Cetirizine",
            MinMgPerKgPerDose: 0.25m,
            MaxMgPerKgPerDose: 0.25m,
            MaxMgPerKgPerDay: 0.25m,
            AdultMaxSingleDoseMg: 10m,
            AdultMaxDailyDoseMg: 10m,
            MinimumAgeDays: 180,
            MinimumEgfrMlMinPer173M2: 30m,
            Citation: DefaultCitation);
        RegisterDrug(map, cetirizine, ["CETIRIZINE", "20610", "ZYRTEC", "ZODAC"]);

        return map.ToFrozenDictionary(StringComparer.Ordinal);
    }

    private static void RegisterDrug(Dictionary<string, PediatricDrugRule> map, PediatricDrugRule rule, ReadOnlySpan<string> aliases)
    {
        foreach (string alias in aliases)
        {
            map[alias] = rule;
        }
    }

    private static FrozenDictionary<string, ContraindicatedAgentSpec> BuildContraindicatedAgents()
    {
        var map = new Dictionary<string, ContraindicatedAgentSpec>(StringComparer.Ordinal);

        var aspirin = new ContraindicatedAgentSpec(
            18,
            int.MaxValue,
            "PEDIATRIC_CONTRAINDICATED_AGENT_REYE_SYNDROME",
            "Aspirin (acetylsalicylic acid) is contraindicated in pediatric patients (< 18 years) outside specialist-directed Kawasaki/thrombosis indications due to Reye syndrome risk.");
        foreach (string alias in new[] { "ASPIRIN", "ACETYLSALICYLIC_ACID", "1191", "ACYLLPYRIN", "ACYLPYRIN" })
        {
            map[alias] = aspirin;
        }

        var codeine = new ContraindicatedAgentSpec(
            18,
            int.MaxValue,
            "PEDIATRIC_CONTRAINDICATED_AGENT_RESPIRATORY_DEPRESSION",
            "Codeine and tramadol carry an FDA Boxed Warning against pediatric (< 18 years) analgesic/antitussive use due to ultra-rapid CYP2D6 life-threatening respiratory depression.");
        foreach (string alias in new[] { "CODEINE", "2670", "TRAMADOL", "10689" })
        {
            map[alias] = codeine;
        }

        var doxycycline = new ContraindicatedAgentSpec(
            8,
            2922,
            "PEDIATRIC_CONTRAINDICATED_TETRACYCLINE_ENAMEL",
            "Systemic tetracyclines require infectious-disease justification in children under 8 years due to dental enamel hypoplasia and bone deposition.");
        map["TETRACYCLINE"] = doxycycline;
        map["10395"] = doxycycline;

        var honey = new ContraindicatedAgentSpec(
            1,
            365,
            "INFANT_BOTULISM_CONTRAINDICATION_UNDER_12M",
            "Oral honey is strictly contraindicated in infants under 12 months due to Clostridium botulinum spore infant botulism risk.");
        map["HONEY"] = honey;

        return map.ToFrozenDictionary(StringComparer.Ordinal);
    }

    private sealed record ContraindicatedAgentSpec(
        int BlockedUnderYears,
        int BlockedUnderDays,
        string ErrorCode,
        string ErrorMessage);
}
