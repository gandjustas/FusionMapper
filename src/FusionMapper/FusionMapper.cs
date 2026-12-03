using System.Linq.Expressions;

// The type names are the public API of the library and intentionally match the namespace.
#pragma warning disable MA0049

namespace FusionMapper;


public static class FusionMapper
{
    public static FusionSource<TSource> Map<TSource>(this TSource source)
        => new(source);

    public static FusionTrySource<TSource> TryMap<TSource>(this TSource source)
        => new(source);

    public static FusionProjection<TSource> Project<TSource>(this IQueryable<TSource> source)
        => new(source);
}

public class FusionMapper<TSource, TTarget>
{
    private FusionMapper() { }
    public static TTarget Map(TSource source)
    {
        if (source is null)
        {
            var targetType = typeof(TTarget);
            if (targetType.IsClass || Nullable.GetUnderlyingType(targetType) != null) return default!;
        }
        creator ??= (Func<TSource, TTarget>)MappingBuilder.BuildCreationLambda(typeof(TSource), typeof(TTarget)).Compile();
        return creator(source);
    }

    public static TTarget Map(TSource source, TTarget target)
    {
        if (source is null)
        {
            return target;
        }

        if (target is null)
        {
            return Map(source);
        }

        assigner ??= (Func<TSource, TTarget, TTarget>)MappingBuilder.BuildAssignmentFuncLambda(typeof(TSource), typeof(TTarget)).Compile();
        return assigner(source, target);
    }

    public static IQueryable<TTarget> Project(IQueryable<TSource> source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var rewrittenSource = ExpressionRewriter.Rewrite(source);
        projector ??= (Expression<Func<TSource, TTarget>>)MappingBuilder.BuildCreationLambda(typeof(TSource), typeof(TTarget));
        return rewrittenSource.Select(projector);
    }

    public static MappingResult<TTarget> TryMap(TSource source)
    {
        if (tryMapper is { } mapper)
        {
            return mapper(source);
        }

        try
        {
            return MappingResult<TTarget>.Success(Map(source));
        }
        catch (Exception ex)
        {
            return MappingResult<TTarget>.Failure(MappingError.FromException(ex));
        }
    }

    private static Func<TSource, TTarget>? creator = null;
    private static Func<TSource, TTarget, TTarget>? assigner = null;
    private static Expression<Func<TSource, TTarget>>? projector = null;
    private static Func<TSource, MappingResult<TTarget>>? tryMapper = null;
}

