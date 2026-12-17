using Alabed.Presentation.Core.Common;
using Shouldly;
using Xunit;

/// <summary>The autosave engine itself: debounce coalescing, epoch invalidation, flush. Pure, no UI.</summary>
public class AutosaveSchedulerTests
{
    /// <summary>Condition polling (Main-approved hardening): wait until the condition holds, bounded.
    /// The existing assertion right after still decides pass/fail with the actual value - nothing weakened.</summary>
    static async Task Until(Func<bool> cond, int timeoutMs = 5000)
    { var sw = System.Diagnostics.Stopwatch.StartNew(); while (!cond() && sw.ElapsedMilliseconds < timeoutMs) await Task.Delay(20); }

    [Fact]
    public async Task A_burst_of_edits_coalesces_into_one_save_and_idle_costs_nothing()
    {
        var calls = 0;
        var s = new AutosaveScheduler(_ => { Interlocked.Increment(ref calls); return Task.CompletedTask; }, debounceMs: 40);
        await Task.Delay(100);
        calls.ShouldBe(0);                    // idle: no timer, no save
        for (var i = 0; i < 20; i++) s.Touch();
        await Until(() => calls == 1);
        calls.ShouldBe(1);                    // twenty keystrokes, one write
        await Task.Delay(150);
        calls.ShouldBe(1);                    // nothing new: still one
    }

    [Fact]
    public async Task Invalidate_cancels_a_pending_debounce()
    {
        var calls = 0;
        var s = new AutosaveScheduler(_ => { Interlocked.Increment(ref calls); return Task.CompletedTask; }, debounceMs: 40);
        s.Touch();
        s.Invalidate();
        await Task.Delay(150);
        calls.ShouldBe(0);
    }

    [Fact]
    public async Task A_save_in_flight_when_invalidate_lands_finishes_but_nothing_after_it_overwrites()
    {
        var calls = 0;
        var started = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        var s = new AutosaveScheduler(async _ => { Interlocked.Increment(ref calls); started.TrySetResult(); await release.Task; }, debounceMs: 10);
        s.Touch();
        await started.Task;                   // the save is inside the gate now
        s.Invalidate();
        release.SetResult();
        await s.WaitIdleAsync();
        calls.ShouldBe(1);                    // the in-flight save completed once
        s.Touch();                            // a newer edit after the invalidate still saves
        await Until(() => calls == 2);
        calls.ShouldBe(2);
    }

    [Fact]
    public async Task Flush_saves_immediately_without_waiting_for_the_pause()
    {
        var calls = 0;
        var s = new AutosaveScheduler(_ => { Interlocked.Increment(ref calls); return Task.CompletedTask; }, debounceMs: 60_000);
        s.Touch();
        await s.FlushAsync();
        calls.ShouldBe(1);
        await Task.Delay(80);
        calls.ShouldBe(1);                    // the long debounce was cancelled, nothing double-writes
    }
}
