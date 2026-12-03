namespace FusionMapper;

public readonly struct FusionTrySource<TSource>(TSource value)
{
    public MappingResult<TTarget> To<TTarget>() => FusionMapper<TSource, TTarget>.TryMap(value);
}
