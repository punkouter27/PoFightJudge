using PoFightJudge.Client.Layout.Components;
using PoFightJudge.Shared.Models;

namespace PoFightJudge.Client.Services;

/// <summary>
/// Runtime user preferences with sensible defaults: stage effects and detailed analysis on, medium topic heat,
/// Referee hosting by default, server transcription (no 41 MB model download), and safe 1P mic review before send.
/// </summary>
public sealed class Preferences
{
    public bool Effects { get; set; } = true;

    public TopicField.Heat Heat { get; set; } = TopicField.Heat.Medium;

    public HostPersonaId Host { get; set; } = HostPersonaId.Referee;

    public bool Detailed { get; set; } = true;

    /// <summary>Mutes spoken TTS playback during WATCH play and replays.</summary>
    public bool Muted { get; set; }

    /// <summary>When false (default), 1P voice transcription fills the reply box for review instead of auto-sending.</summary>
    public bool HandsFreeAutoSend { get; set; }

    /// <summary>When true (default), 1P turns open the microphone automatically; can be switched off in Settings.</summary>
    public bool AutoListen { get; set; } = true;
}
