namespace AiMedical.Harness.Clinical;

/// <summary>Reference constructed from verified literature metadata.</summary>
/// <param name="Label">Short reference label.</param>
/// <param name="Link">Canonical source URI.</param>
public sealed record ClinicalSource(string Label, Uri Link);
