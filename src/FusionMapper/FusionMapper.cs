using System.Linq.Expressions;

namespace FusionMapper;


public static class FusionMapper
{
    public static FusionSource<TSource> Map<TSource>(this TSource source)
        => new(source);

    public static FusionProjection<TSource> Project<TSource>(this IQueryable<TSource> source)
        => new(source);
}

// NOTE: FusionSource/FusionProjection are single-use fluent wrappers (builder
// tokens), not value objects — reference-equality semantics are intentional,
// so CA1815 (override ==/Equals) does not apply. The static-holder types below
// carry the library's public API surface; renaming them would be a breaking
// change and making FusionMapper<TSource,TTarget> static would expose its
// cached delegates as statically-reachable generic members (CA1000 is by design).
#pragma warning disable CA1815, CA1000, CA1724, MA0049, CA1052
public readonly struct FusionSource<TSource>(TSource value)
{
    public TTarget To<TTarget>() => FusionMapper<TSource, TTarget>.Map(value);
    public TTarget To<TTarget>(TTarget target) => FusionMapper<TSource, TTarget>.Map(value, target);
}

public readonly struct FusionProjection<TSource>(IQueryable<TSource> value)
{
    public IQueryable<TTarget> To<TTarget>() => FusionMapper<TSource, TTarget>.Project(value);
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

    private static Func<TSource, TTarget>? creator = null;
    private static Func<TSource, TTarget, TTarget>? assigner = null;
    private static Expression<Func<TSource, TTarget>>? projector = null;
}

