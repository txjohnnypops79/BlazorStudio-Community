using BlazorStudio.Core.Services;
using Photino.NET;

namespace BlazorStudio.Photino;

/// <summary>
/// Stops the window from closing while Studio has unsaved work.
///
/// How it works:
/// 1. You click the close button. Photino calls OnWindowClosing.
/// 2. The first time, we say "don't close yet" and ask Studio in the background.
/// 3. If Studio says it's OK (saved, or you chose to discard), we close the window ourselves.
/// 4. That second close comes back through OnWindowClosing, and this time we let it go.
/// </summary>
internal sealed class StudioWindowCloser
{
    private readonly PhotinoWindow window;
    private readonly WorkspaceCloseGuard closeGuard;

    // True once Studio has said the window may close.
    private bool closeApproved;

    // True while we are waiting for Studio's answer, so a second click doesn't ask twice.
    private bool waitingForAnswer;

    public StudioWindowCloser(PhotinoWindow window, WorkspaceCloseGuard closeGuard)
    {
        this.window = window;
        this.closeGuard = closeGuard;
    }

    /// <summary>Photino calls this when the window is about to close.</summary>
    /// <returns>true keeps the window open, false lets it close.</returns>
    public bool OnWindowClosing(object sender, EventArgs e)
    {
        if (closeApproved)
        {
            return false;
        }

        if (!waitingForAnswer)
        {
            _ = AskStudioThenCloseAsync();
        }

        return true;
    }

    private async Task AskStudioThenCloseAsync()
    {
        waitingForAnswer = true;
        try
        {
            bool okToClose = await closeGuard.RequestCloseAsync();
            if (okToClose)
            {
                closeApproved = true;
                window.Close();
            }
        }
        catch (Exception ex)
        {
            string message = "The workspace could not close safely. Your source edits are still open.\n\n" + ex.Message;
            window.ShowMessage("Blazor Studio", message, PhotinoDialogButtons.Ok, PhotinoDialogIcon.Warning);
        }
        finally
        {
            waitingForAnswer = false;
        }
    }
}
