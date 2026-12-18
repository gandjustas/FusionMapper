using BenchmarkDotNet.Attributes;

namespace FusionMapper.Benchmarks;

[MemoryDiagnoser]
public class MutationBenchmark
{
    private readonly Lists lists = new();
    private readonly Sequences sequences = new();
    private readonly Dictionaries dictionaries = new();
    private readonly Target target = new();
    private readonly Parent parent = new() { Child = new SimpleSource { Id = 42 } };

    [GlobalSetup]
    public void Verify()
    {
        if (KnownList().Items.Count != 1000 || DeferredSequence().Items.Count != 500 ||
            Dictionary().Values.Count != 1000 || NullablePath().ChildId != 42)
        {
            throw new InvalidOperationException("Unexpected mapping result.");
        }
    }

    [Benchmark]
    public Target KnownList() => lists.Map().To(target);

    [Benchmark]
    public Target DeferredSequence() => sequences.Map().To(target);

    [Benchmark]
    public Target Dictionary() => dictionaries.Map().To(target);

    [Benchmark]
    public Flattened NullablePath() => parent.Map().To<Flattened>();

    public sealed class Lists
    {
        public List<int> Items { get; } = Enumerable.Range(0, 1000).ToList();
    }

    public sealed class Sequences
    {
        public IEnumerable<int> Items { get; } = Enumerable.Range(0, 1000).Where(i => i % 2 == 0);
    }

    public sealed class Dictionaries
    {
        public Dictionary<int, int> Values { get; } = Enumerable.Range(0, 1000).ToDictionary(i => i);
    }

    public sealed class Target
    {
        public List<int> Items { get; } = new(1000);
        public Dictionary<int, int> Values { get; } = new(1000);
    }

    public sealed class Parent
    {
        public SimpleSource? Child { get; set; }
    }

    public sealed class Flattened
    {
        public int? ChildId { get; set; }
    }
}
