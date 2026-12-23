using AiMedical.Domain.Primitives;
using AiMedical.Domain.Ui;
using AiMedical.Harness.Abstractions;

namespace AiMedical.Harness.Clinical;

/// <summary>One turn. Only the message and sanitized attachments originate from the client.</summary>
/// <param name="Message">Text or final transcript, not a transport envelope.</param>
public sealed record ClinicalConversationRequest(string Message)
{
    /// <summary>Patient text, including an empty caption when images are supplied.</summary>
    public string Message { get; } = Message ?? throw new ArgumentNullException(nameof(Message));

    /// <summary>Previous server checkpoint, loaded for the authorized patient and conversation only.</summary>
    public ClinicalConversationState? PreviousConversation { get; init; }

    /// <summary>Host-selected verified documents that must be available to answer this turn, scoped to the authenticated patient.</summary>
    public IReadOnlyList<Guid> FocusDocumentIds { get; init; } = [];

    /// <summary>Optional in-memory image observations.</summary>
    public IReadOnlyList<AgentImageAttachment>? Images { get; init; }

    /// <summary>Additional household aliases to scrub.</summary>
    public IReadOnlyCollection<string>? KnownPatientNames { get; init; }

    /// <summary>Optional clinical focus hint.</summary>
    public SpecialistPersonaKind PreferredPersona { get; init; } = SpecialistPersonaKind.GeneralPhysician;

    /// <summary>Optional non-clinical progress events.</summary>
    public ITurnProgressSink? Progress { get; init; }

    /// <summary>Optional callback for interactive clarification.</summary>
    public IElicitationBridge? Clarification { get; init; }

    /// <summary>Opt into structured intake requests instead of ordinary conversational questions.</summary>
    public bool SupportsForms { get; init; }

    /// <summary>Validated answers when resuming structured intake.</summary>
    public PatientIntakeSubmissionRecord? Intake { get; init; }

    /// <summary>Saved routing state for a resumed intake.</summary>
    public ClinicalTriagePlanDto? Triage { get; init; }
}
