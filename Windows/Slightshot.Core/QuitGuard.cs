namespace Slightshot.Core;

public enum QuitPromptKind
{
    None,
    UnsavedScreenshot,
    UnsavedRecording
}

public enum QuitResolution
{
    Cancel,
    CopyAndQuit,
    SaveAndQuit,
    DiscardAndQuit
}

public static class QuitGuard
{
    public static QuitPromptKind Evaluate(bool hasAnnotatedOverlay, bool hasUnsavedRecordingOrEditor)
    {
        if (hasUnsavedRecordingOrEditor) return QuitPromptKind.UnsavedRecording;
        if (hasAnnotatedOverlay) return QuitPromptKind.UnsavedScreenshot;
        return QuitPromptKind.None;
    }
}
