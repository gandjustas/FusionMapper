using AutoMapper;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Order;
using FusionMapper;
using Mapster;

namespace FusionMapper.Benchmarks;

// Update-in-place must allocate nothing beyond the caller-supplied destination;
// the manual baseline is three property writes.
[MemoryDiagnoser]
[Orderer(SummaryOrderPolicy.FastestToSlowest)]
[RankColumn]
public class UpdateInPlaceBenchmark
{
    private SimpleSource _source = null!;
    private SimpleDestination _destination = null!;
    private IMapper _autoMapper = null!;
    private MapperlyMapper _mapperly = null!;

    [GlobalSetup]
    public void Setup()
    {
        _source = new SimpleSource { Id = 42, Name = "Benchmark", Price = 99.99m };
        _destination = new SimpleDestination();
        _autoMapper = AutoMapperConfig.CreateMapper();
        MapsterConfig.Configure();
        _mapperly = new MapperlyMapper();
    }

    [Benchmark(Baseline = true)]
    public SimpleDestination ManualMapping()
    {
        _destination.Id = _source.Id;
        _destination.Name = _source.Name;
        _destination.Price = _source.Price;
        return _destination;
    }

    [Benchmark]
    public SimpleDestination FusionMapper()
    {
        return _source.Map().To(_destination);
    }

    [Benchmark]
    public SimpleDestination Mapster()
    {
        return _source.Adapt(_destination);
    }

    [Benchmark]
    public SimpleDestination Mapperly()
    {
        _mapperly.Map(_source, _destination);
        return _destination;
    }

    [Benchmark]
    public SimpleDestination AutoMapper()
    {
        return _autoMapper.Map(_source, _destination);
    }
}
