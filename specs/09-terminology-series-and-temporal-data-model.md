# 09 — Движок стандартизации (LOINC / UCUM / ICPC-3), единые временные ряды и схема базы `medical.db` v3

- **ID документа:** `SPEC-09`
- **Статус:** Архитектурная спецификация поколения v2
- **Целевые сборки:** `AiMedical.Domain`, `AiMedical.ClinicalEngine`, `AiMedical.Storage`
- **Источники дизайна:** предметное ядро `thetahealth/mirobody` v1.5+ (Apache-2.0) + *Mount Sinai, Nature Medicine (2026)* (временной граф событий)

---

## 1. Главный принцип слоя данных: хранить как напечатано, вычислять ряд при записи, никогда не угадывать

Три анализа холестерина ЛПНП из разных клиник и стран могут выглядеть на бланках совершенно по-разному:
- `ЛПНП-холестерин: 2,48 ммоль/л` (норма `< 3,4`)
- `LDL Cholesterol: 96 mg/dL` (норма `< 130`)
- `Cholesterol LDL (přímé stanovení): 2.61 mmol/l`

Чтобы врач-агент и математический движок видели их как **одну непрерывную кривую за несколько лет**, система соблюдает четыре жёстких правила:

1. **Дословная сохранность оригинала:** название показателя, строковое значение, единица измерения, референсный интервал и флаг с бланка сохраняются **символ в символ** и никогда не перезаписываются.
2. **Детерминированная стандартизация без ИИ:** модель никогда не выбирает коды LOINC, ICPC-3 или RxNorm (в экспериментах модели угадывают правдоподобный, но неверный код). Коды и пересчёт единиц назначает только локальный офлайн-движок C# по проверенным словарям.
3. **Честный отказ вместо ложного слияния:** если название на бланке — это общая категория (`Липидный профиль`), неоднозначное сокращение без контекста секции (`КЕТ`) или незнакомая строка, движок помечает запись как `needs_input` или `refused` с точным кодом причины, но **никогда не притягивает за уши ближайшего соседа**. Нераспознанный показатель живёт в собственном изолированном ряду `local:<нормализованное_имя>|<единица>` и не портит чужие графики.
4. **Неизменяемость (`append-only`) и поправки слоем поверх:** ни одна сохранённая запись не затирается через `UPDATE`. Если пользователь исправил опечатку или подтвердил код незнакомого анализа, создаётся новая версия записи со ссылкой на старую (`amends_observation_id`), поэтому повторная загрузка документа никогда не откатит ручную правку.

---

## 2. Встроенные офлайн-словари и их бинарный формат в C#

### 2.1 Состав словарного пакета и лицензионная чистота

В состав проекта включаются проверенные словарные артефакты (аналогично `mirobody/res/` с полным соблюдением `LICENSE-3RD-PARTY` и файлов `.NOTICE` — без закрытых словарей SNOMED CT и UMLS):

