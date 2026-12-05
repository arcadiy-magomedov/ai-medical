using System.Collections.Frozen;
using System.Globalization;

namespace AiMedical.Domain.Ui;

/// <summary>
/// Deterministic C# validator enforcing exact <see cref="decimal"/> UCUM bounds, <c>"unanswered"</c> tri-state preservation,
/// catalog option membership, and closed anatomical zone bounds (<c>SPEC-13</c> Section 4.1, <c>F13</c>).
/// </summary>
public static class IntakeSubmissionValidator
{
    private static readonly FrozenDictionary<string, (decimal Min, decimal Max)> _hardUcumBounds =
        new Dictionary<string, (decimal Min, decimal Max)>(StringComparer.Ordinal)
        {
            ["Cel"] = (25.0m, 44.0m),
            ["kg"] = (0.3m, 450.0m),
            ["cm"] = (20.0m, 260.0m),
            ["mm[Hg]"] = (30m, 300m),
            ["/min"] = (15m, 260m),
            ["mg/dL"] = (10.0m, 1500.0m),
            ["mmol/L"] = (0.5m, 85.0m),
            ["d"] = (0m, 3650m),
            ["h"] = (0m, 720m),
        }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>
    /// Validates an untrusted <see cref="RawIntakeSubmissionDto"/> against the stored <see cref="UiSurfaceSpecDto"/>.
    /// </summary>
    /// <param name="spec">Authoritative surface specification.</param>
    /// <param name="submission">Client-submitted answers.</param>
    /// <param name="referenceToday">Current UTC date for calendar bounds.</param>
    /// <returns>Deterministic <see cref="IntakeSubmissionValidationResult"/>.</returns>
    public static IntakeSubmissionValidationResult Validate(
        UiSurfaceSpecDto spec,
        RawIntakeSubmissionDto submission,
        DateOnly referenceToday)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(submission);

        List<string> errors = [];
        if (spec.Mode != UiSurfaceMode.Collect || spec.PrimaryKind != UiPrimaryKind.IntakeForm)
        {
            return new IntakeSubmissionValidationResult(false, null, ["SURFACE_NOT_COLLECT_INTAKE"]);
        }

        List<ValidatedIntakeAnswerItemDto> validatedAnswers = ValidateFormFields(
            spec.FormGroup, submission.Answers ?? [], referenceToday, errors);
        List<string> validatedZones = ValidateBodyMapZones(
            spec.BodyMapSelector, submission.SelectedBodyZones ?? [], errors);

        if (errors.Count > 0)
        {
            return new IntakeSubmissionValidationResult(false, null, errors);
        }

