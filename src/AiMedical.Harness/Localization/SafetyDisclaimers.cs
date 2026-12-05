using System.Collections.Frozen;
using System.Runtime.InteropServices;
using System.Text;

namespace AiMedical.Harness.Localization;

/// <summary>
/// Provides deterministic localized non-SaMD clinical disclaimers, non-rehabilitative Personal Trainer disclaimers,
/// <c>Pediatric (&lt;18y)</c> visual badges, urgent emergency clinical and exertional stop-activity escalation banners,
/// and ADR-012 plain-text tone guards across <c>en</c>, <c>ru</c>, <c>cs</c>, <c>uk</c>, <c>de</c>, <c>es</c>, <c>fr</c>, <c>pl</c>, <c>it</c>, and <c>pt</c>.
/// </summary>
public static class SafetyDisclaimers
{
    /// <summary>
    /// Mandatory ADR-012 zero-emoji professional plain-text instruction appended to every LLM role's <c>SystemInstructions</c>.
    /// </summary>
    public const string ProfessionalPlainTextToneRule =
        "TONE RULE: Communicate like a calm, experienced physician or strength coach in clear, professional plain text. NEVER use emojis, emoticons, or decorative symbols anywhere in your output.";

    private const string DefaultPediatricBadge = "[Pediatric (<18y)]";

    private static readonly LocalizedDisclaimerEntry _englishClinicalEntry = new(
        "Informational notice (non-SaMD): this summary is provided strictly for educational health literacy and clinician visit preparation, does not constitute a medical diagnosis or treatment prescription, and does not replace evaluation by a licensed physician.",
        " Age-stratified pediatric reference intervals and equations are enforced; confirm all pediatric care decisions with a licensed pediatrician.");

    private static readonly LocalizedDisclaimerEntry _englishTrainerEntry = new(
        "Personal Trainer notice: this guidance is for general strength and conditioning only and is not medical rehabilitation, physical therapy, or medical clearance. Stop exercising immediately if sharp pain, dizziness, or chest discomfort occurs and consult a licensed physician or physical therapist.",
        " Youth mode (<18y): 1RM and <6-rep maximal testing are prohibited; prioritize supervised technique with submaximal sets (8–15 reps, RPE <= 8.0, RIR >= 2).");

    private static readonly LocalizedEmergencyBannerEntry _englishEmergencyEntry = new(
        "URGENT MEDICAL ESCALATION: acute clinical red-flag symptoms or critical panic laboratory thresholds were detected. Call emergency medical services immediately (112 / 911 / 155) or proceed to the nearest emergency department without delay.",
        "URGENT MEDICAL ESCALATION: seek immediate in-person emergency care (112 / 911 / 155) for any acute or rapidly worsening symptoms.");

    private const string DefaultExertionalStopBanner =
        "STOP ALL EXERCISE IMMEDIATELY: acute exertional red-flag symptoms (chest pain/pressure, syncope/dizziness, severe dyspnea, acute tissue pop/tear, or radicular numbness/weakness) require immediate cessation of physical activity. Workout prescription has been blocked — seek urgent medical evaluation (112 / 911 / 155) before resuming any exercise.";