| Словарь / файл | Объём и назначение | Лицензия и условия |
| :--- | :--- | :--- |
| **Срез LOINC 2.83** (`loinc_bundle.bin`) | **63 416** активных лабораторных и клинических кодов (без опросников и административных документов) + **1,02+ млн** синонимов из 21 официального языкового варианта LOINC, оси (`COMPONENT`, `PROPERTY`, `TIME_ASPCT`, `SYSTEM`, `SCALE_TYP`, `METHOD_TYP`) и ранги частоты `COMMON_TEST_RANK` | LOINC License (бесплатно, с сохранением уведомления Regenstrief Institute и номера релиза без правки исходных колонок LOINC) |
| **Таблицы переопределений и секций** (`resolver_overrides.tsv`, `panel_terms.tsv`) | Ручные правила для реальных лабораторных формулировок на **русском, чешском и английском** языках, явные блокировки категорий (`!category`, `!condition`, `!ambiguous`, `!uncoded`) и контекстные сокращения внутри панелей (например, `ЧСС` / `HR` внутри секции `ЭКГ`, `pH` и `уд. вес` внутри `Общий анализ мочи`) | Apache-2.0 (собственные + портированные правила) |
| **Спецификация UCUM 2.2** (`ucum-essence.xml` + `unit_tokens.tsv`) | Неизменённый эталонный файл UCUM 2.2 (проверяется по SHA-256 при сборке) + словарь починки реальных лабораторных написаний (`ммоль/л`, `mmol/1`, `мкмоль/л`, `мМЕ/мл`, `10^9/л`, `тыс/мкл`) на **345** канонических единиц в **60** размерностях | UCUM License 1.1 + Apache-2.0 для таблицы синонимов написания |
| **Таблица молярных масс** (`molar_analytes.tsv` + `molar_codes.tsv`) | **166** веществ и **4 156** кодов LOINC с точными молярными массами IUPAC (глюкоза `180.16`, холестерин `386.65`, креатинин `113.12`, билирубин `584.66`, мочевая кислота `168.11`, триглицериды `885.40`, железо `55.845`, электролиты и др.) и явными запретами там, где пересчёт невозможен | Apache-2.0 |
| **Словарь жалоб и состояний ICPC-3** (`icpc3.tsv` + `symptoms_{ru,cs,en}.tsv`, `conditions_{ru,cs,en}.tsv`) | **1 218** кодов компонентов `S` (симптомы) и `D` (диагнозы) ICPC-3 без изменения авторских терминов + наши таблицы разговорных фраз на русском, чешском и английском (с поддержкой `е`/`ё`) | CC BY-ND (для `icpc3.tsv`) + Apache-2.0 (для таблиц фраз) |
| **Формы дозирования лекарств** (`dose_forms.tsv`) | **16** счётных форм в нотации UCUM (`{tablet}`, `{capsule}`, `{drop}`, `{puff}`, `{spray}`, `{patch}`, `{sachet}`, `{ampule}`, `{pill}` и др.) с русскими, чешскими и английскими синонимами (`таб`, `капс`, `кап`, `впрыск`, `tbl`, `kps`) | Apache-2.0 |
| **Внутрииндивидуальная вариабельность EFLM** (`eflm_biological_variation.tsv`) | Коэффициенты внутрииндивидуальной ($CV_I$) и межиндивидуальной ($CV_G$) биологической вариабельности для расчёта персонального интервала `prRI` и порога `RCV` по ключевым лабораторным маркерам | Открытые справочные данные лабораторной медицины |

### 2.2 Компактное представление в памяти без нагрузки на сборщик мусора (`BinaryStringTable`)

Создание миллиона объектов `string` в управляемой куче .NET заняло бы сотни мегабайт памяти при старте демона. Поэтому при сборке проекта словари компилируются в единый бинарный ресурс с проверкой версии и контрольной суммы (`BundleVersion = "loinc-2.83+ucum-2.2+<sha256>"`):

- Все строки хранятся в одном непрерывном массиве UTF-8 байтов (`ReadOnlyMemory<byte>`), а смещения — в массиве `int[]`.
- Поиск выполняется бинарным делением напрямую по срезам `ReadOnlySpan<byte>.SequenceCompareTo(needleUtf8)` (порядок байтов UTF-8 совпадает с порядком кодовых точек Unicode).
- Аллокация строки `Encoding.UTF8.GetString(...)` происходит **только один раз — для уже найденного ответа**. Потребление кучи GC стремится к нулю, время разрешения одного показателя — доли миллисекунды.

---

## 3. Восьмишаговый конвейер стандартизации одного показателя

Каждая строка анализа (из цифровой таблицы PDF, из результата Vision-LLM или из сообщения в чате) проходит строго один и тот же чистый детерминированный конвейер в `AiMedical.ClinicalEngine`:

```mermaid
flowchart LR
    RAW["1. Сырая строка с бланка<br/>name_text, value_text,<br/>unit_text, ref_text, flag_text"] --> FOLD["2. Нормализация ключа имени<br/>NFKC, регистр, снятие номеров строк,<br/>звёздочек и слов 'определение/анализ'"]
    FOLD --> PARSE_VAL["3. Типизация значения и единицы<br/>число + знак (&lt;, &gt;) / порядковое / текст;<br/>починка и перевод единицы в UCUM"]
    PARSE_VAL --> GATE["4. Фильтр невозможного<br/>нет даты, дата в будущем,<br/>процент вне 0..100, NaN"]
    GATE --> RESOLVE["5. Поиск кода LOINC / ICPC-3<br/>1) подтверждённый алиас пользователя<br/>2) таблица секции (panel_terms)<br/>3) ручные правила (overrides)<br/>4) лексический индекс + время пробы + биоматериал"]
    RESOLVE --> VARIANT["6. Согласование с единицей<br/>переключение между массовым и молярным<br/>кодом-близнецом LOINC или честный отказ"]
    VARIANT --> SERIES["7. Привязка к единому ряду series_id<br/>и точный молярный пересчёт (decimal)"]
    SERIES --> STORE["8. Запись в medical.db<br/>оригинал + код + решение + ряд"]
```

