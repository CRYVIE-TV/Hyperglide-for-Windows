namespace Hyperglide;

/// <summary>Local speech engines. Both run entirely on this PC, so upstream's Apple Speech recipient and its consent
/// do not exist on Windows. WhisperTurbo replaces upstream's Cohere option ("best").</summary>
public enum VoiceAccuracy { ParakeetV3, WhisperTurbo }

/// <summary>What ends an utterance in a conversation: real quiet at the microphone, or a fixed pause.</summary>
public enum VoiceCommitMode { Auto, Fixed }

/// <summary>How readily "Jarvis" is recognized. High also hears it in the middle of speech and takes similar words for it.</summary>
public enum WakeSensitivity { Low, Normal, High }
