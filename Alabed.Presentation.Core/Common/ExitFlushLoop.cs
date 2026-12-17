namespace Alabed.Presentation.Core.Common;

/// <summary>What the owner picked when the last autosave flush failed at exit.</summary>
public enum ExitChoice { Retry, CloseWithoutSaving, StayOpen }

/// <summary>
/// The exit decision loop, kept out of WPF so it can be tested: flush; if it fails, ask; Retry flushes again,
/// StayOpen returns false (the app stays open, nothing is sacrificed), CloseWithoutSaving returns true (explicit).
/// A failed flush never touches the previous good snapshot, so closing loses only the last edits.
/// </summary>
public static class ExitFlushLoop
{
    /// <param name="flushFailed">Runs the flush; true when it failed (an exception counts as failure).</param>
    /// <param name="ask">Asks the owner what to do after a failure.</param>
    /// <returns>true = proceed to close; false = stay open.</returns>
    public static async Task<bool> RunAsync(Func<Task<bool>> flushFailed, Func<ExitChoice> ask)
    {
        while (true)
        {
            bool failed;
            try { failed = await flushFailed(); } catch (Exception) { failed = true; }
            if (!failed) return true;
            switch (ask())
            {
                case ExitChoice.Retry: continue;
                case ExitChoice.CloseWithoutSaving: return true;
                default: return false;
            }
        }
    }
}