### Ключевые правила разрешения неоднозначностей (проверенные на реальных бланках):

1. **Согласование названия и аббревиатуры в скобках (`Глюкоза натощак (GLU)` vs `Глюкоза (HbA1c)`):**
   Обе части разрешаются независимо. Если они указывают на одно и то же вещество — побеждает полное название. Если на два разных теста (`Глюкоза` и `Гликированный гемоглобин`) — движок **отказывается угадывать** и возвращает статус `needs_input` с обоими кандидатами для выбора пользователем.
2. **Учёт момента взятия пробы (`натощак`, `через 2 часа после нагрузки`, `120 мин`, `trough`):**
   Модификатор времени отделяется от названия вещества, ищется код-близнец LOINC именно с этой осью `TIME_ASPCT` / вызовом нагрузки. Если такого кода нет — возвращается честный отказ `timing`, а не код обычного случайного анализа (чтобы инсулин через 2 часа после глюкозы никогда не смешался на графике с тощаковым инсулином!).
3. **Учёт биоматериала (`сыворотка`, `моча`, `цельная кровь`, `ликвор`):**
   Единица измерения имеет право переключить **свойство** (массовую концентрацию `мг/дл` на молярную `ммоль/л`), но **никогда не имеет права молча менять биоматериал**. Например, `Альбумин 30 мг/сут` без указания мочи получит статус `axis_conflict`, чтобы суточная потеря белка с мочой не попала на график сывороточного альбумина крови.
4. **Формула единого ключа временного ряда (`series_id`):**
   - Для распознанных лабораторных и инструментальных показателей:
     `loinc:<COMPONENT>|<SYSTEM>|<TIME>|<SCALE>|dim(<PROPERTY>)`
     где метод измерения схлопывается, а массовые и молярные свойства (`MCnc` и `SCnc`, `MRat` и `SRat`) приводятся к единой размерности (`QCnc`, `QRat`) и выравниваются через молярную массу вещества в базовую единицу профиля пользователя (`SI` для русского/чешского языков: `ммоль/л`, `г/л`, `кг`; `US` при запросе на американском английском).
   - Для симптомов и состояний: `icpc3:<CODE>`.
   - Для ещё не сопоставленных показателей: `local:<name_key>|<unit_ucum>`.

---

## 4. Схема зашифрованной базы пациента `medical.db` (Schema v3 `STRICT`)

Все таблицы создаются в режиме SQLite `STRICT` внутри персонального зашифрованного контейнера SQLCipher `users/{user_id}/medical.db` с обязательной привязкой к `patient_id` (UUIDv7).

### 4.1 Импорт, неизменяемые наблюдения, кодирование и выбор источника за день