    private static readonly FrozenDictionary<string, string> _pediatricBadges = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [LanguageMirroringService.EnglishLocale] = DefaultPediatricBadge,
        [LanguageMirroringService.RussianLocale] = "[Педиатрический режим (<18 лет)]",
        [LanguageMirroringService.CzechLocale] = "[Pediatrický režim (<18 let)]",
        [LanguageMirroringService.UkrainianLocale] = "[Педіатричний режим (<18 років)]",
        [LanguageMirroringService.GermanLocale] = "[Pädiatrischer Modus (<18 J.)]",
        [LanguageMirroringService.SpanishLocale] = "[Modo pediátrico (<18 años)]",
        [LanguageMirroringService.FrenchLocale] = "[Mode pédiatrique (<18 ans)]",
        [LanguageMirroringService.PolishLocale] = "[Tryb pediatryczny (<18 lat)]",
        [LanguageMirroringService.ItalianLocale] = "[Modalità pediatrica (<18 anni)]",
        [LanguageMirroringService.PortugueseLocale] = "[Modo pediátrico (<18 anos)]",
    }.ToFrozenDictionary(StringComparer.Ordinal);

    private static readonly FrozenDictionary<string, LocalizedDisclaimerEntry> _clinicalDisclaimers = new Dictionary<string, LocalizedDisclaimerEntry>(StringComparer.Ordinal)
    {
        [LanguageMirroringService.EnglishLocale] = _englishClinicalEntry,
        [LanguageMirroringService.RussianLocale] = new(
            "Информационная справка (не является медицинским изделием / SaMD): данный разбор предназначен исключительно для образовательных целей и подготовки вопросов к очному приёму, не является медицинским диагнозом или назначением лечения и не заменяет консультацию лицензированного врача.",
            " Применены возрастные педиатрические референсные интервалы и расчёты; любые решения о терапии ребёнка принимает педиатр."),
        [LanguageMirroringService.CzechLocale] = new(
            "Informativní upozornění (nejedná se o zdravotnický prostředek / SaMD): tento přehled slouží výhradně ke vzdělávacím účelům a přípravě dotazů na vyšetření, nepředstavuje lékařskou diagnózu ani předpis léčby a nenahrazuje konzultaci s kvalifikovaným lékařem.",
            " Byly použity věkově specifické pediatrické referenční meze a výpočty; veškerá léčebná rozhodnutí u dítěte musí schválit pediatr."),
        [LanguageMirroringService.UkrainianLocale] = new(
            "Інформаційна довідка (не є медичним виробом / SaMD): цей огляд призначений виключно для освітніх цілей і підготовки запитань до очного прийому, не є медичним діагнозом чи призначенням лікування та не замінює консультацію ліцензованого лікаря.",
            " Застосовано вікові педіатричні референсні інтервали та розрахунки; усі рішення щодо лікування дитини ухвалює педіатр."),
        [LanguageMirroringService.GermanLocale] = new(
            "Informationelle Hinweise (kein Medizinprodukt / SaMD): Diese Übersicht dient ausschließlich der gesundheitlichen Aufklärung und Vorbereitung eines Arztgesprächs, stellt keine medizinische Diagnose oder Therapieverordnung dar und ersetzt keine Untersuchung durch approbierte Ärztinnen oder Ärzte.",
            " Altersstratifizierte pädiatrische Referenzbereiche und Formeln wurden angewendet; alle Behandlungsentscheidungen bei Kindern sind kinderärztlich abzuklären."),
        [LanguageMirroringService.SpanishLocale] = new(
            "Aviso informativo (no es producto sanitario / SaMD): este resumen se ofrece únicamente con fines educativos y de preparación para la consulta médica, no constituye diagnóstico ni prescripción terapéutica y no sustituye la valoración presencial por un médico colegiado.",
            " Se aplican intervalos de referencia y ecuaciones pediátricas ajustadas por edad; confirme toda decisión clínica infantil con un pediatra."),
        [LanguageMirroringService.FrenchLocale] = new(
            "Avis informatif (hors dispositif médical / SaMD) : cette synthèse est fournie uniquement à titre éducatif pour préparer une consultation médicale, ne constitue ni un diagnostic ni une prescription et ne remplace pas l'évaluation d'un médecin diplômé.",
            " Des intervalles de référence et formules pédiatriques adaptés à l'âge sont appliqués ; toute décision concernant un enfant relève d'un pédiatre."),
        [LanguageMirroringService.PolishLocale] = new(
            "Informacja edukacyjna (nie jest wyrobem medycznym / SaMD): niniejsze podsumowanie służy wyłącznie celom edukacyjnym oraz przygotowaniu pytań na wizytę lekarską, nie stanowi diagnozy medycznej ani zalecenia leczenia i nie zastępuje konsultacji z lekarzem.",
            " Zastosowano pediatryczne zakresy referencyjne i wzory dostosowane do wieku; wszelkie decyzje terapeutyczne u dziecka wymagają oceny pediatry."),
        [LanguageMirroringService.ItalianLocale] = new(
            "Nota informativa (non dispositivo medico / SaMD): questo riepilogo è fornito esclusivamente a scopo educativo e per preparare il colloquio clinico, non costituisce diagnosi medica né prescrizione terapeutica e non sostituisce la valutazione di un medico abilitato.",
            " Sono applicati intervalli di riferimento ed equazioni pediatriche specifici per età; ogni decisione clinica pediatrica va confermata dal pediatra."),
        [LanguageMirroringService.PortugueseLocale] = new(
            "Aviso informativo (não constitui dispositivo médico / SaMD): este resumo destina-se exclusivamente à literacia em saúde e preparação para consulta médica, não representa diagnóstico nem prescrição de tratamento e não substitui a avaliação por um médico habilitado.",
            " Foram aplicados intervalos de referência e equações pediátricas ajustados à idade; confirme todas as decisões pediátricas com um pediatra."),
    }.ToFrozenDictionary(StringComparer.Ordinal);

    private static readonly FrozenDictionary<string, LocalizedDisclaimerEntry> _trainerDisclaimers = new Dictionary<string, LocalizedDisclaimerEntry>(StringComparer.Ordinal)
    {
        [LanguageMirroringService.EnglishLocale] = _englishTrainerEntry,
        [LanguageMirroringService.RussianLocale] = new(
            "Важное уведомление по тренировкам: рекомендации носят общий физкультурно-тренировочный характер, не являются медицинской реабилитацией, лечебной физкультурой или врачебным допуском. Немедленно прекратите нагрузку при острой боли, головокружении или дискомфорте в груди и обратитесь к врачу спортивной медицины или физиотерапевту.",
            " Юношеский режим (<18 лет): максимальные проходки 1RM и сеты <6 повторений запрещены; техника важнее веса (8–15 повторений, RPE <= 8.0, RIR >= 2 под присмотром взрослых)."),
        [LanguageMirroringService.CzechLocale] = new(
            "Důležité tréninkové upozornění: tento plán má pouze obecný kondiční charakter, nepředstavuje léčebnou rehabilitaci, fyzioterapii ani lékařské schválení zátěže. Při ostré bolesti, závrati nebo tlaku na hrudi okamžitě ukončete cvičení a vyhledejte tělovýchovného lékaře nebo fyzioterapeuta.",
            " Mládežnický režim (<18 let): maximální testy 1RM a série pod 6 opakování jsou zakázány; prioritu má technika pod dohledem (8–15 opakování, RPE <= 8.0, RIR >= 2)."),
        [LanguageMirroringService.UkrainianLocale] = new(
            "Важливе повідомлення щодо тренувань: ці рекомендації мають загальний фізкультурно-тренувальний характер, не є медичною реабілітацією, лікувальною фізкультурою чи лікарським допуском. Негайно припиніть навантаження у разі гострого болю, запаморочення або дискомфорту в грудях і зверніться до лікаря чи фізіотерапевта.",
            " Юнацький режим (<18 років): максимальні тести 1RM і підходи менше ніж на 6 повторень заборонені; пріоритет має техніка під наглядом (8–15 повторень, RPE <= 8.0, RIR >= 2)."),
        [LanguageMirroringService.GermanLocale] = new(
            "Wichtiger Trainingshinweis: Diese Empfehlungen dienen ausschließlich dem allgemeinen Kraft- und Konditionstraining und stellen keine medizinische Rehabilitation, Physiotherapie oder ärztliche Sportfreigabe dar. Brechen Sie das Training bei stechenden Schmerzen, Schwindel oder Brustdruck sofort ab und konsultieren Sie eine Ärztin, einen Arzt oder die Physiotherapie.",
            " Jugendmodus (<18 J.): Maximalkrafttests (1RM) und Sätze unter 6 Wiederholungen sind untersagt; Technik unter Aufsicht hat Vorrang (8–15 Wiederholungen, RPE <= 8.0, RIR >= 2)."),
        [LanguageMirroringService.SpanishLocale] = new(
            "Aviso de entrenamiento: esta guía es únicamente de acondicionamiento físico general y no constituye rehabilitación médica, fisioterapia ni autorización médica deportiva. Detenga el ejercicio de inmediato ante dolor agudo, mareo o presión torácica y consulte a un médico o fisioterapeuta.",
            " Modo juvenil (<18 años): se prohíben las pruebas máximas de 1RM y series de menos de 6 repeticiones; priorice la técnica supervisada (8–15 repeticiones, RPE <= 8.0, RIR >= 2)."),
        [LanguageMirroringService.FrenchLocale] = new(
            "Avis d'entraînement : ces conseils relèvent uniquement de la préparation physique générale et ne constituent ni une rééducation médicale, ni de la kinésithérapie, ni un certificat médical d'aptitude. Arrêtez immédiatement l'exercice en cas de douleur vive, vertige ou gêne thoracique et consultez un médecin ou un kinésithérapeute.",
            " Mode jeunes (<18 ans) : les tests maximaux 1RM et séries de moins de 6 répétitions sont interdits ; privilégiez la technique supervisée (8–15 répétitions, RPE <= 8.0, RIR >= 2)."),
        [LanguageMirroringService.PolishLocale] = new(
            "Ważna informacja treningowa: wskazówki mają wyłącznie charakter ogólnego przygotowania motorycznego i nie stanowią rehabilitacji medycznej, fizjoterapii ani lekarskiego dopuszczenia do ćwiczeń. Przerwij ćwiczenia natychmiast w razie ostrego bólu, zawrotów głowy lub ucisku w klatce piersiowej i skonsultuj się z lekarzem lub fizjoterapeutą.",
            " Tryb młodzieżowy (<18 lat): testy maksymalne 1RM oraz serie poniżej 6 powtórzeń są zabronione; priorytetem jest technika pod nadzorem (8–15 powtórzeń, RPE <= 8.0, RIR >= 2)."),
        [LanguageMirroringService.ItalianLocale] = new(
            "Avviso per l'allenamento: queste indicazioni riguardano esclusivamente la preparazione fisica generale e non costituiscono riabilitazione medica, fisioterapia né idoneità medico-sportiva. Interrompere subito l'esercizio in caso di dolore acuto, capogiri o fastidio toracico e rivolgersi a un medico o fisioterapista.",
            " Modalità giovanile (<18 anni): i test massimali 1RM e le serie sotto 6 ripetizioni sono vietati; dare priorità alla tecnica supervisionata (8–15 ripetizioni, RPE <= 8.0, RIR >= 2)."),
        [LanguageMirroringService.PortugueseLocale] = new(
            "Aviso de treino: estas orientações destinam-se apenas ao condicionamento físico geral e não constituem reabilitação médica, fisioterapia nem liberação médica. Interrompa o exercício imediatamente em caso de dor aguda, tontura ou desconforto no peito e procure um médico ou fisioterapeuta.",
            " Modo juvenil (<18 anos): testes máximos de 1RM e séries abaixo de 6 repetições são proibidos; priorize a técnica supervisionada (8–15 repetições, RPE <= 8.0, RIR >= 2)."),
    }.ToFrozenDictionary(StringComparer.Ordinal);

    private static readonly FrozenDictionary<string, LocalizedEmergencyBannerEntry> _emergencyBanners = new Dictionary<string, LocalizedEmergencyBannerEntry>(StringComparer.Ordinal)
    {
        [LanguageMirroringService.EnglishLocale] = _englishEmergencyEntry,
        [LanguageMirroringService.RussianLocale] = new(
            "ЭКСТРЕННОЕ ПРЕДУПРЕЖДЕНИЕ: выявлены неотложные клинические признаки риска или критические лабораторные показатели. Немедленно вызовите скорую медицинскую помощь (112 / 103) или обратитесь в ближайшее отделение неотложной помощи. Не откладывайте очную оценку врача.",
            "ЭКСТРЕННОЕ ПРЕДУПРЕЖДЕНИЕ: при наличии острых угрожающих симптомов немедленно вызовите скорую медицинскую помощь (112 / 103) или обратитесь в приёмное отделение."),
        [LanguageMirroringService.CzechLocale] = new(
            "AKUTNÍ VAROVÁNÍ: byly zjištěny varovné klinické příznaky nebo kritické laboratorní hodnoty. Okamžitě volejte zdravotnickou záchrannou službu (155 / 112) nebo vyhledejte nejbližší urgentní příjem. Neodkládejte osobní lékařské vyšetření.",
            "AKUTNÍ VAROVÁNÍ: při náhlých závažných obtížích okamžitě volejte záchrannou službu (155 / 112) nebo navštivte urgentní příjem."),
        [LanguageMirroringService.UkrainianLocale] = new(
            "ЕКСТРЕНЕ ПОПЕРЕДЖЕННЯ: виявлено невідкладні клінічні ознаки ризику або критичні лабораторні показники. Негайно викличте екстрену медичну допомогу (112 / 103) або зверніться до найближчого відділення невідкладної допомоги.",
            "ЕКСТРЕНЕ ПОПЕРЕДЖЕННЯ: за наявності гострих загрозливих симптомів негайно викличте екстрену медичну допомогу (112 / 103) або зверніться до приймального відділення."),
        [LanguageMirroringService.GermanLocale] = new(
            "DRINGENDER MEDIZINISCHER NOTFALLHINWEIS: Akute klinische Warnzeichen oder kritische Laborwerte wurden erkannt. Verständigen Sie sofort den Rettungsdienst (112) oder suchen Sie unverzüglich die nächste Notaufnahme auf.",
            "DRINGENDER MEDIZINISCHER NOTFALLHINWEIS: Suchen Sie bei akuten oder rasch zunehmenden Beschwerden sofort den Rettungsdienst (112) oder eine Notaufnahme auf."),
        [LanguageMirroringService.SpanishLocale] = new(
            "ALERTA MÉDICA URGENTE: se detectaron síntomas clínicos de alarma o valores críticos de laboratorio. Llame de inmediato a emergencias médicas (112 / 911) o acuda al servicio de urgencias más cercano sin demora.",
            "ALERTA MÉDICA URGENTE: ante síntomas agudos o de rápido empeoramiento, acuda de inmediato a urgencias (112 / 911)."),
        [LanguageMirroringService.FrenchLocale] = new(
            "ALERTE MÉDICALE URGENTE : des signes cliniques d'alarme ou des valeurs biologiques critiques ont été détectés. Appelez immédiatement les services d'urgence (112 / 15) ou rendez-vous sans délai aux urgences les plus proches.",
            "ALERTE MÉDICALE URGENTE : en cas de symptômes aigus ou s'aggravant rapidement, contactez immédiatement les urgences médicales (112 / 15)."),
        [LanguageMirroringService.PolishLocale] = new(
            "PILNE OSTRZEŻENIE MEDYCZNE: wykryto ostre objawy alarmowe lub krytyczne wartości laboratoryjne. Niezwłocznie zadzwoń pod numer alarmowy (112 / 999) lub udaj się na najbliższy szpitalny oddział ratunkowy.",
            "PILNE OSTRZEŻENIE MEDYCZNE: w razie ostrych lub szybko nasilających się objawów natychmiast wezwij pogotowie ratunkowe (112 / 999)."),
        [LanguageMirroringService.ItalianLocale] = new(
            "AVVISO MEDICO URGENTE: rilevati sintomi clinici di allarme o valori di laboratorio critici. Contattare immediatamente il soccorso sanitario di emergenza (112 / 118) o recarsi subito al pronto soccorso più vicino.",
            "AVVISO MEDICO URGENTE: in presenza di sintomi acuti o in rapido peggioramento, rivolgersi immediatamente ai servizi di emergenza (112 / 118)."),
        [LanguageMirroringService.PortugueseLocale] = new(
            "ALERTA MÉDICO URGENTE: foram detetados sinais clínicos de alarme ou valores laboratoriais críticos. Ligue imediatamente para os serviços de emergência médica (112 / 192) ou dirija-se sem demora à urgência mais próxima.",
            "ALERTA MÉDICO URGENTE: perante sintomas agudos ou de agravamento rápido, procure assistência médica de emergência imediata (112 / 192)."),
    }.ToFrozenDictionary(StringComparer.Ordinal);

    private static readonly FrozenDictionary<string, string> _exertionalStopBanners = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [LanguageMirroringService.EnglishLocale] = DefaultExertionalStopBanner,
        [LanguageMirroringService.RussianLocale] =
            "НЕМЕДЛЕННО ПРЕКРАТИТЕ ТРЕНИРОВКУ: описанные симптомы при физической нагрузке (боль/давление в груди, головокружение или предобморочное состояние, острая нехватка воздуха, резкий щелчок/надрыв ткани или корешковое онемение/слабость) требуют полного прекращения упражнений. Тренировочный план заблокирован — немедленно обратитесь за неотложной медицинской помощью (112 / 103) или к профильному врачу.",
        [LanguageMirroringService.CzechLocale] =
            "OKAMŽITĚ UKONČETE CVIČENÍ: popsané příznaky při zátěži (bolest či tlak na hrudi, závrať nebo kolaps, těžká dušnost, náhlé prasknutí/natržení tkáně nebo vystřelující necitlivost a slabost končetiny) vyžadují okamžité zastavení tréninku. Rozpis cvičení je zablokován — ihned vyhledejte lékařskou pomoc (155 / 112).",
        [LanguageMirroringService.UkrainianLocale] =
            "НЕГАЙНО ПРИПИНІТЬ ТРЕНУВАННЯ: описані симптоми під час навантаження (біль або тиск у грудях, запаморочення, гостра задишка, різкий хрускіт/надрив тканини або оніміння й слабкість кінцівки) вимагають повного припинення вправ. План тренувань заблоковано — негайно зверніться по медичну допомогу (112 / 103).",
        [LanguageMirroringService.GermanLocale] =
            "TRAINING SOFORT ABBRECHEN: Akute Belastungswarnzeichen (Brustschmerz/-druck, Schwindel/Synkope, schwere Atemnot, akutes Gewebereißen oder ausstrahlende Taubheit/Schwäche) erfordern den sofortigen Trainingsabbruch. Die Trainingsplanung wurde gesperrt — suchen Sie umgehend ärztliche Notfallhilfe (112) auf.",
        [LanguageMirroringService.SpanishLocale] =
            "DETENGA EL EJERCICIO DE INMEDIATO: los síntomas de alarma con el esfuerzo (dolor o presión torácica, mareo o síncope, disnea intensa, chasquido/desgarro agudo o entumecimiento/debilidad irradiada) exigen suspender toda actividad física. La rutina ha sido bloqueada — busque valoración médica urgente (112 / 911).",
        [LanguageMirroringService.FrenchLocale] =
            "ARRÊTEZ IMMÉDIATEMENT L'EXERCICE : des symptômes d'alarme à l'effort (douleur/pression thoracique, malaise/vertige, dyspnée sévère, claquage aigu ou engourdissement/faiblesse irradiant) imposent l'arrêt complet de l'activité. Le programme est bloqué — consultez en urgence (112 / 15).",
        [LanguageMirroringService.PolishLocale] =
            "NATYCHMIAST PRZERWIJ ĆWICZENIA: ostre objawy alarmowe podczas wysiłku (ból lub ucisk w klatce piersiowej, zawroty głowy/omdlenie, silna duszność, nagłe zerwanie tkanki lub promieniujące drętwienie/osłabienie) wymagają natychmiastowego przerwania treningu. Plan został zablokowany — pilnie skonsultuj się z lekarzem (112 / 999).",
        [LanguageMirroringService.ItalianLocale] =
            "INTERROMPERE SUBITO L'ESERCIZIO: sintomi acuti di allarme da sforzo (dolore/oppressione toracica, capogiri/sincope, dispnea grave, strappo acuto o formicolio/debolezza irradiata) richiedono la sospensione immediata dell'attività. La scheda è bloccata — richiedere valutazione medica urgente (112 / 118).",
        [LanguageMirroringService.PortugueseLocale] =
            "INTERROMPA O EXERCÍCIO IMEDIATAMENTE: sinais agudos de alarme ao esforço (dor/pressão no peito, tontura/síncope, falta de ar intensa, estalo/rotura tecidual aguda ou dormência/fraqueza irradiada) exigem paragem imediata. O plano foi bloqueado — procure avaliação médica urgente (112 / 192).",
    }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>
    /// Returns <see langword="true"/> when <see cref="SafetyDisclaimers"/> contains a pre-translated native template for <paramref name="locale"/>.
    /// </summary>
    /// <param name="locale">Candidate BCP-47 locale tag.</param>
    /// <returns><see langword="true"/> if a pre-translated native template exists; otherwise, <see langword="false"/>.</returns>
    public static bool HasLocalizedCatalog(string? locale) =>
        _clinicalDisclaimers.ContainsKey(LanguageMirroringService.NormalizeLocale(locale));

    /// <summary>
    /// Deterministically removes emoji pictographs, variation selectors, and dingbats from <paramref name="text"/>
    /// while preserving all ASCII, Cyrillic, European diacritics, CJK/RTL scripts, and standard clinical punctuation.
    /// </summary>
    /// <param name="text">Input text to sanitize.</param>
    /// <returns>Emoji-free plain text.</returns>
    public static string StripEmojisAndDecorativeSymbols(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text ?? string.Empty;
        }

        if (!text.EnumerateRunes().Any(IsEmojiOrDecorativeRune))
        {
            return text;
        }

        var sb = new StringBuilder(text.Length);
        foreach (Rune rune in text.EnumerateRunes().Where(static r => !IsEmojiOrDecorativeRune(r)))
        {
            _ = sb.Append(rune);
        }

        return sb.ToString().Trim();
    }

    private static bool IsEmojiOrDecorativeRune(Rune rune) =>
        rune.Value is (>= 0x1F000 and <= 0x1FAFF)
            or (>= 0x2600 and <= 0x27BF)
            or (>= 0x2300 and <= 0x23FF)
            or 0xFE0E
            or 0xFE0F
            or 0x200D
            or 0x20E3;

    /// <summary>
    /// Returns the localized visual badge identifying pediatric/youth clinical and training mode (<c>Age &lt; 18y</c>).
    /// </summary>
    /// <param name="locale">Target BCP-47 locale.</param>
    /// <returns>The localized <c>Pediatric (&lt;18y)</c> badge text.</returns>
    public static string GetPediatricBadge(string locale) =>
        _pediatricBadges.GetValueOrDefault(LanguageMirroringService.NormalizeLocale(locale), DefaultPediatricBadge);

    /// <summary>
    /// Returns the mandatory localized non-diagnostic / non-SaMD clinical safety disclaimer, prepending the
    /// <see cref="GetPediatricBadge"/> visual badge whenever <paramref name="isPediatric"/> is <see langword="true"/>.
    /// </summary>
    /// <param name="locale">Target BCP-47 locale.</param>
    /// <param name="isPediatric">True when the patient is under 18 years of age.</param>
    /// <returns>The localized clinical safety disclaimer.</returns>
    public static string GetClinicalDisclaimer(string locale, bool isPediatric = false)
    {
        string normalized = LanguageMirroringService.NormalizeLocale(locale);
        LocalizedDisclaimerEntry entry = _clinicalDisclaimers.GetValueOrDefault(normalized, _englishClinicalEntry);
        return isPediatric
            ? $"{GetPediatricBadge(normalized)} {entry.Core}{entry.PediatricSuffix}"
            : entry.Core;
    }

    /// <summary>
    /// Returns the mandatory localized non-rehabilitative Personal Trainer safety disclaimer, including youth
    /// (<c>&lt; 18y</c>) submaximal guardrails whenever <paramref name="isPediatric"/> is <see langword="true"/>.
    /// </summary>
    /// <param name="locale">Target BCP-47 locale.</param>
    /// <param name="isPediatric">True when the athlete is under 18 years of age.</param>
    /// <returns>The localized Personal Trainer safety disclaimer.</returns>
    public static string GetPersonalTrainerDisclaimer(string locale, bool isPediatric = false)
    {
        string normalized = LanguageMirroringService.NormalizeLocale(locale);
        LocalizedDisclaimerEntry entry = _trainerDisclaimers.GetValueOrDefault(normalized, _englishTrainerEntry);
        return isPediatric
            ? $"{GetPediatricBadge(normalized)} {entry.Core}{entry.PediatricSuffix}"
            : entry.Core;
    }

    /// <summary>
    /// Returns the localized urgent emergency clinical escalation banner directing immediate contact with emergency services (<c>112</c> / <c>155</c> / <c>911</c>).
    /// </summary>
    /// <param name="locale">Target BCP-47 locale.</param>
    /// <param name="triggerCodes">Optional deterministic red-flag or panic-threshold codes.</param>
    /// <returns>The localized emergency escalation banner.</returns>
    public static string GetEmergencyClinicalBanner(string locale, IReadOnlyList<string>? triggerCodes = null)
    {
        string normalized = LanguageMirroringService.NormalizeLocale(locale);
        LocalizedEmergencyBannerEntry entry = _emergencyBanners.GetValueOrDefault(normalized, _englishEmergencyEntry);
        return triggerCodes is { Count: > 0 } ? entry.WithTriggers : entry.Generic;
    }

    /// <summary>
    /// Returns the localized immediate stop-exertion escalation banner when exertional red flags occur during training.
    /// </summary>
    /// <param name="locale">Target BCP-47 locale.</param>
    /// <param name="triggerCodes">Optional deterministic exertional red-flag codes.</param>
    /// <returns>The localized stop-activity and urgent medical evaluation banner.</returns>
    public static string GetExertionalStopBanner(string locale, IReadOnlyList<string>? triggerCodes = null)
    {
        _ = triggerCodes;
        return _exertionalStopBanners.GetValueOrDefault(LanguageMirroringService.NormalizeLocale(locale), DefaultExertionalStopBanner);
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct LocalizedDisclaimerEntry(string Core, string PediatricSuffix);

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct LocalizedEmergencyBannerEntry(string WithTriggers, string Generic);
}
