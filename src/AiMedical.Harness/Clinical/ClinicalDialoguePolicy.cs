using System.Text.RegularExpressions;

namespace AiMedical.Harness.Clinical;

/// <summary>Deterministic overrides avoid spending a dialogue round trip on obvious clinical decisions.</summary>
public static partial class ClinicalDialoguePolicy
{
    /// <summary>Answers standalone greetings locally without capturing a turn or loading records.</summary>
    /// <param name="text">Entire message, only for turns without attachments or pending intake.</param>
    /// <returns>Localized reply, or null if the conversation engine must evaluate the message.</returns>
    public static string? GetSocialReply(string text) =>
        text?.Trim().TrimEnd('.', '!', '?', ' ').ToUpperInvariant() switch
        {
            "HI" or "HELLO" or "HEY" or "HI THERE" => "Hi! How can I help?",
            "THANKS" or "THANK YOU" or "THANKS A LOT" or "THANK YOU SO MUCH" => "You're welcome!",
            "ПРИВЕТ" or "ЗДРАВСТВУЙТЕ" or "ДОБРЫЙ ДЕНЬ" => "Здравствуйте! Чем могу помочь?",
            "СПАСИБО" or "БОЛЬШОЕ СПАСИБО" or "СПАСИБО БОЛЬШОЕ" => "Пожалуйста!",
            "AHOJ" or "DOBRÝ DEN" or "DOBRY DEN" => "Dobrý den! S čím můžu pomoct?",
            "DĚKUJI" or "DEKUJI" or "DÍKY" or "DIKY" => "Rádo se stalo!",
            "ПРИВІТ" or "ДОБРИЙ ДЕНЬ" => "Вітаю! Чим можу допомогти?",
            "ДЯКУЮ" => "Будь ласка!",
            "HALLO" or "GUTEN TAG" => "Hallo! Wie kann ich helfen?",
            "DANKE" or "VIELEN DANK" => "Gern geschehen!",
            "HOLA" or "¡HOLA" => "¡Hola! ¿En qué puedo ayudarte?",
            "GRACIAS" or "MUCHAS GRACIAS" => "¡De nada!",
            "BONJOUR" or "SALUT" => "Bonjour ! Comment puis-je vous aider ?",
            "MERCI" or "MERCI BEAUCOUP" => "Avec plaisir !",
            "CZEŚĆ" or "DZIEŃ DOBRY" => "Dzień dobry! W czym mogę pomóc?",
            "DZIĘKUJĘ" or "DZIĘKI" => "Nie ma za co!",
            "CIAO" or "BUONGIORNO" => "Ciao! Come posso aiutarti?",
            "GRAZIE" => "Prego!",
            "OLÁ" or "OI" => "Olá! Como posso ajudar?",
            "OBRIGADO" or "OBRIGADA" => "De nada!",
            _ => null,
        };

    internal static bool RequestsDetails(string message) => DetailedReviewRegex().IsMatch(message) && !BriefReplyRegex().IsMatch(message);

    internal static bool RequestsResearch(string message) => ResearchRegex().IsMatch(message);

    internal static bool RequiresManagement(string message) =>
        RequestsResearch(message) || RequestsDetails(message) || ManagementRequestRegex().IsMatch(message);

    internal static bool IsConversationalReply(string reply) =>
        reply.Length <= 600 && reply.Count(static c => c == '?') <= 1 && !AdviceRegex().IsMatch(reply);

    [GeneratedRegex(@"(?:\b(?:you should|you need to|you have been diagnosed|no need to worry|safe to take|вам следует|рекомендую|вам нужно|doporučuji|měli byste)\b|" +
        @"(?:^|[.!:]\s+)(?:take|double|reduce|increase|start|stop|discontinue|switch|принимайте|увеличьте|отмените|vysaďte|užívejte)\b)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 500)]
    private static partial Regex AdviceRegex();

    [GeneratedRegex(@"\b(?:pubmed|research|(?:latest|recent|published|new|any) studies|what do studies|clinical trials?|latest (?:evidence|guidelines?)|systematic reviews?|meta-analys[ie]s|" +
        @"(?:последн|нов)\w* (?:медицинск\w* )?исследован\w*|научн\w* (?:стать\w*|данн\w*)|метаанализ\w*|нов\w* досліджен\w*|" +
        @"nejnovější studie|aktuální výzkum|neueste studien|aktuelle forschung|estudios recientes|études récentes|studi recenti|estudos recentes|najnowsze badania)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 500)]
    private static partial Regex ResearchRegex();

    [GeneratedRegex(@"\b(?:brief(?:ly)?|short|one sentence|no (?:more )?details|(?:not|without) (?:a )?(?:full|detailed)|кратко|коротко|без подробностей|stru[cč]n[eě])\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 500)]
    private static partial Regex BriefReplyRegex();

    [GeneratedRegex(@"\b(?:in detail|details please|more details?|detailed|comprehensive|full (?:report|breakdown|review|analysis)|thorough|ADIME|meal plan|" +
        @"подробн\w*|детальн\w*|полный (?:отч[её]т|разбор|анализ)|podrobn\w*|detailn\w*|ausführlich\w*|detailliert\w*|" +
        @"detallad\w*|en detalle|en détail|détaillé\w*|dettagliat\w*|detalhad\w*|szczegółow\w*|докладн\w*)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 500)]
    private static partial Regex DetailedReviewRegex();

    [GeneratedRegex(@"\b(?:review|interpret\w*|assess\w*|analy[sz]\w*|evaluate|diagnos\w*|treat(?:ment)?|dos(?:e|age|ing)\w*|prescri\w*|" +
        @"interact\w*|contraindicat\w*|overdose|urgent|safe (?:to|for)|should (?:i|we)|can i (?:take|stop|mix|combine)|what (?:should|could)|" +
        @"recommend\w*|comment on|check my labs|targets|meal plan|summary of|расшифр\w*|разбер\w*|проанализ\w*|оцени\w*|леч\w*|" +
        @"диагноз\w*|доз\w*|совместим\w*|можно ли|что делать|zhodno[tť]\w*|vyhodno[tť]\w*|l[eé][cč]b\w*|d[aá]vk\w*|m[aá]m (?:br[aá]t|vysadit)|" +
        @"beurteil\w*|behandl\w*|dosier\w*|tratamiento|tratamento|traitement|trattamento|dosis|dawk\w*|лікуван\w*)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 500)]
    private static partial Regex ManagementRequestRegex();
}