```sql
-- 1. Зафиксированный результат извлечения из документа, сообщения или устройства
CREATE TABLE IF NOT EXISTS extractions (
    extraction_id       TEXT    NOT NULL PRIMARY KEY CHECK (length(extraction_id) = 36),
    patient_id          TEXT    NOT NULL REFERENCES patients(patient_id) ON DELETE CASCADE,
    source_kind         TEXT    NOT NULL CHECK (source_kind IN ('document', 'journal_message', 'device_import', 'manual_correction')),
    source_document_id  TEXT    REFERENCES clinical_documents(document_id) ON DELETE SET NULL,
    extractor_tag       TEXT    NOT NULL, -- например: 'rules:pdf-table@v2', 'vlm:gemini-4-carbon@v2', 'llm:journal@v2'
    review_state        TEXT    NOT NULL CHECK (review_state IN ('auto_verified', 'awaiting_user_confirmation', 'user_confirmed', 'rejected')),
    report_date_local   TEXT,             -- YYYY-MM-DD (никогда не выдумывается как "сегодня", если на бланке нет даты)
    date_source         TEXT    NOT NULL CHECK (date_source IN ('specimen_drawn', 'report_printed', 'user_supplied', 'message_timestamp', 'missing')),
    raw_draft_json      TEXT    NOT NULL CHECK (json_valid(raw_draft_json)),
    payload_sha256      TEXT    NOT NULL CHECK (length(payload_sha256) = 64),
    created_at_utc      TEXT    NOT NULL,
    UNIQUE (patient_id, source_kind, payload_sha256)
) STRICT;

-- 2. Единая неизменяемая (append-only) таблица всех наблюдений, измерений, симптомов и находок
CREATE TABLE IF NOT EXISTS observations (
    observation_id          TEXT    NOT NULL PRIMARY KEY CHECK (length(observation_id) = 36),
    patient_id              TEXT    NOT NULL REFERENCES patients(patient_id) ON DELETE CASCADE,
    extraction_id           TEXT    REFERENCES extractions(extraction_id) ON DELETE SET NULL,
    source_document_id      TEXT    REFERENCES clinical_documents(document_id) ON DELETE SET NULL,
    source_page_number      INTEGER CHECK (source_page_number IS NULL OR source_page_number >= 1),
    kind                    TEXT    NOT NULL CHECK (kind IN ('measurement', 'symptom', 'condition', 'clinical_finding', 'note')),
    modality                TEXT    NOT NULL CHECK (modality IN ('lab_report', 'clinical_note_prose', 'device_sensed', 'self_reported', 'manual')),
    panel_heading_text      TEXT    NOT NULL DEFAULT '',
    observed_at_utc         TEXT    NOT NULL,
    observed_end_utc        TEXT    NOT NULL,
    local_date              TEXT    NOT NULL CHECK (length(local_date) = 10), -- YYYY-MM-DD, вычисляется один раз при записи
    timezone_id             TEXT    NOT NULL DEFAULT 'UTC',
    grain                   TEXT    NOT NULL DEFAULT 'instant' CHECK (grain IN ('instant', 'window', 'day')),
    -- Дословные поля с бланка / сообщения (никогда не перезаписываются):
    name_text               TEXT    NOT NULL,
    value_text              TEXT    NOT NULL DEFAULT '',
    unit_text               TEXT    NOT NULL DEFAULT '',
    ref_range_text          TEXT    NOT NULL DEFAULT '',
    printed_flag_text       TEXT    NOT NULL DEFAULT '',
    specimen_text           TEXT    NOT NULL DEFAULT '',
    source_facility_text    TEXT    NOT NULL DEFAULT '',
    -- Типизированный и нормализованный слой (точная десятичная запись + число для SQL-индексов):
    name_key                TEXT    NOT NULL,
    value_kind              TEXT    NOT NULL CHECK (value_kind IN ('quantity', 'ordinal', 'nominal', 'narrative', 'absent')),
    comparator              TEXT    NOT NULL DEFAULT '' CHECK (comparator IN ('', '<', '<=', '>', '>=')),
    value_decimal_text      TEXT,             -- точное представление decimal без потерь
    value_num               REAL,             -- синхронное числовое поле для быстрых диапазонных выборок
    unit_ucum               TEXT    NOT NULL DEFAULT '',
    canonical_value_text    TEXT,             -- значение, переведённое в эталонную единицу ряда (например, ммоль/л)
    canonical_value_num     REAL,
    canonical_unit_ucum     TEXT    NOT NULL DEFAULT '',
    canonical_ref_low_num   REAL,
    canonical_ref_high_num  REAL,
    computed_flag           TEXT    NOT NULL DEFAULT '' CHECK (computed_flag IN ('', 'N', 'L', 'LL', 'H', 'HH')),
    assertion_polarity      TEXT    NOT NULL DEFAULT 'present' CHECK (assertion_polarity IN ('present', 'absent_negated', 'resolved', 'historical')),
    source_priority_class   TEXT    NOT NULL DEFAULT 'lab_verified' CHECK (source_priority_class IN ('lab_verified', 'clinician_prose', 'device_measurer', 'manual_entry', 'profile_echo')),
    fingerprint_sha256      TEXT    NOT NULL CHECK (length(fingerprint_sha256) = 64),
    record_status           TEXT    NOT NULL DEFAULT 'final' CHECK (record_status IN ('final', 'amended', 'entered_in_error')),
    amends_observation_id   TEXT    REFERENCES observations(observation_id) ON DELETE RESTRICT,
    created_at_utc          TEXT    NOT NULL
) STRICT;

-- 3. Текущая привязка наблюдения к коду словаря и единому временному ряду series_id
CREATE TABLE IF NOT EXISTS observation_codings (
    observation_id      TEXT    NOT NULL PRIMARY KEY REFERENCES observations(observation_id) ON DELETE CASCADE,
    patient_id          TEXT    NOT NULL REFERENCES patients(patient_id) ON DELETE CASCADE,
    coding_outcome      TEXT    NOT NULL CHECK (coding_outcome IN ('coded', 'needs_input', 'refused')),
    code_system         TEXT    NOT NULL DEFAULT '' CHECK (code_system IN ('', 'loinc', 'icpc3', 'local')),
    code_value          TEXT    NOT NULL DEFAULT '',
    display_name_en     TEXT    NOT NULL DEFAULT '',
    series_id           TEXT    NOT NULL, -- например: 'loinc:cholesterol.in ldl|Ser/Plas|Pt|Qn|QCnc'
    reason_kind         TEXT    NOT NULL DEFAULT '',
    reason_detail       TEXT    NOT NULL DEFAULT '',
    bundle_version      TEXT    NOT NULL,
    decided_by_rule     TEXT    NOT NULL, -- 'user_alias' | 'panel_term' | 'override' | 'lexical_exact' | 'variant_switch'
    updated_at_utc      TEXT    NOT NULL
) STRICT;

CREATE INDEX IF NOT EXISTS ix_observation_codings_series
    ON observation_codings(patient_id, series_id);

-- 4. Подтверждённые пользователем синонимы ("всегда считать это название кодом X")
CREATE TABLE IF NOT EXISTS user_coding_aliases (
    alias_id            TEXT    NOT NULL PRIMARY KEY CHECK (length(alias_id) = 36),
    patient_id          TEXT    NOT NULL REFERENCES patients(patient_id) ON DELETE CASCADE,
    name_key            TEXT    NOT NULL,
    unit_ucum           TEXT    NOT NULL DEFAULT '',
    target_code_system  TEXT    NOT NULL CHECK (target_code_system IN ('loinc', 'icpc3')),
    target_code_value   TEXT    NOT NULL,
    created_at_utc      TEXT    NOT NULL,
    UNIQUE (patient_id, name_key, unit_ucum)
) STRICT;

-- 5. Выбор главного значения за день (если в один день есть и ручной ввод, и часы, и лаборатория)
CREATE TABLE IF NOT EXISTS series_day_authorities (
    patient_id              TEXT    NOT NULL REFERENCES patients(patient_id) ON DELETE CASCADE,
    series_id               TEXT    NOT NULL,
    local_date              TEXT    NOT NULL,
    elected_observation_id  TEXT    NOT NULL REFERENCES observations(observation_id) ON DELETE CASCADE,
    election_rule           TEXT    NOT NULL, -- лаборатория > прямое измерение прибора > ручной ввод > эхо профиля
    updated_at_utc          TEXT    NOT NULL,
    PRIMARY KEY (patient_id, series_id, local_date)
) STRICT;
```