        return new IntakeSubmissionValidationResult(
            true,
            new ValidatedIntakePayloadDto(validatedAnswers, validatedZones),
            []);
    }

    private static List<ValidatedIntakeAnswerItemDto> ValidateFormFields(
        FormGroupBlockDto? formGroup,
        IReadOnlyList<RawIntakeFieldAnswerDto> rawAnswers,
        DateOnly referenceToday,
        List<string> errors)
    {
        Dictionary<string, IntakeFieldSpecDto> specsById = formGroup?.Fields
            .ToDictionary(static f => f.FieldId, StringComparer.Ordinal)
            ?? new Dictionary<string, IntakeFieldSpecDto>(StringComparer.Ordinal);

        Dictionary<string, RawIntakeFieldAnswerDto> submittedById = new(StringComparer.Ordinal);
        foreach (RawIntakeFieldAnswerDto raw in rawAnswers)
        {
            if (string.IsNullOrWhiteSpace(raw.FieldId) || !specsById.ContainsKey(raw.FieldId))
            {
                errors.Add($"UNKNOWN_FIELD_ID:{raw.FieldId}");
                continue;
            }

            if (!submittedById.TryAdd(raw.FieldId, raw))
            {
                errors.Add($"DUPLICATE_FIELD_ID:{raw.FieldId}");
            }
        }

        List<ValidatedIntakeAnswerItemDto> results = [];
        if (formGroup is null)
        {
            return results;
        }

        foreach (IntakeFieldSpecDto fieldSpec in formGroup.Fields)
        {
            _ = submittedById.TryGetValue(fieldSpec.FieldId, out RawIntakeFieldAnswerDto? raw);
            ValidatedIntakeAnswerItemDto? item = ValidateSingleField(fieldSpec, raw, referenceToday, errors);
            if (item is not null)
            {
                results.Add(item);
            }
        }

        return results;
    }

    private static ValidatedIntakeAnswerItemDto? ValidateSingleField(
        IntakeFieldSpecDto spec,
        RawIntakeFieldAnswerDto? raw,
        DateOnly referenceToday,
        List<string> errors) =>
        spec.Kind switch
        {
            IntakeFieldKind.ShortText or IntakeFieldKind.LongText => ValidateTextField(spec, raw, errors),
            IntakeFieldKind.DecimalQuantity => ValidateDecimalField(spec, raw, errors),
            IntakeFieldKind.ScaleZeroToTen => ValidateScaleField(spec, raw, errors),
            IntakeFieldKind.TriStateBoolean => ValidateTriStateField(spec, raw, errors),
            IntakeFieldKind.SingleSelect => ValidateSingleSelectField(spec, raw, errors),
            IntakeFieldKind.MultiSelect => ValidateMultiSelectField(spec, raw, errors),
            IntakeFieldKind.LocalDate => ValidateLocalDateField(spec, raw, referenceToday, errors),
            _ => null,
        };

    private static ValidatedIntakeAnswerItemDto? ValidateTextField(
        IntakeFieldSpecDto spec,
        RawIntakeFieldAnswerDto? raw,
        List<string> errors)
    {
        int cap = spec.Kind == IntakeFieldKind.ShortText ? 200 : 800;
        if (spec.MaxLength is int configuredCap)
        {
            cap = Math.Min(cap, configuredCap);
        }

        string trimmed = raw?.TextValue?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
        {
            if (spec.Required)
            {
                errors.Add($"REQUIRED_FIELD_MISSING:{spec.FieldId}");
            }

            return null;
        }

        if (trimmed.Length > cap)
        {
            errors.Add($"TEXT_MAX_LENGTH_EXCEEDED:{spec.FieldId}");
            return null;
        }

        return new ValidatedIntakeAnswerItemDto(spec.FieldId, spec.TemplateId, spec.Kind, TextValue: trimmed);
    }

    private static ValidatedIntakeAnswerItemDto? ValidateDecimalField(
        IntakeFieldSpecDto spec,
        RawIntakeFieldAnswerDto? raw,
        List<string> errors)
    {
        string? rawText = raw?.DecimalValueText?.Trim();
        if (string.IsNullOrEmpty(rawText))
        {
            if (spec.Required)
            {
                errors.Add($"REQUIRED_FIELD_MISSING:{spec.FieldId}");
            }

            return null;
        }

        if (spec.CanonicalUcumUnit is null || !_hardUcumBounds.TryGetValue(spec.CanonicalUcumUnit, out (decimal HardMin, decimal HardMax) hard))
        {
            errors.Add($"UNSUPPORTED_UCUM_UNIT:{spec.FieldId}");
            return null;
        }

        if (!decimal.TryParse(rawText, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal val))
        {
            errors.Add($"INVALID_DECIMAL_TEXT:{spec.FieldId}");
            return null;
        }

        decimal minBound = decimal.TryParse(spec.MinDecimalText, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal specMin)
            ? Math.Max(hard.HardMin, specMin)
            : hard.HardMin;
        decimal maxBound = decimal.TryParse(spec.MaxDecimalText, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal specMax)
            ? Math.Min(hard.HardMax, specMax)
            : hard.HardMax;

        if (val < minBound || val > maxBound)
        {
            errors.Add($"DECIMAL_OUT_OF_BOUNDS:{spec.FieldId}");
            return null;
        }

        return new ValidatedIntakeAnswerItemDto(
            spec.FieldId,
            spec.TemplateId,
            spec.Kind,
            DecimalValueText: val.ToString(CultureInfo.InvariantCulture),
            CanonicalUcumUnit: spec.CanonicalUcumUnit);
    }

    private static ValidatedIntakeAnswerItemDto? ValidateScaleField(
        IntakeFieldSpecDto spec,
        RawIntakeFieldAnswerDto? raw,
        List<string> errors)
    {
        if (raw?.ScaleValue is not int scale)
        {
            if (spec.Required)
            {
                errors.Add($"REQUIRED_FIELD_MISSING:{spec.FieldId}");
            }

            return null;
        }

        if (scale is < 0 or > 10)
        {
            errors.Add($"SCALE_OUT_OF_RANGE:{spec.FieldId}");
            return null;
        }

        return new ValidatedIntakeAnswerItemDto(spec.FieldId, spec.TemplateId, spec.Kind, ScaleValue: scale);
    }

    private static ValidatedIntakeAnswerItemDto ValidateTriStateField(
        IntakeFieldSpecDto spec,
        RawIntakeFieldAnswerDto? raw,
        List<string> errors)
    {
        string token = string.IsNullOrWhiteSpace(raw?.TriStateValue) ? "unanswered" : raw.TriStateValue.Trim();
        TriStateAnswer? parsed = token switch
        {
            "unanswered" => TriStateAnswer.Unanswered,
            "yes" => TriStateAnswer.Yes,
            "no" => TriStateAnswer.No,
            "unsure" => TriStateAnswer.Unsure,
            _ => null,
        };

        if (parsed is null)
        {
            errors.Add($"INVALID_TRI_STATE_VALUE:{spec.FieldId}");
            return new ValidatedIntakeAnswerItemDto(spec.FieldId, spec.TemplateId, spec.Kind, TriStateValue: TriStateAnswer.Unanswered);
        }

        if (spec.Required && parsed.Value == TriStateAnswer.Unanswered)
        {
            errors.Add($"REQUIRED_FIELD_MISSING:{spec.FieldId}");
        }

        return new ValidatedIntakeAnswerItemDto(spec.FieldId, spec.TemplateId, spec.Kind, TriStateValue: parsed.Value);
    }

    private static ValidatedIntakeAnswerItemDto? ValidateSingleSelectField(
        IntakeFieldSpecDto spec,
        RawIntakeFieldAnswerDto? raw,
        List<string> errors)
    {
        string? choice = raw?.SelectedOptionId?.Trim();
        if (string.IsNullOrEmpty(choice))
        {
            if (spec.Required)
            {
                errors.Add($"REQUIRED_FIELD_MISSING:{spec.FieldId}");
            }

            return null;
        }

        bool allowed = spec.Options?.Any(o => string.Equals(o.OptionId, choice, StringComparison.Ordinal)) ?? false;
        if (!allowed)
        {
            errors.Add($"INVALID_OPTION_ID:{spec.FieldId}");
            return null;
        }

        return new ValidatedIntakeAnswerItemDto(spec.FieldId, spec.TemplateId, spec.Kind, SelectedOptionId: choice);
    }

    private static ValidatedIntakeAnswerItemDto? ValidateMultiSelectField(
        IntakeFieldSpecDto spec,
        RawIntakeFieldAnswerDto? raw,
        List<string> errors)
    {
        IReadOnlyList<string>? selected = raw?.SelectedOptionIds;
        if (selected is null || selected.Count == 0)
        {
            if (spec.Required)
            {
                errors.Add($"REQUIRED_FIELD_MISSING:{spec.FieldId}");
            }

            return null;
        }

        if (selected.Count > 12)
        {
            errors.Add($"MULTI_SELECT_MAX_ITEMS_EXCEEDED:{spec.FieldId}");
            return null;
        }

        HashSet<string> allowed = spec.Options?.Select(static o => o.OptionId).ToHashSet(StringComparer.Ordinal)
            ?? new HashSet<string>(StringComparer.Ordinal);
        List<string> distinct = [];
        foreach (string id in selected)
        {
            if (!allowed.Contains(id))
            {
                errors.Add($"INVALID_OPTION_ID:{spec.FieldId}");
                return null;
            }

            if (!distinct.Contains(id, StringComparer.Ordinal))
            {
                distinct.Add(id);
            }
        }

        return new ValidatedIntakeAnswerItemDto(spec.FieldId, spec.TemplateId, spec.Kind, SelectedOptionIds: distinct);
    }

    private static ValidatedIntakeAnswerItemDto? ValidateLocalDateField(
        IntakeFieldSpecDto spec,
        RawIntakeFieldAnswerDto? raw,
        DateOnly referenceToday,
        List<string> errors)
    {
        string? iso = raw?.LocalDateIso?.Trim();
        if (string.IsNullOrEmpty(iso))
        {
            if (spec.Required)
            {
                errors.Add($"REQUIRED_FIELD_MISSING:{spec.FieldId}");
            }

            return null;
        }

        if (!DateOnly.TryParseExact(iso, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly parsed))
        {
            errors.Add($"INVALID_LOCAL_DATE:{spec.FieldId}");
            return null;
        }

        DateOnly maxAllowed = referenceToday.AddDays(1);
        DateOnly minAllowed = DateOnly.TryParseExact(spec.MinDateIso, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly specMin)
            ? specMin
            : referenceToday.AddYears(-120);

        if (parsed > maxAllowed || parsed < minAllowed)
        {
            errors.Add($"LOCAL_DATE_OUT_OF_BOUNDS:{spec.FieldId}");
            return null;
        }

        return new ValidatedIntakeAnswerItemDto(spec.FieldId, spec.TemplateId, spec.Kind, LocalDateIso: parsed.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
    }

    private static List<string> ValidateBodyMapZones(
        BodyMapSelectorBlockDto? selector,
        IReadOnlyList<string> rawZones,
        List<string> errors)
    {
        if (rawZones.Count == 0)
        {
            return [];
        }

        if (selector is null)
        {
            errors.Add("BODY_MAP_NOT_ENABLED");
            return [];
        }

        if (rawZones.Count > selector.MaxSelections)
        {
            errors.Add("BODY_MAP_MAX_SELECTIONS_EXCEEDED");
            return [];
        }

        List<string> distinct = [];
        foreach (string zone in rawZones)
        {
            if (!IntakeQuestionCatalog.AllowedBodyZoneSet.Contains(zone))
            {
                errors.Add($"INVALID_BODY_ZONE:{zone}");
                return [];
            }

            if (!distinct.Contains(zone, StringComparer.Ordinal))
            {
                distinct.Add(zone);
            }
        }

        return distinct;
    }
}
