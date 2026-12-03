using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Order;

namespace FusionMapper.Benchmarks;

// Cost of full PropertyPath attribution: TryMap vs Map on the same pairs.
// The Map path is untouched by the feature; this quantifies what TryMap pays for the paths.
[MemoryDiagnoser]
[Orderer(SummaryOrderPolicy.Declared)]
[RankColumn]
public class TryMapPathBenchmark
{
    private const int ItemCount = 1000;

    private SimpleSource _flat = null!;
    private NestedSource _nested = null!;
    private CollectionSource _collection = null!;
    private PathDictHolder _dictionary = null!;
    private SimpleSource[] _unknownItems = null!;

    [GlobalSetup]
    public void Setup()
    {
        _flat = new SimpleSource { Id = 1, Name = "Item", Price = 1.5m };

        _nested = new NestedSource
        {
            Name = "Root",
            Level1 = new Level1
            {
                Title = "L1",
                Level2 = new Level2 { Description = "L2", Value = 42 },
            },
        };

        _collection = new CollectionSource
        {
            Items = [.. Enumerable.Range(0, ItemCount)
                .Select(i => new SimpleSource { Id = i, Name = $"Item{i}", Price = i * 1.5m })],
        };

        _dictionary = new PathDictHolder
        {
            Items = Enumerable.Range(0, ItemCount).ToDictionary(
                i => i,
                i => new SimpleSource { Id = i, Name = $"Item{i}", Price = i * 1.5m }),
        };

        _unknownItems = [.. Enumerable.Range(0, ItemCount)
            .Select(i => new SimpleSource { Id = i, Name = $"Item{i}", Price = i * 1.5m })];
    }

    [Benchmark]
    public SimpleDestination Flat_Map() => _flat.Map().To<SimpleDestination>();

    [Benchmark]
    public SimpleDestination? Flat_TryMap() => _flat.TryMap().To<SimpleDestination>().Value;

    [Benchmark]
    public NestedDestination Nested_Map() => _nested.Map().To<NestedDestination>();

    [Benchmark]
    public NestedDestination? Nested_TryMap() => _nested.TryMap().To<NestedDestination>().Value;

    [Benchmark]
    public CollectionDestination Collection_Map() => _collection.Map().To<CollectionDestination>();

    [Benchmark]
    public CollectionDestination? Collection_TryMap() => _collection.TryMap().To<CollectionDestination>().Value;

    [Benchmark]
    public PathDictHolderDto Dictionary_Map() => _dictionary.Map().To<PathDictHolderDto>();

    [Benchmark]
    public PathDictHolderDto? Dictionary_TryMap() => _dictionary.TryMap().To<PathDictHolderDto>().Value;

    // Unknown-size source: Map keeps LINQ ToArray, TryMap uses a pooled buffer to gain [i] paths.
    [Benchmark]
    public SimpleDestination[] UnknownSize_Map() =>
        new PathUnknownHolder { Items = Iterate(_unknownItems) }.Map().To<PathUnknownHolderDto>().Items;

    [Benchmark]
    public SimpleDestination[]? UnknownSize_TryMap() =>
        new PathUnknownHolder { Items = Iterate(_unknownItems) }.TryMap().To<PathUnknownHolderDto>().Value?.Items;

    private static IEnumerable<SimpleSource> Iterate(SimpleSource[] items)
    {
        foreach (var item in items)
        {
            yield return item;
        }
    }

    public class PathDictHolder
    {
        public Dictionary<int, SimpleSource> Items { get; set; } = [];
    }

    public class PathDictHolderDto
    {
        public Dictionary<int, SimpleDestination> Items { get; set; } = [];
    }

    public class PathUnknownHolder
    {
        public IEnumerable<SimpleSource> Items { get; set; } = [];
    }

    public class PathUnknownHolderDto
    {
        public SimpleDestination[] Items { get; set; } = [];
    }
}