### 4.2 Полноценная модель лекарств и добавок (отдельно от измерений)

Как доказано в архитектуре `Mirobody`, приём лекарства — это **процесс со своим жизненным циклом**, а не точечное измерение:

```sql
-- План и курсы терапии (старт -> изменение дозы -> пауза / отмена -> новый курс)
CREATE TABLE IF NOT EXISTS medication_plans (
    plan_id                 TEXT    NOT NULL PRIMARY KEY CHECK (length(plan_id) = 36),
    patient_id              TEXT    NOT NULL REFERENCES patients(patient_id) ON DELETE CASCADE,
    concept_key             TEXT    NOT NULL, -- 'rxnorm:<cui>' или 'text:<hash>' (кодированные и текстовые никогда не сливаются молча!)
    display_name            TEXT    NOT NULL,
    canonical_generic_en    TEXT,
    dose_amount_text        TEXT,             -- точный decimal, например '500'
    dose_unit_ucum          TEXT,             -- 'mg', 'ug', '{tablet}', '{capsule}', '[IU]'
    schedule_grammar_json   TEXT    NOT NULL CHECK (json_valid(schedule_grammar_json)), -- кратность, дни недели, связь с едой
    lifecycle_status        TEXT    NOT NULL CHECK (lifecycle_status IN ('active', 'paused', 'stopped', 'completed')),
    started_date            TEXT    NOT NULL,
    ended_date              TEXT,
    stop_reason             TEXT,             -- например: 'побочный эффект: миалгия', 'курс завершён'
    washout_window_hours    INTEGER NOT NULL DEFAULT 0,
    lab_interference_tags   TEXT    NOT NULL DEFAULT '[]' CHECK (json_valid(lab_interference_tags)),
    source_document_id      TEXT    REFERENCES clinical_documents(document_id) ON DELETE SET NULL,
    created_at_utc          TEXT    NOT NULL,
    updated_at_utc          TEXT    NOT NULL
) STRICT;

-- Фактические отметки приёма/пропуска (приверженность считается на лету от часов, а не хранится числом)
CREATE TABLE IF NOT EXISTS medication_dose_events (
    dose_event_id           TEXT    NOT NULL PRIMARY KEY CHECK (length(dose_event_id) = 36),
    plan_id                 TEXT    NOT NULL REFERENCES medication_plans(plan_id) ON DELETE CASCADE,
    patient_id              TEXT    NOT NULL REFERENCES patients(patient_id) ON DELETE CASCADE,
    local_date              TEXT    NOT NULL,
    slot_index              INTEGER NOT NULL DEFAULT 0,
    event_outcome           TEXT    NOT NULL CHECK (event_outcome IN ('taken', 'skipped')),
    recorded_at_utc         TEXT    NOT NULL,
    UNIQUE (plan_id, local_date, slot_index)
) STRICT;
```

