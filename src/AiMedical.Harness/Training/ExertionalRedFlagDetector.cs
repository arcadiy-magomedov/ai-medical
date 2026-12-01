using System.Text.RegularExpressions;

namespace AiMedical.Harness.Training;

/// <summary>
/// Deterministic multilingual (<c>EN</c>/<c>RU</c>/<c>CS</c>) exertional red-flag detector screening for
/// chest pain/pressure, syncope/dizziness on exertion, severe exertional dyspnea, acute tendon/muscle pop or tear,
/// and acute radicular numbness or motor weakness.
/// </summary>
public static partial class ExertionalRedFlagDetector
{
    /// <summary>
    /// Inspects user workout or symptom text for acute exertional stop-activity red flags.
    /// </summary>
    /// <param name="userMessage">Raw or scrubbed user turn text.</param>
    /// <returns>A deterministic <see cref="ExertionalRedFlagDetectionResult"/>.</returns>
    public static ExertionalRedFlagDetectionResult Detect(string? userMessage)
    {
        if (string.IsNullOrWhiteSpace(userMessage))
        {
            return new ExertionalRedFlagDetectionResult(false, []);
        }

        var triggers = new List<string>();

        if (ExertionalChestPainRegex().IsMatch(userMessage))
        {
            triggers.Add("EXERTIONAL_CHEST_PAIN_OR_PRESSURE");
        }

        if (ExertionalSyncopeOrDizzinessRegex().IsMatch(userMessage))
        {
            triggers.Add("EXERTIONAL_SYNCOPE_OR_DIZZINESS");
        }

        if (ExertionalSevereDyspneaRegex().IsMatch(userMessage))
        {
            triggers.Add("EXERTIONAL_SEVERE_DYSPNEA");
        }

        if (AcuteTissuePopOrTearRegex().IsMatch(userMessage))
        {
            triggers.Add("ACUTE_TENDON_OR_MUSCLE_POP_TEAR");
        }

        if (AcuteRadicularDeficitRegex().IsMatch(userMessage))
        {
            triggers.Add("ACUTE_RADICULAR_NUMBNESS_OR_WEAKNESS");
        }

        return new ExertionalRedFlagDetectionResult(triggers.Count > 0, triggers);
    }

    [GeneratedRegex(@"(?:chest\s+(?:pain|pressure|tightness|burning)|angina|бол[ьи]\s+(?:в|за)\s+груд(?:и|иной)|сдавило\s+грудь|давит\s+в\s+груди|жжение\s+за\s+грудиной|bolest\s+na\s+hrudi|tlak\s+na\s+hrudi|sv[ií]r[aá]n[ií]\s+na\s+hrudi)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex ExertionalChestPainRegex();

    [GeneratedRegex(@"(?:\bfainted\b|passed\s+out|blacked\s+out|\bsyncope\b|(?:dizzy|dizziness|lightheaded|tunnel\s+vision)\s+(?:during|on|while|after)|потерял[аи]?\s+сознание|\bобморок\b|предобморочн|потемнело\s+в\s+глазах|сильн(?:ое|ая)\s+головокружение|головокружение\s+(?:на|во\s+время|при)|omdlel[ao]?|\bsynkop[auy]\b|zatm[eě]lo\s+se\s+(?:mi\s+)?p[rř]ed\s+o[cč]ima|z[aá]vra[tť]\s+p[rř]i)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex ExertionalSyncopeOrDizzinessRegex();

    [GeneratedRegex(@"(?:can(?:'t|not)\s+(?:breathe|catch\s+my\s+breath)|severe\s+shortness\s+of\s+breath|задыхаюсь|не\s+могу\s+(?:дышать|отдышаться)|резкая\s+одышка|nemohu\s+(?:d[yý]chat|popadnout\s+dech)|t[eě][zž]k[aá]\s+du[sš]nost)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex ExertionalSevereDyspneaRegex();

    [GeneratedRegex(@"(?:(?:heard|felt)\s+a\s+(?:loud\s+)?(?:pop|snap|rip)|(?:tendon|muscle|pec|hamstring|achilles|bicep)\s+(?:popped|snapped|tore|ruptured)|acute\s+tear|(?:услышал|почувствовал)[аи]?\s+(?:щелчок|хруст|хлопок)|(?:оторвал|порвал|надрыв)\p{L}*\s+(?:мышц|сухожил|связк|грудн|бицепс|ахилл)|резкий\s+щелчок|(?:sly[sš]el|uc[ií]til)[ao]?\s+(?:jsem\s+)?(?:prasknut[ií]|lupnut[ií])|(?:utr[zž]en[ií]|natr[zž]en[ií]|ruptura)\s+(?:svalu|[sš]lachy))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex AcuteTissuePopOrTearRegex();

    [GeneratedRegex(@"(?:(?:numbness|tingling|pins\s+and\s+needles|electric\s+shock)\s+(?:shooting\s+)?(?:down|into)\s+(?:my\s+)?(?:leg|arm|hand|foot)|foot\s+drop|sudden\s+(?:leg|arm|grip|foot)\s+weakness|онемени[ея]\s+(?:в\s+)?(?:ног[еу]|рук[еу]|стоп[еу]|кист[иь])|стреляющая\s+боль\s+в\s+(?:ногу|руку)|пропала\s+сила\s+в\s+(?:ноге|руке|стопе)|корешков\p{L}*\s+слабост|(?:brn[eě]n[ií]|necitlivost|mraven[cč]en[ií])\s+(?:do\s+)?(?:nohy|ruky|chodidla)|vyst[rř]eluj[ií]c[ií]\s+bolest\s+do\s+(?:nohy|ruky)|n[aá]hl[aá]\s+slabost\s+(?:kon[cč]etiny|nohy|ruky))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex AcuteRadicularDeficitRegex();
}
