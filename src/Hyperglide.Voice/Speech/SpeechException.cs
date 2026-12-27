namespace Hyperglide.Voice;

public enum SpeechProblem { MicrophoneDenied, MicrophoneMuted, NoInputDevice, ModelMissing, ModelNotReady, LanguageUnsupported, EngineFailed }

/// <summary>Why listening couldn't start; Message is localized and ready to show. For ModelMissing and ModelNotReady
/// the way out is Settings › Voice.</summary>
public sealed class SpeechException(SpeechProblem problem, string detail = "") : Exception(problem switch
{
    SpeechProblem.MicrophoneDenied => L10n.Tr("speech.error.mic_denied"),
    SpeechProblem.MicrophoneMuted => L10n.Tr("speech.error.mic_muted"),
    SpeechProblem.NoInputDevice => L10n.Tr("speech.error.no_input"),
    SpeechProblem.ModelMissing => L10n.Tr("speech.error.model_missing"),
    SpeechProblem.ModelNotReady => L10n.Tr("speech.error.local_not_ready"),
    SpeechProblem.LanguageUnsupported => L10n.Tr("speech.error.language_unsupported"),
    _ => L10n.Format("speech.error.engine_failed", detail),
})
{
    public SpeechProblem Problem => problem;
}
