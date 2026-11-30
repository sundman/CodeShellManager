namespace CodeShellManager.Services;

/// <summary>What a paste gesture (Ctrl+V, Ctrl+Shift+V, right-click) does with the clipboard.</summary>
public enum ClipboardPasteAction
{
    /// <summary>Nothing pasteable: do nothing.</summary>
    None,
    /// <summary>Paste the clipboard text through xterm, so bracketed paste applies.</summary>
    PasteText,
    /// <summary>
    /// Send the Ctrl+V keystroke itself (0x16) to the program. For an image or copied files
    /// there is no text to paste, and agent CLIs (Copilot CLI, Claude Code) read the system
    /// clipboard themselves when they receive Ctrl+V — the way image paste works in Windows
    /// Terminal. Swallowing the key, as all pastes once did, made image paste impossible.
    /// </summary>
    ForwardKey,
}

/// <summary>
/// The rule behind the paste gestures — WPF-free so it is tested
/// (<c>ClipboardPasteTests</c>). See "Clipboard and image paste" in CLAUDE.md.
/// </summary>
public static class ClipboardPaste
{
    /// <summary>The only keystroke the page may ask to have forwarded: Ctrl+V.</summary>
    public const string CtrlV = "\u0016";

    public static ClipboardPasteAction Decide(bool hasText, bool hasImage, bool hasFiles)
    {
        // Text wins: a browser "copy image" often carries a URL or alt text alongside, and a
        // shell user who copied text expects that text — as before.
        if (hasText) return ClipboardPasteAction.PasteText;
        if (hasImage || hasFiles) return ClipboardPasteAction.ForwardKey;
        return ClipboardPasteAction.None;
    }
}
