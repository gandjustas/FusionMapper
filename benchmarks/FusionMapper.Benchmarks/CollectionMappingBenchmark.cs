using AutoMapper;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Order;
using FusionMapper;
using Mapster;

namespace FusionMapper.Benchmarks;

[MemoryDiagnoser]
[Orderer(SummaryOrderPolicy.FastestToSlowest)]
[RankColumn]
public class CollectionMappingBenchmark
{
    private CollectionSource _source = null!;
    private IMapper _autoMapper = null!;
    private MapperlyMapper _mapperly = null!;

    [GlobalSetup]
    public void Setup()
    {
        // Создаем список из 1000 элементов
        var items = Enumerable.Range(0, 1000)
            .Select(i => new SimpleSource { Id = i, Name = $"Item{i}", Price = i * 1.5m })
            .ToList();
        _source = new CollectionSource { Items = items };

        _autoMapper = AutoMapperConfig.CreateMapper();
        MapsterConfig.Configure();
        _mapperly = new MapperlyMapper();
    }

    // Optimal hand-written baseline: pre-sized loop, no LINQ iterator — the true
    // lower bound the generated path is compared against.
    [Benchmark(Baseline = true)]
    public CollectionDestination ManualMapping()
    {
        var items = new List<SimpleDestination>(_source.Items.Count);
        foreach (var s in _source.Items)
        {
            items.Add(new SimpleDestination
            {
                Id = s.Id,
                Name = s.Name,
                Price = s.Price
            });
        }

        return new CollectionDestination { Items = items };
    }

    [Benchmark]
    public CollectionDestination FusionMapper()
    {
        return _source.Map().To<CollectionDestination>();
    }

    [Benchmark]
    public CollectionDestination Mapster()
    {
        return _source.Adapt<CollectionDestination>();
    }

    [Benchmark]
    public CollectionDestination Mapperly()
    {
        return _mapperly.Map(_source);
    }

    [Benchmark]
    public CollectionDestination AutoMapper()
    {
        return _autoMapper.Map<CollectionDestination>(_source);
    }
}