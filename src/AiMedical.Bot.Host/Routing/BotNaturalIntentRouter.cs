namespace AiMedical.Bot.Host.Routing;

internal static class BotNaturalIntentRouter
{
    private static readonly string[] _trainingTopics =
    [
        "workout", "training", "train", "exercise", "fitness", "gym", "strength plan", "routine",
        "трениров", "упражнен", "тренажер", "тренажёр", "силов", "подход", "повтор",
        "trénink", "trenink", "cvičen", "cvicen", "posilovn", "série", "serie", "opak",
    ];

    private static readonly string[] _trainingActions =
    [
        "i want", "i need", "i'd like", "help me", "can you", "could you", "start", "create", "make",
        "build", "plan", "log", "record", "did my", "completed", "finished",
        "хочу", "нужно", "начать", "состав", "создай", "план", "запиши", "записать", "сегодня", "вчера", "сделал", "выполнил", "помоги",
        "chci", "potřebuji", "potrebuji", "začít", "zacit", "sestav", "plán", "plan", "zaznamenej", "dnes", "včera", "vcera", "odcvičil", "odcvicil",
    ];

    private static readonly string[] _chartTerms =
    [
        "chart", "graph", "plot", "trend chart", "график", "графика", "график динамики",
        "graf", "grafu", "vývoj", "vyvoj",
    ];

    private static readonly string[] _chartLeadIns =
    [
        "can you show me", "could you show me", "show me", "please plot", "a graph of", "graph of", "please show", "plot", "draw", "chart", "graph",
        "покажи мне", "покажи", "построй", "нарисуй", "график динамики", "график",
        "ukaž mi", "ukaz mi", "ukaž", "ukaz", "zobraz", "vykresli", "graf vývoje", "graf",
    ];

    private static readonly string[] _cancellationPhrases =
    [
        "cancel that", "cancel this", "stop this", "stop the request", "never mind", "nevermind",
        "отмени", "отменить", "останови", "не надо", "забудь",
        "zruš", "zrus", "zrušit", "zrusit", "zastav", "nech to být", "nech to byt",
    ];

    public static bool IsTrainingRequest(string text)
    {
        string normalized = Normalize(text);
        return ContainsAny(normalized, _trainingTopics) && ContainsAny(normalized, _trainingActions);
    }

    public static bool TryGetChartQuery(string text, out string query)
    {
        string normalized = Normalize(text);
        if (!ContainsAny(normalized, _chartTerms))
        {
            query = string.Empty;
            return false;
        }

        query = text.Trim().TrimStart('/');
        bool removedLeadIn;
        do
        {
            removedLeadIn = false;
            foreach (string leadIn in _chartLeadIns)
            {
                if (!query.StartsWith(leadIn, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                query = query[leadIn.Length..].Trim(' ', ',', '.', ':', ';', '?', '!');
                removedLeadIn = true;
                break;
            }
        }
        while (removedLeadIn);

        query = query
            .Replace(" graph", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace(" chart", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace(" plot", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace(" trend", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace("график", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace("графика", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace("динамики", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace("граф", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace("vývoj", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace("vyvoj", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace("a ", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace("of my ", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace("my ", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace("моего ", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace("моей ", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace("мои ", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace("moje ", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace("mého ", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace("meho ", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Trim(' ', ',', '.', ':', ';', '?', '!');
        return true;
    }

    public static bool IsCancellation(string text)
    {
        string normalized = Normalize(text).TrimEnd('.', '!', '?');
        return normalized is "STOP" or "STOP IT" or "CANCEL" or "CANCEL IT"
            or "СТОП" or "ОСТАНОВИСЬ" or "ОТМЕНА"
            or "ZRUŠIT" or "ZRUSIT" or "ZRUŠ" or "ZRUS"
            || ContainsAny(normalized, _cancellationPhrases);
    }

    public static bool IsExtractionConfirmation(string text) =>
        Normalize(text).TrimEnd('.', '!', '?') is
            "YES" or "YES, CONFIRM" or "CONFIRM" or "CONFIRM ALL" or "LOOKS GOOD" or "THAT'S CORRECT"
            or "ДА" or "ПОДТВЕРЖДАЮ" or "ПОДТВЕРДИТЬ" or "ВСЁ ВЕРНО" or "ВСЕ ВЕРНО" or "СОХРАНИ"
            or "ANO" or "POTVRZUJI" or "POTVRDIT" or "VYPADÁ TO SPRÁVNĚ" or "VYPADA TO SPRAVNE";

    public static bool IsExtractionRejection(string text) =>
        Normalize(text).TrimEnd('.', '!', '?') is
            "NO" or "NO, DISCARD" or "DISCARD" or "REJECT" or "THAT'S WRONG" or "INCORRECT"
            or "НЕТ" or "ОТКЛОНИТЬ" or "НЕВЕРНО" or "ЭТО НЕПРАВИЛЬНО"
            or "NE" or "ZAHODIT" or "ODMÍTNOUT" or "ODMITNOUT" or "ŠPATNĚ" or "SPATNE";

    private static string Normalize(string text) =>
        text.Trim().ToUpperInvariant();

    private static bool ContainsAny(string text, IReadOnlyList<string> phrases) =>
        phrases.Any(phrase => text.Contains(phrase, StringComparison.OrdinalIgnoreCase));
}