### 4.3 Временной граф клинических событий (`clinical_timeline_events`)

Чтобы агент мгновенно находил причинно-следственные связи во времени (подход *Mount Sinai, Nature Medicine 2026*), все значимые переходы агрегируются в единый индексированный граф событий пациента:

```sql
CREATE TABLE IF NOT EXISTS clinical_timeline_events (
    event_id                TEXT    NOT NULL PRIMARY KEY CHECK (length(event_id) = 36),
    patient_id              TEXT    NOT NULL REFERENCES patients(patient_id) ON DELETE CASCADE,
    event_date              TEXT    NOT NULL, -- YYYY-MM-DD
    event_kind              TEXT    NOT NULL CHECK (event_kind IN (
                                'lab_abnormal_or_rcv_shift',
                                'medication_started',
                                'medication_dose_changed',
                                'medication_stopped',
                                'symptom_onset',
                                'symptom_resolved',
                                'diagnosis_recorded',
                                'procedure_or_imaging',
                                'clinician_followup_plan',
                                'training_load_spike_or_pain'
                            )),
    series_or_concept_key   TEXT    NOT NULL, -- series_id, concept_key или icpc3 код
    polarity                TEXT    NOT NULL DEFAULT 'present' CHECK (polarity IN ('present', 'absent_negated', 'resolved')),
    headline_scrubbed       TEXT    NOT NULL, -- краткое обезличенное описание факта
    structured_payload_json TEXT    NOT NULL DEFAULT '{}' CHECK (json_valid(structured_payload_json)),
    source_rid              TEXT    NOT NULL, -- точная ссылка: 'obs:<id>', 'med:<id>', 'doc:<id>#p2', 'wset:<id>'
    created_at_utc          TEXT    NOT NULL
) STRICT;

CREATE INDEX IF NOT EXISTS ix_timeline_events_patient_date
    ON clinical_timeline_events(patient_id, event_date DESC, event_kind);
```

Благодаря этому индексу запрос *«покажи всё, что менялось у пациента за 90 дней до и 30 дней после скачка АЛТ или падения ферритина»* выполняется за **один индексированный SQL-запрос (< 2 мс)** без перебора сырых текстов документов.
