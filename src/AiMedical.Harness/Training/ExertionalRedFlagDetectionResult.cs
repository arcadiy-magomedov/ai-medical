namespace AiMedical.Harness.Training;

/// <summary>
/// Deterministic exertional red-flag screening result for Personal Trainer turns.
/// </summary>
/// <param name="IsTriggered">True when one or more acute exertional red-flag symptoms were detected.</param>
/// <param name="TriggerCodes">Ordered machine-readable exertional red-flag codes.</param>
public sealed record ExertionalRedFlagDetectionResult(
    bool IsTriggered,
    IReadOnlyList<string> TriggerCodes);
