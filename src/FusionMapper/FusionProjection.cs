namespace FusionMapper;

public readonly struct FusionProjection<TSource>(IQueryable<TSource> value)
{
    public IQueryable<TTarget> To<TTarget>() => FusionMapper<TSource, TTarget>.Project(value);
}
