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
        if (source is null && NullSourceMapsToDefault()) return default!;

        EnsureMapCompiled();
        return creator!(source);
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

        EnsureAssignerCompiled();
        return assigner!(source, target);
    }

    public static IQueryable<TTarget> Project(IQueryable<TSource> source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var rewrittenSource = ExpressionRewriter.Rewrite(source);
        EnsureProjectorCompiled();
        var selector = projector!;
        // Keep the root null guard for LINQ to Objects. A remote provider needs
        // the constructor at the root to resolve subsequent member accesses.
        if (rewrittenSource.Provider is not EnumerableQuery &&
            selector.Body is ConditionalExpression { IfTrue: DefaultExpression, IfFalse: NewExpression { Members: not null } bound })
        {
            selector = selector.Update(bound, selector.Parameters);
        }

        return rewrittenSource.Select(selector);
    }

    public static MappingResult<TTarget> TryMap(TSource source)
    {
        if (tryMapper is { } mapper)
        {
            return mapper(source);
        }

        try
        {
            return MappingResult<TTarget>.Success(MapWithPaths(source));
        }
        catch (Exception ex)
        {
            return MappingResult<TTarget>.Failure(MappingError.FromException(ex));
        }
    }

    /// <summary>
    /// Forces compilation of the runtime-fallback creation delegate without mapping anything.
    /// No-op when a generated mapper is already registered. Used by opt-in startup validation
    /// (<c>FusionMapperValidateAtStartup</c>) and available for manual warm-up.
    /// </summary>
    public static void EnsureMapCompiled()
    {
        if (Volatile.Read(ref creator) is not null) return;
        lock (Compilation.Gate)
        {
            creator ??= (Func<TSource, TTarget>)Compilation.Compile(
                MappingBuilder.BuildCreationLambda(typeof(TSource), typeof(TTarget)));
        }
    }

    /// <summary>
    /// Forces compilation of the runtime-fallback assignment delegate (mapping into an existing
    /// instance). Pairs the builder cannot compile throw <see cref="MappingException"/> here;
    /// failures it embeds as runtime throws (e.g. a target with no writable members) surface
    /// on invocation.
    /// </summary>
    public static void EnsureAssignerCompiled()
    {
        if (Volatile.Read(ref assigner) is not null) return;
        lock (Compilation.Gate)
        {
            assigner ??= (Func<TSource, TTarget, TTarget>)Compilation.Compile(
                MappingBuilder.BuildAssignmentFuncLambda(typeof(TSource), typeof(TTarget)));
        }
    }

    /// <summary>
    /// Forces compilation of the runtime-fallback TryMap delegate with property-path attribution.
    /// Throws <see cref="MappingException"/> when the pair cannot be mapped.
    /// </summary>
    public static void EnsureTryMapCompiled()
    {
        if (tryMapper is not null || Volatile.Read(ref pathAwareCreator) is not null) return;
        lock (Compilation.Gate)
        {
            pathAwareCreator ??= (Func<TSource, TTarget>)Compilation.Compile(
                MappingBuilder.BuildCreationLambda(typeof(TSource), typeof(TTarget), withPaths: true));
        }
    }

    /// <summary>
    /// Forces construction of the runtime-fallback projection expression.
    /// Throws <see cref="MappingException"/> when the pair cannot be mapped.
    /// </summary>
    public static void EnsureProjectorCompiled()
    {
        if (Volatile.Read(ref projector) is not null) return;
        lock (Compilation.Gate)
        {
            projector ??= (Expression<Func<TSource, TTarget>>)MappingBuilder.BuildProjectionLambda(typeof(TSource), typeof(TTarget));
        }
    }

    // Only runtime delegates can use block expressions. Keep IQueryable trees provider-friendly.
    private static class Compilation
    {
#if NET9_0_OR_GREATER
        internal static readonly Lock Gate = new();
#else
        internal static readonly object Gate = new();
#endif

        internal static Delegate Compile(LambdaExpression lambda) =>
            ((LambdaExpression)new NullGuardVisitor().Visit(lambda)).Compile();
    }

    // TryMap компилирует отдельный делегат с атрибуцией путей: Map и Project остаются без
    // TryCatch/Block-обёрток (проекция должна транслироваться провайдером LINQ).
    private static TTarget MapWithPaths(TSource source)
    {
        if (source is null && NullSourceMapsToDefault()) return default!;

        EnsureTryMapCompiled();
        return pathAwareCreator!(source);
    }

    private static bool NullSourceMapsToDefault()
    {
        var targetType = typeof(TTarget);
        return targetType.IsClass || Nullable.GetUnderlyingType(targetType) != null;
    }

    private static Func<TSource, TTarget>? creator = null;
    private static Func<TSource, TTarget>? pathAwareCreator = null;
    private static Func<TSource, TTarget, TTarget>? assigner = null;
    private static Expression<Func<TSource, TTarget>>? projector = null;
    private static Func<TSource, MappingResult<TTarget>>? tryMapper = null;
}

