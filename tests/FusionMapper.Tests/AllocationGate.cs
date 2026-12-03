namespace FusionMapper.Tests;

// Allocation regression gate: the per-call allocation counter is thread-local and
// precise, so warm-up calls absorb JIT/static-initialization costs and the measured
// delta contains only what the mapping itself allocates. No GC is needed: the counter
// is unaffected by collections.
internal static class AllocationGate
{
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
