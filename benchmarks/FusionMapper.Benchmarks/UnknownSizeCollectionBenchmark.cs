using System.Buffers;
using System.Globalization;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Order;

namespace FusionMapper.Benchmarks;

// Materialization of collections whose runtime size is unknown (iterators, Where chains):
// the Generated.MapCollection fallback path. Compares the current LINQ Select+ToArray
// against manual-buffer variants, with and without per-element error wrapping.
[MemoryDiagnoser]
[Orderer(SummaryOrderPolicy.FastestToSlowest)]
[RankColumn]
public class UnknownSizeCollectionBenchmark
{
    public enum SourceKind
    {
        Iterator,
        Where,
    }

    private const int ItemCount = 1000;

    private static readonly Func<SimpleSource, SimpleDestination> Mapper =
        static s => new SimpleDestination { Id = s.Id, Name = s.Name, Price = s.Price };

    private IEnumerable<SimpleSource> _source = null!;

    [Params(SourceKind.Iterator, SourceKind.Where)]
    public SourceKind Source { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        var items = Enumerable.Range(0, ItemCount)
            .Select(i => new SimpleSource { Id = i, Name = $"Item{i}", Price = i * 1.5m })
            .ToArray();

        _source = Source == SourceKind.Iterator
            ? Iterate(items)
            : items.Where(x => x.Id >= 0);
    }

    private static IEnumerable<SimpleSource> Iterate(SimpleSource[] items)
    {
        foreach (var item in items)
        {
            yield return item;
        }
    }

    // Current generated fallback: LINQ Select + ToArray (no per-element error paths).
    [Benchmark(Baseline = true)]
    public SimpleDestination[] LinqSelectToArray()
    {
        return Enumerable.ToArray(Enumerable.Select(_source, Mapper));
    }

    // Proposed replacement: List buffer + per-element try/catch wrap + ToArray.
    [Benchmark]
    public SimpleDestination[] ListBufferWithWrap()
    {
        var result = new List<SimpleDestination>();
        var index = 0;

        foreach (var item in _source)
        {
            try
            {
                result.Add(Mapper(item));
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException(
                    "[" + index.ToString(CultureInfo.InvariantCulture) + "]", ex);
            }

            index++;
        }

        return result.ToArray();
    }

    // Same buffer without try/catch: isolates the wrapping cost on the success path.
    [Benchmark]
    public SimpleDestination[] ListBufferNoWrap()
    {
        var result = new List<SimpleDestination>();

        foreach (var item in _source)
        {
            result.Add(Mapper(item));
        }

        return result.ToArray();
    }

    // Manual doubling array buffer (Enumerable.Buffer<T> style), no List overhead.
    [Benchmark]
    public SimpleDestination[] ArrayBufferManual()
    {
        var buffer = new SimpleDestination[4];
        var count = 0;

        foreach (var item in _source)
        {
            if (count == buffer.Length)
            {
                Array.Resize(ref buffer, buffer.Length * 2);
            }

            buffer[count++] = Mapper(item);
        }

        var result = new SimpleDestination[count];
        Array.Copy(buffer, result, count);
        return result;
    }

    // Pooled doubling buffer + per-element wrap: error paths without growth-array garbage.
    [Benchmark]
    public SimpleDestination[] ArrayPoolBufferWithWrap()
    {
        var buffer = ArrayPool<SimpleDestination>.Shared.Rent(4);
        var count = 0;
        var index = 0;

        try
        {
            foreach (var item in _source)
            {
                if (count == buffer.Length)
                {
                    var grown = ArrayPool<SimpleDestination>.Shared.Rent(buffer.Length * 2);
                    Array.Copy(buffer, grown, count);
                    ArrayPool<SimpleDestination>.Shared.Return(buffer);
                    buffer = grown;
                }

                try
                {
                    buffer[count++] = Mapper(item);
                }
                catch (Exception ex)
                {
                    throw new InvalidOperationException(
                        "[" + index.ToString(CultureInfo.InvariantCulture) + "]", ex);
                }

                index++;
            }

            var result = new SimpleDestination[count];
            Array.Copy(buffer, result, count);
            return result;
        }
        finally
        {
            ArrayPool<SimpleDestination>.Shared.Return(buffer);
        }
    }
}
