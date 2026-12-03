using AutoMapper;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Order;
using FusionMapper;
using Mapster;

namespace FusionMapper.Benchmarks;

// IReadOnlyList<T> target with element conversion: the generated path must materialize
// a pre-sized array, not a collection expression over a Select iterator.
[MemoryDiagnoser]
[Orderer(SummaryOrderPolicy.FastestToSlowest)]
[RankColumn]
public class ReadOnlyCollectionMappingBenchmark
{
    private CollectionSource _source = null!;
    private IMapper _autoMapper = null!;
    private MapperlyMapper _mapperly = null!;

    [GlobalSetup]
    public void Setup()
    {
        var items = Enumerable.Range(0, 1000)
            .Select(i => new SimpleSource { Id = i, Name = $"Item{i}", Price = i * 1.5m })
            .ToList();
        _source = new CollectionSource { Items = items };

        _autoMapper = AutoMapperConfig.CreateMapper();
        MapsterConfig.Configure();
        _mapperly = new MapperlyMapper();
    }

    // Optimal hand-written baseline: pre-sized array, no LINQ iterator.
    [Benchmark(Baseline = true)]
    public ReadOnlyCollectionDestination ManualMapping()
    {
        var items = new SimpleDestination[_source.Items.Count];
        for (var i = 0; i < _source.Items.Count; i++)
        {
            var s = _source.Items[i];
            items[i] = new SimpleDestination
            {
                Id = s.Id,
                Name = s.Name,
                Price = s.Price
            };
        }

        return new ReadOnlyCollectionDestination { Items = items };
    }

    [Benchmark]
    public ReadOnlyCollectionDestination FusionMapper()
    {
        return _source.Map().To<ReadOnlyCollectionDestination>();
    }

    [Benchmark]
    public ReadOnlyCollectionDestination Mapster()
    {
        return _source.Adapt<ReadOnlyCollectionDestination>();
    }

    [Benchmark]
    public ReadOnlyCollectionDestination Mapperly()
    {
        return _mapperly.MapReadOnly(_source);
    }

    [Benchmark]
    public ReadOnlyCollectionDestination AutoMapper()
    {
        return _autoMapper.Map<ReadOnlyCollectionDestination>(_source);
    }
}
