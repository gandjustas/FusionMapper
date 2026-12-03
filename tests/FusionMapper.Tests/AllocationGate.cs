namespace FusionMapper.Tests;

// Allocation regression gate: the per-call allocation counter is thread-local and
// precise, so warm-up calls absorb JIT/static-initialization costs and the measured
// delta contains only what the mapping itself allocates. No GC is needed: the counter
// is unaffected by collections.
internal static class AllocationGate
{
    // Results are stored in a static sink so the measured objects escape: otherwise
    // JIT/ILC escape analysis can eliminate the very allocations under measurement
    // (a discarded `new Dto()` may cost 0 B). Concurrent writes from parallel tests
    // are benign — the sink only defeats escape analysis.
#pragma warning disable S1450 // A local variable would not force escape; the static field is the point.
    private static object? sink;
#pragma warning restore S1450

    public static long MeasureBytes<T>(Func<T> action, int iterations)
        where T : class?
    {
        sink = action();
        sink = action();

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < iterations; i++)
        {
            sink = action();
        }

        GC.KeepAlive(sink);
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }

    public static long MeasureBytes(Action action, int iterations)
    {
        action();
        action();

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < iterations; i++)
        {
            action();
        }

        return GC.GetAllocatedBytesForCurrentThread() - before;
    }
}
