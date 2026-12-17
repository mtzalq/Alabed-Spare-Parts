using Alabed.Presentation.Core.Common;
using Alabed.Composition;
using Shouldly;
using Xunit;

public class ExitFlushLoopTests
{
    [Fact]
    public async Task Clean_flush_closes_without_asking()
    {
        var asked = 0;
        (await ExitFlushLoop.RunAsync(() => Task.FromResult(false), () => { asked++; return ExitChoice.StayOpen; })).ShouldBeTrue();
        asked.ShouldBe(0);
    }

    [Fact]
    public async Task Failure_then_retry_success_closes()
    {
        var calls = 0;
        var ok = await ExitFlushLoop.RunAsync(() => Task.FromResult(++calls < 2), () => ExitChoice.Retry);
        ok.ShouldBeTrue(); calls.ShouldBe(2);
    }

    [Fact]
    public async Task Failure_then_cancel_stays_open_and_does_not_retry()
    {
        var calls = 0;
        (await ExitFlushLoop.RunAsync(() => { calls++; return Task.FromResult(true); }, () => ExitChoice.StayOpen)).ShouldBeFalse();
        calls.ShouldBe(1);
    }

    [Fact]
    public async Task An_exception_counts_as_failure_and_explicit_close_keeps_the_prior_snapshot()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"alabed-exit-{Guid.NewGuid():N}");
        try
        {
            var store = new FileAutosaveStore(dir);
            await store.SaveAsync("sales-invoice", "{\"v\":1}");
            var close = await ExitFlushLoop.RunAsync(() => throw new IOException("disk"), () => ExitChoice.CloseWithoutSaving);
            close.ShouldBeTrue();
            (await store.LoadAsync("sales-invoice")).ShouldBe("{\"v\":1}");
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }
}
