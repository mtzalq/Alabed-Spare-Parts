namespace Alabed.Presentation.Core.Common;

/// <summary>
/// Lightweight autosave engine (39696072 "متجهدش ولا ترهق الكمبيوتر"):
/// one debounce that rearms on each edit — no ticking background timer; an idle screen costs nothing.
/// Saves run one at a time through a single gate, and only the latest edit state ever saves, so an
/// older save can never overwrite a newer one. Posting, deleting or starting over bumps the epoch:
/// a save that was already in flight re-checks the epoch inside the gate and aborts before any side
/// effect, so posted or discarded work cannot be resurrected by a pending autosave.
/// </summary>
public sealed class AutosaveScheduler
{
    private readonly Func<CancellationToken, Task> save;
    private int version;
    private long epoch;
    private CancellationTokenSource? cts;
    private readonly SemaphoreSlim gate = new(1, 1);

    public AutosaveScheduler(Func<CancellationToken, Task> save, int debounceMs = 3000)
    { this.save = save; Debounce = TimeSpan.FromMilliseconds(debounceMs); }

    /// <summary>The typing pause after which one save runs. Mutable so tests can shorten it.</summary>
    public TimeSpan Debounce { get; set; }

    /// <summary>An edit happened: (re)arm the single debounce. One pending delay at most; each keystroke replaces it.</summary>
    public void Touch()
    {
        var v = Interlocked.Increment(ref version);
        var old = Interlocked.Exchange(ref cts, new CancellationTokenSource());
        try { old?.Cancel(); } catch (ObjectDisposedException) { }
        _ = RunDebouncedAsync(v, cts.Token);
    }

    private async Task RunDebouncedAsync(int v, CancellationToken ct)
    {
        try { await Task.Delay(Debounce, ct); }
        catch (OperationCanceledException) { return; }   // a newer keystroke replaced this pause
        await SaveInsideGateAsync(v, Interlocked.Read(ref epoch));
    }

    /// <summary>Posting / deleting / starting over: pending debounces die here, in-flight saves abort at their next check.</summary>
    public void Invalidate()
    {
        Interlocked.Increment(ref epoch);
        try { Interlocked.Exchange(ref cts, null)?.Cancel(); } catch (ObjectDisposedException) { }
    }

    /// <summary>Mutations call this after Invalidate: it returns once no save is inside the gate, so the mutation lands after any in-flight save, never interleaved with it.</summary>
    public async Task WaitIdleAsync()
    {
        await gate.WaitAsync();
        gate.Release();
    }

    /// <summary>Normal exit: run one last save right now if anything changed. A failure reaches the caller so the shell can report it.</summary>
    public async Task FlushAsync()
    {
        try { Interlocked.Exchange(ref cts, null)?.Cancel(); } catch (ObjectDisposedException) { }
        await SaveInsideGateAsync(Interlocked.Increment(ref version), Interlocked.Read(ref epoch));
    }

    private async Task SaveInsideGateAsync(int v, long e)
    {
        await gate.WaitAsync();
        try
        {
            // a newer edit rescheduled this save, or an invalidate landed while we waited: nothing to do
            if (e == Interlocked.Read(ref epoch) && v == Volatile.Read(ref version))
                await save(CancellationToken.None);
        }
        finally { gate.Release(); }
    }
}
