using CodeShellManager.Services;
using Xunit;

namespace CodeShellManager.Tests;

/// <summary><see cref="ClipboardPaste.Decide"/>: what Ctrl+V does for each clipboard content.</summary>
public class ClipboardPasteTests
{
    [Fact]
    public void Text_is_pasted_as_before() =>
        Assert.Equal(ClipboardPasteAction.PasteText, ClipboardPaste.Decide(hasText: true, hasImage: false, hasFiles: false));

    [Fact]
    public void A_screenshot_forwards_ctrl_v_so_the_agent_reads_the_image_itself() =>
        Assert.Equal(ClipboardPasteAction.ForwardKey, ClipboardPaste.Decide(hasText: false, hasImage: true, hasFiles: false));

    [Fact]
    public void Copied_files_forward_ctrl_v() =>
        Assert.Equal(ClipboardPasteAction.ForwardKey, ClipboardPaste.Decide(hasText: false, hasImage: false, hasFiles: true));

    [Fact]
    public void Text_wins_over_an_image_that_carries_text_too() =>
        Assert.Equal(ClipboardPasteAction.PasteText, ClipboardPaste.Decide(hasText: true, hasImage: true, hasFiles: false));

    [Fact]
    public void An_empty_clipboard_does_nothing() =>
        Assert.Equal(ClipboardPasteAction.None, ClipboardPaste.Decide(hasText: false, hasImage: false, hasFiles: false));

    [Fact]
    public void The_forwarded_key_is_exactly_ctrl_v() =>
        Assert.Equal("\u0016", ClipboardPaste.CtrlV);
}
