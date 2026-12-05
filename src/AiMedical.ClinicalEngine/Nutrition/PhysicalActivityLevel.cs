namespace AiMedical.ClinicalEngine.Nutrition;

/// <summary>
/// Standardized Physical Activity Level (PAL) multiplier tiers for Total Energy Expenditure (<c>SPEC-14</c>).
/// </summary>
public enum PhysicalActivityLevel
{
    /// <summary>
    /// Sedentary desk/home lifestyle (<c>PAL = 1.20</c>).
    /// </summary>
    Sedentary = 0,

    /// <summary>
    /// Light daily movement or 1–2 light sessions/week (<c>PAL = 1.375</c>).
    /// </summary>
    LightlyActive = 1,

    /// <summary>
    /// Moderate daily activity or 3–4 moderate sessions/week (<c>PAL = 1.55</c>).
    /// </summary>
    ModeratelyActive = 2,

    /// <summary>
    /// High daily physical activity or 5–6 vigorous sessions/week (<c>PAL = 1.725</c>).
    /// </summary>
    Active = 3,

    /// <summary>
    /// Heavy physical labor or twice-daily athletic training (<c>PAL = 1.90</c>).
    /// </summary>
    VeryActive = 4,
}
