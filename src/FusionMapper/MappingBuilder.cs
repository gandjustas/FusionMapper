using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace FusionMapper;

static class MappingBuilder
{
    public static LambdaExpression BuildProjectionLambda(Type sourceType, Type targetType)
    {
        var projection = BuildCreationLambda(sourceType, targetType);
        var body = projection.Body is ConditionalExpression { IfTrue: DefaultExpression } guard
            ? guard.IfFalse
            : projection.Body;

        // EF can substitute an access to a positional property only when the
        // constructor expression carries the corresponding member metadata.
        if (body is not MemberInitExpression { Bindings.Count: 0, NewExpression: var creation } ||
            creation.Arguments.Count == 0 ||
            targetType.GetMethod("PrintMembers", BindingFlags.Instance | BindingFlags.NonPublic,
                [typeof(System.Text.StringBuilder)])?.IsDefined(typeof(CompilerGeneratedAttribute)) != true)
        {
            return projection;
        }

        var parameters = creation.Constructor!.GetParameters();
        var members = new MemberInfo[parameters.Length];
        for (var i = 0; i < parameters.Length; i++)
        {
            var parameter = parameters[i];
            if (parameter.Name is null || targetType.GetProperty(parameter.Name) is not { } property ||
                property.PropertyType != parameter.ParameterType ||
                property.GetMethod?.IsDefined(typeof(CompilerGeneratedAttribute)) != true)
            {
                return projection;
            }

            members[i] = property;
        }

        Expression bound = Expression.New(creation.Constructor, creation.Arguments, members);
        if (projection.Body is ConditionalExpression conditional)
        {
            bound = conditional.Update(conditional.Test, conditional.IfTrue, bound);
        }

        return Expression.Lambda(bound, projection.Parameters);
    }

    public static LambdaExpression BuildCreationLambda(Type sourceType, Type targetType, bool withPaths = false)
    {
        var sourceParam = Expression.Parameter(sourceType, "source");

        MappingPath path = new(withPaths);
        using var guard = path.Push(targetType, sourceType);


        if (BuildCreationBody(
            sourceParam, sourceNullability: NullabilityState.Unknown,
            targetType, targetNullability: NullabilityState.Unknown,
            path) is { } body)
        {
            return Expression.Lambda(body, sourceParam);
        }
        else
        {
            throw new MappingException($"Can't map {sourceParam.Type} to {targetType}.");
        }
    }

    public static LambdaExpression BuildAssignmentFuncLambda(Type sourceType, Type targetType)
    {
        var sourceParam = Expression.Parameter(sourceType, "source");
        var targetParam = Expression.Parameter(targetType, "target");

        MappingPath path = new();
        using var rootGuard = path.Push(targetType, sourceType);

        if (TryBuildMapExpression(
                sourceParam,
                NullabilityState.Unknown,
                targetParam,
                NullabilityState.Unknown,
                path,
                assignTarget: true,
                requireExistingMapping: true) is not { } mapped)
        {
            throw new MappingException(
                $"Can't map '{sourceType.FullName}' to '{targetType.FullName}'.");
        }

        var delegateType = typeof(Func<,,>).MakeGenericType(sourceType, targetType, targetType);

        return Expression.Lambda(
            delegateType,
            mapped,
            sourceParam,
            targetParam);
    }

    private static BlockExpression? TryBuildMapExpression(
        Expression source,
        NullabilityState sourceNullability,
        Expression target,
        NullabilityState targetNullability,
        MappingPath path,
        bool assignTarget,
        bool requireExistingMapping)
    {
        var sourceVar = Expression.Variable(source.Type, "sourceValue");
        var targetVar = Expression.Variable(target.Type, "targetValue");
        var resultVar = Expression.Variable(target.Type, "result");

        var mappedNonNullSource = TryBuildMapFromNonNullSource(
            sourceVar,
            targetVar,
            targetNullability,
            path,
            assignTarget,
            requireExistingMapping);

        if (mappedNonNullSource is null)
        {
            return null;
        }

        List<Expression> body =
        [
            Expression.Assign(sourceVar, source),
        Expression.Assign(targetVar, target),
        Expression.Assign(resultVar, targetVar)
        ];

        var needSourceNullCheck =
            sourceNullability != NullabilityState.NotNull ||
            CanBeNull(source.Type);

        if (needSourceNullCheck)
        {
            body.Add(Expression.IfThen(
                Expression.NotEqual(sourceVar, Expression.Constant(null, source.Type)),
                Expression.Assign(resultVar, mappedNonNullSource)));
        }
        else
        {
            body.Add(Expression.Assign(resultVar, mappedNonNullSource));
        }

        body.Add(resultVar);

        return Expression.Block(
            target.Type,
            [sourceVar, targetVar, resultVar],
            body);
    }


    private static Expression? TryBuildMapFromNonNullSource(
        Expression source,
        Expression target,
        NullabilityState targetNullability,
        MappingPath path,
        bool assignTarget,
        bool requireExistingMapping)
    {
        var targetType = target.Type;

        var existingMapping = TryBuildExistingNonNullMapping(
            source,
            NullabilityState.NotNull,
            target,
            targetNullability,
            path: path,
            assignTarget: assignTarget);

        Expression? createNew = assignTarget
            ? TryBuildCreationExpression(
                source,
                targetType,
                targetNullability,
                path)
            : null;

        if (existingMapping is null && createNew is null)
        {
            return requireExistingMapping
                ? ThrowNothingMapped(source.Type, targetType)
                : null;
        }

        if (CanBeNull(targetType) && targetNullability != NullabilityState.NotNull)
        {
            Expression nullBranch = createNew is not null
                ? EnsureType(createNew, targetType)!
                : requireExistingMapping
                    ? ThrowNothingMapped(source.Type, targetType)
                    : Expression.Default(targetType);

            Expression nonNullBranch = existingMapping is not null
                ? EnsureType(existingMapping, targetType)!
                : requireExistingMapping
                    ? ThrowNothingMapped(source.Type, targetType)
                    : target;

            return Expression.Condition(
                Expression.Equal(target, Expression.Constant(null, targetType)),
                nullBranch,
                nonNullBranch,
                targetType);
        }

        if (existingMapping is not null)
        {
            return EnsureType(existingMapping, targetType);
        }

        return requireExistingMapping
            ? ThrowNothingMapped(source.Type, targetType)
            : null;
    }


    private static BlockExpression? TryBuildMutationExpression(
        Expression source,
        NullabilityState sourceNullability,
        Expression target,
        NullabilityState targetNullability,
        MappingPath path)
    {
        var sourceVar = Expression.Variable(source.Type, "sourceValue");
        var targetVar = Expression.Variable(target.Type, "targetValue");

        var mutation = TryBuildExistingNonNullMapping(
            sourceVar,
            sourceNullability,
            targetVar,
            targetNullability,
            path,
            assignTarget: false);

        if (mutation is null)
        {
            return null;
        }

        var voidMutation = ToVoid(mutation);

        List<Expression> body =
        [
            Expression.Assign(sourceVar, source),
        Expression.Assign(targetVar, target)
        ];

        var needSourceNullCheck = CanBeNull(source.Type);
        var needTargetNullCheck = CanBeNull(target.Type);

        if (needSourceNullCheck && needTargetNullCheck)
        {
            body.Add(Expression.IfThen(
                Expression.AndAlso(
                    Expression.NotEqual(sourceVar, Expression.Constant(null, source.Type)),
                    Expression.NotEqual(targetVar, Expression.Constant(null, target.Type))),
                voidMutation));
        }
        else if (needSourceNullCheck)
        {
            body.Add(Expression.IfThen(
                Expression.NotEqual(sourceVar, Expression.Constant(null, source.Type)),
                voidMutation));
        }
        else if (needTargetNullCheck)
        {
            body.Add(Expression.IfThen(
                Expression.NotEqual(targetVar, Expression.Constant(null, target.Type)),
                voidMutation));
        }
        else
        {
            body.Add(voidMutation);
        }

        return Expression.Block(
            typeof(void),
            [sourceVar, targetVar],
            body);
    }

    private static Expression? TryBuildExistingNonNullMapping(
        Expression source,
        NullabilityState sourceNullability,
        Expression target,
        NullabilityState targetNullability,
        MappingPath path,
        bool assignTarget)
    {
        var targetType = target.Type;

        if (targetType.IsPointer || targetType.IsFunctionPointer)
        {
            return null;
        }

        // Словари: очищаем и заполняем существующий, до коллекций (KVP — тоже IEnumerable).
        if (IsDictionaryType(targetType, out _, out _) && IsDictionaryType(source.Type, out _, out _))
        {
            if (TryBuildDictionaryMutation(source, target, targetType, path) is { } dictMutation)
            {
                return Expression.Block(
                    targetType,
                    dictMutation,
                    target);
            }

            return null;
        }

        // Коллекции: пытаемся очистить и заполнить существующую.
        if (IsCollectionType(targetType, out _) && IsCollectionType(source.Type, out _))
        {
            if (TryBuildCollectionMutation(source, target, targetType, path) is { } mutation)
            {
                return Expression.Block(
                    targetType,
                    mutation,
                    target);
            }

            // Массивы и коллекции без Clear/Add/AddRange пропускаем.
            return null;
        }

        // Обычные объекты: пытаемся рекурсивно заполнить существующий объект.
        var statements = TryBuildObjectMutationStatements(source, sourceNullability, target, targetNullability, path);

        if (statements.Count > 0)
        {
            return Expression.Block(
                targetType,
                statements.Append(target));
        }

        if (!assignTarget)
        {
            return null;
        }

        return TryBuildAssignmentConversion(source, targetType);
    }

    private static Expression? TryBuildAssignmentConversion(Expression source, Type targetType)
    {
        var sourceType = source.Type;

        if (TryBuildUserConversion(source, targetType) is { } userConversion)
        {
            return userConversion;
        }

        // Прямое присвоение.
        if (targetType.IsAssignableFrom(sourceType))
        {
            return EnsureType(source, targetType);
        }

        // Nullable unwrap / Nullable wrap.
        var sourceUnderlying = Nullable.GetUnderlyingType(sourceType);
        var targetUnderlying = Nullable.GetUnderlyingType(targetType);

        if (sourceUnderlying is not null || targetUnderlying is not null)
        {
            var nonNullSource = sourceUnderlying is null
                ? source
                : Expression.Property(source, sourceType.GetProperty("Value")!);

            var nonNullTarget = targetUnderlying ?? targetType;

            if (TryBuildAssignmentConversion(nonNullSource, nonNullTarget) is { } converted)
            {
                return EnsureType(converted, targetType);
            }
        }

        // enum -> string
        if (sourceType.IsEnum && targetType == typeof(string))
        {
            return Expression.Call(
                Expression.Convert(source, typeof(object)),
                ObjectToStringMethod);
        }

        // string -> enum
        if (sourceType == typeof(string) && targetType.IsEnum)
        {
            return BuildStringToEnum(source, targetType);
        }

        // Остальные стандартные конверсии: int -> long, double -> decimal и т.п.
        return TryConvert(source, targetType);
    }

    private static IReadOnlyList<Expression> TryBuildObjectMutationStatements(
    Expression source,
    NullabilityState sourceNullability,
    Expression target,
    NullabilityState targetNullability,
    MappingPath path)
    {
        var targetType = target.Type;

        if (targetType.IsPointer ||
            targetType.IsFunctionPointer ||
            targetType.IsPrimitive ||
            targetType.IsEnum ||
            targetType == typeof(string))
        {
            return [];
        }

        List<Expression> expressions = [];

        foreach (var member in GetWritableMembers(targetType))
        {
            if (TryBuildWritableMemberStatement(member, source, sourceNullability, target, targetNullability, path) is { } statement)
            {
                expressions.Add(statement);
            }
        }

        foreach (var member in GetReadableNonWritableMembers(targetType))
        {
            if (TryBuildReadOnlyMemberMutation(member, source, sourceNullability, target, targetNullability, path) is { } statement)
            {
                expressions.Add(statement);
            }
        }

        return expressions;
    }

    private static BinaryExpression? TryBuildWritableMemberStatement(
    MemberInfo member,
    Expression sourceOwner,
    NullabilityState sourceNullability,
    Expression targetOwner,
    NullabilityState targetNullability,
    MappingPath path)
    {
        var memberType = GetMemberType(member);
        var targetAccess = Expression.MakeMemberAccess(targetOwner, member);

        foreach (var (sourceAccess, _)
            in GetMemberSourceAccess(sourceOwner, NullabilityState.NotNull, member))
        {
            using var guard = path.Push(memberType, sourceAccess.Type);

            if (TryBuildMapExpression(
                    sourceAccess,
                    sourceNullability,
                    targetAccess,
                    targetNullability,
                    path,
                    assignTarget: true,
                    requireExistingMapping: false) is not { } mapped)
            {
                continue;
            }

            return Expression.Assign(targetAccess, mapped);
        }

        return null;
    }

    private static BlockExpression? TryBuildReadOnlyMemberMutation(
        MemberInfo member,
        Expression sourceOwner,
        NullabilityState sourceNullability,
        Expression targetOwner,
        NullabilityState targetNullability,
        MappingPath path)
    {
        var memberType = GetMemberType(member);

        if (memberType.IsValueType)
        {
            return null;
        }

        var targetAccess = Expression.MakeMemberAccess(targetOwner, member);

        foreach (var (sourceAccess, _)
            in GetMemberSourceAccess(sourceOwner, NullabilityState.NotNull, member))
        {
            using var guard = path.Push(memberType, sourceAccess.Type);

            if (TryBuildMutationExpression(
                    sourceAccess,
                    sourceNullability,
                    targetAccess,
                    targetNullability,
                    path: path) is { } mutation)
            {
                return mutation;
            }
        }

        return null;
    }

    private static BlockExpression? TryBuildCollectionMutation(
    Expression source,
    Expression target,
    Type targetCollectionType,
    MappingPath path)
    {
        if (!IsCollectionType(targetCollectionType, out var targetElementType) ||
            targetElementType is null)
        {
            return null;
        }

        if (!IsCollectionType(source.Type, out var sourceElementType) ||
            sourceElementType is null)
        {
            return null;
        }

        // Массивы не поддерживаем: нельзя безопасно очистить и заполнить существующий массив
        // без информации о длине и без замены ссылки.
        if (targetCollectionType.IsArray)
        {
            return null;
        }

        var clearMethod = FindCollectionClearMethod(targetCollectionType);
        var addMethod = FindCollectionAddMethod(targetCollectionType, targetElementType);
        var addRangeMethod = FindCollectionAddRangeMethod(targetCollectionType, targetElementType);

        if (clearMethod is null || (addMethod is null && addRangeMethod is null))
        {
            return null;
        }

        var itemParam = Expression.Parameter(sourceElementType, "item");

        Expression mappedItem;

        using (path.Push(targetElementType, sourceElementType))
        {
            if (TryBuildCreationExpression(
                    itemParam,
                    targetElementType,
                    NullabilityState.Unknown,
                    path) is not { } itemBody)
            {
                return null;
            }

            mappedItem = itemBody;
        }

        if (EnsureType(mappedItem, targetElementType) is not { } typedMappedItem)
        {
            return null;
        }

        var lambdaType = typeof(Func<,>).MakeGenericType(sourceElementType, targetElementType);

        var lambda = Expression.Lambda(
            lambdaType,
            typedMappedItem,
            itemParam);

        var selectCall = Expression.Call(
            typeof(Enumerable),
            nameof(Enumerable.Select),
            [sourceElementType, targetElementType],
            source,
            lambda);

        // Обязательно материализуем результат до Clear,
        // чтобы не потерять данные, если source и target — одна и та же коллекция.
        var toListCall = Expression.Call(
            typeof(Enumerable),
            nameof(Enumerable.ToList),
            [targetElementType],
            selectCall);

        var mappedListType = typeof(List<>).MakeGenericType(targetElementType);
        var mappedListVar = Expression.Variable(mappedListType, "mappedItems");

        List<Expression> body =
        [
            Expression.Assign(mappedListVar, toListCall),
        Expression.Call(target, clearMethod)
        ];

        if (addRangeMethod is not null)
        {
            body.Add(Expression.Call(target, addRangeMethod, mappedListVar));
        }
        else
        {
            body.Add(BuildAddFromEnumerableLoop(
                target,
                addMethod!,
                mappedListVar,
                targetElementType));
        }

        return Expression.Block(
            typeof(void),
            [mappedListVar],
            body);
    }
    private static Expression? TryBuildCreationExpression(
    Expression source,
    Type targetType,
    NullabilityState targetNullability,
    MappingPath path)
    {
        try
        {
            var created = BuildCreationBody(
                source,
                NullabilityState.NotNull,
                targetType,
                targetNullability,
                path);

            if (created is null)
            {
                return null;
            }

            return EnsureType(created, targetType);
        }
        catch (Exception ex) when (ex is MappingException or InvalidOperationException or ArgumentException)
        {
            return null;
        }
    }

    private static BlockExpression BuildAddFromEnumerableLoop(
    Expression collection,
    MethodInfo addMethod,
    Expression source,
    Type elementType)
    {
        var enumerableType = typeof(IEnumerable<>).MakeGenericType(elementType);
        var enumeratorType = typeof(IEnumerator<>).MakeGenericType(elementType);

        var enumeratorVar = Expression.Variable(enumeratorType, "enumerator");

        var getEnumeratorMethod = enumerableType.GetMethod(nameof(IEnumerable<>.GetEnumerator))
            ?? typeof(IEnumerable<>).MakeGenericType(elementType).GetMethod(nameof(IEnumerable<>.GetEnumerator));
        var moveNextMethod = typeof(System.Collections.IEnumerator).GetMethod(nameof(IEnumerator<>.MoveNext));
        var currentProperty = enumeratorType.GetProperty(nameof(IEnumerator<>.Current));
        var disposeMethod = typeof(IDisposable).GetMethod(nameof(IDisposable.Dispose));
        var breakLabel = Expression.Label("LoopBreak");


        var loop = Expression.Loop(
            Expression.IfThenElse(
                Expression.Call(enumeratorVar, moveNextMethod!),
                Expression.Call(collection, addMethod, Expression.Property(enumeratorVar, currentProperty!)),
                Expression.Break(breakLabel)),
            breakLabel);

        var tryFinally = Expression.TryFinally(
            loop,
            Expression.Call(enumeratorVar, disposeMethod!));

        return Expression.Block(
            typeof(void),
            [enumeratorVar],
            Expression.Assign(enumeratorVar, Expression.Call(source, getEnumeratorMethod!)),
            tryFinally);
    }

    private static MethodInfo? FindCollectionClearMethod(Type type) =>
    type.GetMethod(
        nameof(ICollection<>.Clear),
        BindingFlags.Public | BindingFlags.Instance,
        null,
        Type.EmptyTypes,
        null);


    private static MethodInfo? FindCollectionAddRangeMethod(Type type, Type elementType)
    {
        var enumerableType = typeof(IEnumerable<>).MakeGenericType(elementType);

        var method = type.GetMethod(
            nameof(List<>.AddRange),
            BindingFlags.Public | BindingFlags.Instance,
            null,
            [enumerableType],
            null);

        if (method is not null)
            return method;

        return type
            .GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .FirstOrDefault(m =>
                m.Name == nameof(List<>.AddRange) &&
                m.GetParameters().Length == 1 &&
                m.GetParameters()[0].ParameterType.IsAssignableFrom(enumerableType));
    }

    private static MethodInfo? FindCollectionAddMethod(Type type, Type elementType)
    {
        var method = type.GetMethod(
            nameof(ICollection<>.Add),
            BindingFlags.Public | BindingFlags.Instance,
            null,
            [elementType],
            null);

        if (method is not null)
            return method;

        return type
            .GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .FirstOrDefault(m =>
                m.Name == nameof(ICollection<>.Add) &&
                m.GetParameters().Length == 1 &&
                m.GetParameters()[0].ParameterType.IsAssignableFrom(elementType));
    }

    private static Expression? BuildCreationBody(
        Expression sourceExpr,
        NullabilityState sourceNullability,
        Type targetType,
        NullabilityState targetNullability,
        MappingPath path)
    {
        if (targetType.IsPointer || targetType.IsFunctionPointer)
            return null;

        var sourceType = sourceExpr.Type;

        if (targetType.IsAssignableFrom(sourceType))
        {
            return targetType == sourceType
                ? sourceExpr
                : Expression.Convert(sourceExpr, targetType);
        }

        var sourceUnderlyingType = Nullable.GetUnderlyingType(sourceType);
        var targetUnderlyingType = Nullable.GetUnderlyingType(targetType);

        var sourceCanBeNull =
            CanBeNull(sourceType) &&
            sourceNullability != NullabilityState.NotNull;

        var targetAcceptsNull =
            CanBeNull(targetType) &&
            targetNullability != NullabilityState.NotNull;

        var nonNullSource = sourceUnderlyingType is null
            ? sourceExpr
            : Expression.Property(sourceExpr, sourceType.GetProperty("Value")!);

        var nonNullTarget = targetUnderlyingType ?? targetType;

        var nonNullBody = BuildNonNullMappingBody(
            nonNullSource,
            NullabilityState.NotNull,
            nonNullTarget,
            path);

        if (nonNullBody is null)
            return null;

        if (nonNullBody.Type != targetType)
        {
            if (targetType.IsAssignableFrom(nonNullBody.Type))
            {
                nonNullBody = Expression.Convert(nonNullBody, targetType);
            }
            else if (targetUnderlyingType is not null &&
                     targetUnderlyingType.IsAssignableFrom(nonNullBody.Type))
            {
                nonNullBody = Expression.Convert(nonNullBody, targetType);
            }
            else
            {
                return null;
            }
        }

        if (sourceCanBeNull)
        {
            Expression nullBranch = targetAcceptsNull || targetUnderlyingType is not null
                ? Expression.Default(targetType)
                : Expression.Throw(
                    Expression.New(
                        typeof(InvalidOperationException).GetConstructor([typeof(string)])!,
                        Expression.Constant(
                            $"Cannot map null source to non-nullable target type '{targetType.FullName}'.")),
                    targetType);

            return Expression.Condition(
                Expression.Equal(sourceExpr, Expression.Constant(null, sourceType)),
                nullBranch,
                nonNullBody,
                targetType);
        }

        return nonNullBody;
    }


    private static Expression? BuildNonNullMappingBody(
        Expression sourceExpr,
        NullabilityState sourceNullability,
        Type targetType,
        MappingPath path)
    {
        var sourceType = sourceExpr.Type;

        if (TryBuildUserConversion(sourceExpr, targetType) is { } userConversion)
        {
            return userConversion;
        }

        // Словари проверяются до коллекций: IDictionary<K,V> — тоже IEnumerable<KeyValuePair<K,V>>.
        if (IsDictionaryType(targetType, out var targetKey, out var targetValue) &&
            IsDictionaryType(sourceType, out var sourceKey, out var sourceValue))
        {
            return BuildDictionaryMapping(
                sourceExpr,
                sourceKey,
                sourceValue,
                targetKey,
                targetValue,
                targetType,
                path);
        }

        if (IsCollectionType(targetType, out var targetElementType) &&
            IsCollectionType(sourceType, out var sourceElementType))
        {
            return BuildCollectionMapping(
                sourceExpr,
                sourceElementType,
                targetElementType,
                targetType,
                path);
        }

        if (targetType.IsAssignableFrom(sourceType))
        {
            return targetType == sourceType
                ? sourceExpr
                : Expression.Convert(sourceExpr, targetType);
        }

        // enum -> string
        if (sourceType.IsEnum && targetType == typeof(string))
        {
            return Expression.Call(
                Expression.Convert(sourceExpr, typeof(object)),
                ObjectToStringMethod);
        }

        // string -> enum
        if (sourceType == typeof(string) && targetType.IsEnum)
        {
            return BuildStringToEnum(sourceExpr, targetType);
        }

        if (TryConvert(sourceExpr, targetType) is { } e)
            return e;

        if (targetType.IsPrimitive)
            return null;

        return BuildObjectMapping(sourceExpr, sourceNullability, targetType, path);
    }

    private static Expression BuildObjectMapping(
    Expression sourceExpr,
    NullabilityState sourceNullability,
    Type targetType,
    MappingPath path)
    {

        var bindings = BuildMemberAssignments(sourceExpr, sourceNullability, targetType, path).ToArray();

        // A collection source mapping to a non-collection object would silently
        // drop the entire payload. POCO sources with no matching members are fine:
        // the target is created with default member values (see NothingMapped tests).
        if (bindings.Length == 0 &&
            GetSourceMembers(sourceExpr.Type).Any() &&
            IsCollectionType(sourceExpr.Type, out _) &&
            !IsCollectionType(targetType, out _))
        {
            throw new MappingException(
                $"Cannot map '{sourceExpr.Type.FullName}' to '{targetType.FullName}': " +
                "the source is a collection but the target is not a compatible collection, " +
                "so no source data could be transferred.");
        }

        var assignedMembers = bindings.Select(m => m.Member);
        var requiredMembers = GetRequiredMemberNames(targetType);
        var needToAssign = requiredMembers.Except(assignedMembers).ToArray();


        var constructors = targetType
            .GetConstructors(BindingFlags.Public | BindingFlags.Instance)
            .Select(c => BuildConstructorCall(c, sourceExpr, sourceNullability, path))
            .OfType<NewExpression>()
            .OrderByDescending(p => p.Arguments.Count)
            .ToArray();

        if (constructors.Length == 0) throw new MappingException($"No suitable constructor found for type '{targetType.FullName}'.");

        string[] unassigned = [];
        foreach (var ex in constructors)
        {
            var args = ex.Constructor!
                    .GetParameters()
                    .Select(p => (p.Name!, p.ParameterType));
            unassigned = [.. needToAssign.ExceptBy(args, m => (m.Name, GetMemberType(m)), MemberComparer.Instance).Select(p => p.Name)];
            if (ex.Constructor.GetCustomAttribute<SetsRequiredMembersAttribute>() is { } || unassigned.Length == 0)
            {
                var creationBindings = bindings
                    .ExceptBy(args, m => (m.Member.Name, GetMemberType(m.Member)), MemberComparer.Instance)
                    .ToArray();

                return path.WithPaths
                    ? HoistObjectCreation(ex, creationBindings, targetType)
                    : Expression.MemberInit(ex, creationBindings);
            }
        }
        throw new MappingException($"Required members of type '{targetType.FullName}' is not mapped: {string.Join(',', unassigned.Select(x => "'" + x + "'"))}.");
    }

    // Значения аргументов конструктора и членов выносятся в переменные, каждая со своим
    // try/catch: это даёт точный PropertyPath даже для init/required-членов и аргументов
    // конструктора, которые нельзя обернуть по отдельности внутри инициализатора.
    // Та же техника, что в path-aware эмиссии генератора — пути совпадают в обоих режимах.
    private static Expression HoistObjectCreation(
        NewExpression constructorCall,
        MemberAssignment[] bindings,
        Type targetType)
    {
        var variables = new List<ParameterExpression>();
        var statements = new List<Expression>();

        var constructor = constructorCall.Constructor!;
        var parameters = constructor.GetParameters();
        var arguments = new Expression[constructorCall.Arguments.Count];

        for (var i = 0; i < arguments.Length; i++)
        {
            var name = parameters[i].Name ?? $"arg{i}";
            arguments[i] = HoistValue(constructorCall.Arguments[i], name, variables, statements);
        }

        var hoistedBindings = new MemberAssignment[bindings.Length];

        for (var i = 0; i < bindings.Length; i++)
        {
            var binding = bindings[i];
            var value = HoistValue(binding.Expression, binding.Member.Name, variables, statements);
            hoistedBindings[i] = Expression.Bind(binding.Member, value);
        }

        statements.Add(Expression.MemberInit(Expression.New(constructor, arguments), hoistedBindings));

        return Expression.Block(targetType, variables, statements);
    }

    private static ParameterExpression HoistValue(
        Expression value,
        string pathSegment,
        List<ParameterExpression> variables,
        List<Expression> statements)
    {
        var variable = Expression.Variable(value.Type);
        variables.Add(variable);

        statements.Add(WrapWithAnnotation(
            Expression.Assign(variable, value),
            Expression.Constant(pathSegment)));

        return variable;
    }

    // Единая обёртка атрибуции: сбой компонует сегмент пути через MappingException.AnnotatePath —
    // ту же фабрику использует сгенерированный код, поэтому пути совпадают в обоих режимах.
    private static Expression WrapWithAnnotation(Expression body, Expression pathSegment)
    {
        var exception = Expression.Parameter(typeof(Exception), "ex");

        return Expression.TryCatch(
            Expression.Block(typeof(void), body),
            Expression.Catch(
                exception,
                Expression.Throw(Expression.Call(AnnotatePathMethod, pathSegment, exception))));
    }

    private static readonly MethodInfo AnnotatePathMethod =
        typeof(MappingException).GetMethod(nameof(MappingException.AnnotatePath))!;

    private static IEnumerable<MemberAssignment> BuildMemberAssignments(
    Expression sourceExpr,
    NullabilityState sourceNullability,
    Type targetType,
    MappingPath path)
    {
        List<string> initializedNames = [];

        var settableOrInitOnlyProperties = targetType
        .GetProperties(BindingFlags.Public | BindingFlags.Instance)
        .Where(p => p.GetIndexParameters().Length == 0)
        .Where(p => p.SetMethod is { IsPublic: true });

        foreach (var property in settableOrInitOnlyProperties)
        {
            foreach (var (accessExpr, nullability)
                in GetMemberSourceAccess(sourceExpr, sourceNullability, property))
            {
                using var guard = path.Push(property.PropertyType, accessExpr.Type);
                if (BuildCreationBody(accessExpr,
                    nullability,
                    targetType: property.PropertyType, SafeNullability(property).WriteState,
                    path) is { } mappedExpr)
                {
                    mappedExpr = GuardNonNullableTarget(
                        mappedExpr, nullability, property.PropertyType,
                        SafeNullability(property).WriteState, $"{targetType.Name}.{property.Name}");

                    initializedNames.Add(property.Name);
                    yield return Expression.Bind(property, mappedExpr);
                    break;
                }

            }
        }


        var publicFields = targetType
            .GetFields(BindingFlags.Public | BindingFlags.Instance)
            .Where(f => !initializedNames.Contains(f.Name))
            .Where(f => !f.IsLiteral && !f.IsInitOnly);

        foreach (var field in publicFields)
        {
            foreach (var (accessExpr, nullability)
                in GetMemberSourceAccess(sourceExpr, sourceNullability, field))
            {
                using var guard = path.Push(field.FieldType, accessExpr.Type);
                if (BuildCreationBody(accessExpr, nullability,
                    field.FieldType, SafeNullability(field).WriteState,
                    path) is { } mappedExpr)
                {
                    mappedExpr = GuardNonNullableTarget(
                        mappedExpr, nullability, field.FieldType,
                        SafeNullability(field).WriteState, $"{targetType.Name}.{field.Name}");

                    yield return Expression.Bind(field, mappedExpr);
                    break;
                }
            }
        }
    }

    // A nullable source expression assigned to a non-nullable reference member
    // (e.g. FirstOrDefault over an empty collection) must fail the mapping
    // instead of silently writing null.
    private static Expression GuardNonNullableTarget(
        Expression mappedExpr,
        NullabilityState sourceNullability,
        Type targetMemberType,
        NullabilityState targetNullability,
        string targetMemberName)
    {
        if (targetNullability != NullabilityState.NotNull ||
            targetMemberType.IsValueType ||
            sourceNullability == NullabilityState.NotNull ||
            !CanBeNull(mappedExpr.Type) ||
            !targetMemberType.IsAssignableFrom(mappedExpr.Type))
        {
            return mappedExpr;
        }

        return Expression.Coalesce(
            mappedExpr,
            Expression.Throw(
                Expression.New(
                    typeof(InvalidOperationException).GetConstructor([typeof(string)])!,
                    Expression.Constant(
                        $"Cannot map null to non-nullable member '{targetMemberName}'.")),
                targetMemberType));
    }

    private static NewExpression? BuildConstructorCall(
    ConstructorInfo constructor,
    Expression sourceExpr,
    NullabilityState sourceNullability,
    MappingPath path)
    {

        HashSet<ParameterInfo> initialized = [];
        List<Expression> args = [];

        // 1. Маппим все аргументы конструктора.
        foreach (var parameter in constructor.GetParameters())
        {
            var paramNullability = SafeNullability(parameter).WriteState;

            // Явный путь члена цели применяется и к соответствующему параметру конструктора.
            var targetMember = parameter.Name is { Length: > 0 } parameterName
                ? FindTargetMember(constructor.DeclaringType!, parameterName)
                : null;

            var accesses = targetMember is not null
                ? GetMemberSourceAccess(sourceExpr, sourceNullability, targetMember)
                : GetSourceMemberAccess(sourceExpr, sourceNullability, parameter.Name!);

            foreach (var (accessExpr, nullability) in accesses)
            {
                using var guard = path.Push(parameter.ParameterType, accessExpr.Type);
                if (BuildCreationBody(accessExpr, nullability,
                    parameter.ParameterType, paramNullability,
                    path: path) is { } mappedExpr)
                {
                    args.Add(mappedExpr);
                    initialized.Add(parameter);
                    break;
                }
            }

            if (!initialized.Contains(parameter))
            {
                var canBeNull =
                    paramNullability == NullabilityState.Nullable ||
                    paramNullability == NullabilityState.Unknown && CanBeNull(parameter.ParameterType);

                if (!canBeNull)
                    return null;

                args.Add(Expression.Constant(null, parameter.ParameterType));
                initialized.Add(parameter);
            }
        }

        return args.Count > 0
            ? Expression.New(constructor, args)
            : Expression.New(constructor);

    }

    private static IEnumerable<MemberInfo> GetRequiredMemberNames(Type targetType)
    {
        var properties = targetType
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.GetCustomAttribute<RequiredMemberAttribute>() is not null)
            .OfType<MemberInfo>();

        var fields = targetType
            .GetFields(BindingFlags.Public | BindingFlags.Instance)
            .Where(f => f.GetCustomAttribute<RequiredMemberAttribute>() is not null)
            .OfType<MemberInfo>();

        return properties.Concat(fields);
    }

    private static Expression? BuildCollectionMapping(
        Expression sourceExpr,
        Type sourceElementType,
        Type targetElementType,
        Type targetCollectionType,
        MappingPath path)
    {
        // Атрибуции нужен цикл с индексом (Variable в общем Block), проекции — Select-лямбда
        // (Parameter): только Parameter допустим в дереве, транслируемом провайдером LINQ.
        var itemParam = path.WithPaths
            ? Expression.Variable(sourceElementType, "item")
            : Expression.Parameter(sourceElementType, "item");

        if (BuildCreationBody(itemParam, NullabilityState.NotNull,
            targetElementType, NullabilityState.Unknown,
            path) is not { } mappedItem) return null;

        var selectCall = path.WithPaths
            ? BuildAttributedItemList(sourceExpr, sourceElementType, targetElementType, itemParam, mappedItem)
            : Expression.Call(
                typeof(Enumerable),
                nameof(Enumerable.Select),
                [sourceElementType, targetElementType],
                sourceExpr,
                Expression.Lambda(mappedItem, itemParam));

        if (targetCollectionType.IsArray)
        {
            return Expression.Call(
                typeof(Enumerable),
                nameof(Enumerable.ToArray),
                [targetElementType],
                selectCall);
        }

        if (path.WithPaths && targetCollectionType.IsAssignableFrom(selectCall.Type))
        {
            return selectCall;
        }

        if (targetCollectionType.IsGenericType &&
            targetCollectionType.GetGenericTypeDefinition() == typeof(List<>))
        {
            return Expression.Call(
                typeof(Enumerable),
                nameof(Enumerable.ToList),
                [targetElementType],
                selectCall);
        }

        if (targetCollectionType.IsInterface)
        {
            return Expression.Call(
                typeof(Enumerable),
                nameof(Enumerable.ToList),
                [targetElementType],
                selectCall);
        }

        var ctor = targetCollectionType.GetConstructor([typeof(IEnumerable<>).MakeGenericType(targetElementType)]);
        if (ctor != null)
        {
            return Expression.New(ctor, selectCall);
        }

        var defaultCtor = targetCollectionType.GetConstructor(Type.EmptyTypes);
        if (defaultCtor is not null)
        {
            var collectionVar = Expression.Variable(targetCollectionType, "collection");

            List<Expression> body = [Expression.Assign(collectionVar, Expression.New(defaultCtor))];

            var addRangeMethod = FindCollectionAddRangeMethod(targetCollectionType, targetElementType);
            var addMethod = FindCollectionAddMethod(targetCollectionType, targetElementType);

            if (addRangeMethod is not null)
            {
                body.Add(Expression.Call(collectionVar, addRangeMethod, selectCall));
            }
            else if (addMethod is not null)
            {
                body.Add(BuildAddFromEnumerableLoop(
                    collectionVar,
                    addMethod,
                    selectCall,
                    targetElementType));
            }
            else
            {
                throw new MappingException(
                    $"Cannot map collection to type '{targetCollectionType.FullName}'. " +
                    "The collection must expose a public AddRange or Add method.");
            }

            body.Add(collectionVar);

            return Expression.Block(
                targetCollectionType,
                [collectionVar],
                body);
        }

        throw new MappingException($"Cannot map collection to type '{targetCollectionType.FullName}'.");
    }

    // Материализация в List<T> циклом с индексом: сбой элемента оборачивается путём [i],
    // как в Generated.MapList/MapCollectionWithPaths генератора.
    private static Expression BuildAttributedItemList(
        Expression sourceExpr,
        Type sourceElementType,
        Type targetElementType,
        ParameterExpression itemVar,
        Expression mappedItem)
    {
        var listType = typeof(List<>).MakeGenericType(targetElementType);
        var listVar = Expression.Variable(listType, "items");
        var indexVar = Expression.Variable(typeof(int), "index");

        var enumerableType = typeof(IEnumerable<>).MakeGenericType(sourceElementType);
        var enumeratorType = typeof(IEnumerator<>).MakeGenericType(sourceElementType);
        var enumeratorVar = Expression.Variable(enumeratorType, "enumerator");
        var getEnumeratorMethod = enumerableType.GetMethod(nameof(IEnumerable<object>.GetEnumerator))!;
        var currentProperty = enumeratorType.GetProperty(nameof(IEnumerator<object>.Current))!;
        var addMethod = listType.GetMethod(nameof(List<object>.Add), [targetElementType])!;

        var breakLabel = Expression.Label("ItemLoopBreak");

        var addWithGuard = WrapWithAnnotation(
            Expression.Call(listVar, addMethod, EnsureType(mappedItem, targetElementType)!),
            BuildIndexPath(indexVar));

        var loop = Expression.Loop(
            Expression.IfThenElse(
                Expression.Call(enumeratorVar, EnumeratorMoveNextMethod),
                Expression.Block(
                    typeof(void),
                    Expression.Assign(itemVar, Expression.Property(enumeratorVar, currentProperty)),
                    addWithGuard,
                    Expression.PostIncrementAssign(indexVar)),
                Expression.Break(breakLabel)),
            breakLabel);

        return Expression.Block(
            listType,
            [listVar, indexVar, enumeratorVar, itemVar],
            Expression.Assign(listVar, Expression.New(listType)),
            Expression.Assign(indexVar, Expression.Constant(0)),
            Expression.Assign(
                enumeratorVar,
                Expression.Call(Expression.Convert(sourceExpr, enumerableType), getEnumeratorMethod)),
            Expression.TryFinally(loop, Expression.Call(enumeratorVar, EnumeratorDisposeMethod)),
            listVar);
    }

    private static Expression BuildIndexPath(ParameterExpression indexVar)
    {
        var toStringMethod = typeof(int).GetMethod(nameof(int.ToString), [typeof(IFormatProvider)])!;

        return BuildBracketPath(Expression.Call(
            indexVar,
            toStringMethod,
            Expression.Constant(System.Globalization.CultureInfo.InvariantCulture, typeof(IFormatProvider))));
    }

    // Ключ словаря рендерится как [key] (null → [null]) — так же, как DictionaryElementError генератора.
    private static Expression BuildKeyPath(Expression keyAccess, Type keyType)
    {
        Expression keyString = Expression.Call(
            Expression.Convert(keyAccess, typeof(object)),
            ObjectToStringMethod);

        if (CanBeNull(keyType))
        {
            keyString = Expression.Condition(
                Expression.Equal(keyAccess, Expression.Constant(null, keyType)),
                Expression.Constant("null"),
                keyString);
        }

        return BuildBracketPath(keyString);
    }

    private static Expression BuildBracketPath(Expression inner) =>
        Expression.Call(
            StringConcat3Method,
            Expression.Constant("["),
            inner,
            Expression.Constant("]"));

    private static readonly MethodInfo StringConcat3Method =
        typeof(string).GetMethod(nameof(string.Concat), [typeof(string), typeof(string), typeof(string)])!;


    private static IEnumerable<(Expression Expression, NullabilityState Nullability)> GetSourceMemberAccess(
        Expression sourceExpr,
        NullabilityState nullability,
        string suffix)
    {
        if (string.IsNullOrEmpty(suffix))
        {
            yield return (sourceExpr, nullability);
            yield break;
        }

        if (suffix.StartsWith('_')) suffix = suffix[1..];

        var sourceType = sourceExpr.Type;
        var candidates = GetSourceMembers(sourceType)
            .OrderByDescending(m => m.Name.Length)
            .ToList();

        var exactMatches = candidates.Where(m => suffix.StartsWith(m.Name, StringComparison.Ordinal)).ToArray();
        var caseInsensitiveMatches = candidates.Except(exactMatches).Where(m => suffix.StartsWith(m.Name, StringComparison.OrdinalIgnoreCase));

        foreach (var match in exactMatches.Concat(caseInsensitiveMatches))
        {
            var rec = GetSourceMemberAccess(
                Expression.MakeMemberAccess(sourceExpr, match),
                nullability == NullabilityState.NotNull ? GetMemberNullability(match).ReadState : nullability,
                suffix[match.Name.Length..]);

            foreach (var (ex, n) in rec)
            {
                yield return (WrapNullCheck(sourceExpr, ex, n), n);
            }
        }

        if (IsCollectionType(sourceType, out var elementType))
        {
            foreach (var p in GetSourceMemberCollection(sourceExpr, nullability, suffix, elementType))
            {
                yield return p;
            }

        }
    }

    private static IEnumerable<(Expression Expression, NullabilityState Nullability)> GetSourceMemberCollection(
        Expression sourceExpr,
        NullabilityState nullability,
        string suffix,
        Type elementType)
    {
        var candidates = GetSourceMembers(elementType).ToArray();

        foreach (var op in CollectionOperations)
        {
            var aggregateNullability = op is "FirstOrDefault" or "LastOrDefault" ? NullabilityState.Nullable : NullabilityState.NotNull;
            var resultNullability = nullability == NullabilityState.NotNull ? aggregateNullability : nullability;

            if (suffix.StartsWith(op, StringComparison.Ordinal)
                && GetSourceMemberCollectionAggregates(sourceExpr, op, elementType) is { } x)
            {
                var rec = GetSourceMemberAccess(x, resultNullability, suffix[op.Length..]);

                foreach (var (ex, n) in rec)
                {
                    yield return (WrapNullCheck(sourceExpr, ex, n), n);
                }
            }
            else
            {
                if (candidates
                    .Where(m => suffix.StartsWith(m.Name + op, StringComparison.Ordinal))
                    .Select(m => (E: GetSourceMemberCollectionAggregates(sourceExpr, op, elementType, m), M: m))
                    .FirstOrDefault(x => x.E != null) is ({ } x1, { } m))
                {
                    var rec = GetSourceMemberAccess(x1, resultNullability, suffix[(m.Name + op).Length..]);

                    foreach (var (ex, n) in rec)
                    {
                        yield return (WrapNullCheck(sourceExpr, ex, n), n);
                    }
                }
            }
        }

    }

    private static MethodCallExpression? GetSourceMemberCollectionAggregates(Expression source, string op, Type elementType)
    {
        foreach (var method in GetEnumerableMethods(source, op, elementType, 1))
        {
            var parameters = method.GetParameters();
            if (parameters.Length == 1)
            {
                return Expression.Call(null, method, source);
            }
        }
        return null;
    }

    private static MethodCallExpression? GetSourceMemberCollectionAggregates(Expression source, string op, Type elementType, MemberInfo member)
    {
        var p = Expression.Parameter(elementType);
        var lambda = Expression.Lambda(Expression.MakeMemberAccess(p, member), p);
        foreach (var method in GetEnumerableMethods(source, op, elementType, 2))
        {
            var parameters = method.GetParameters();
            if (parameters[1].ParameterType == lambda.Type)
            {
                return Expression.Call(null, method, source, lambda);
            }
        }

        var memberType = GetMemberType(member);
        var selectCall = Expression.Call(
            typeof(Enumerable),
            nameof(Enumerable.Select),
            [elementType, memberType],
            source,
            lambda);
        foreach (var method in GetEnumerableMethods(selectCall, op, memberType, 1))
        {
            var parameters = method.GetParameters();
            if (parameters.Length == 1)
            {
                return Expression.Call(null, method, selectCall);
            }
        }
        return null;
    }

    private static IEnumerable<MethodInfo> GetEnumerableMethods(Expression source, string op, Type elementType, int parameterCount) =>
        typeof(Enumerable)
            .GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Where(m => m.Name == op)
            .Where(m => !m.IsGenericMethod || m.GetGenericArguments().Length == 1)
            .Select(m => m.IsGenericMethod ? m.MakeGenericMethod(elementType) : m)
            .Where(m =>
            {
                var ps = m.GetParameters();
                return ps.Length == parameterCount
                && ps is [{ } p, ..]
                && p.ParameterType.IsAssignableFrom(source.Type);
            });

    private static Expression WrapNullCheck(
        Expression source,
        Expression target,
        NullabilityState nullability)
    {
        if (nullability == NullabilityState.NotNull || !CanBeNull(source.Type))
        {
            return target;
        }

        var resultType = target.Type;

        if (resultType.IsValueType && Nullable.GetUnderlyingType(resultType) is null)
        {
            resultType = typeof(Nullable<>).MakeGenericType(resultType);
        }

        return Expression.Condition(
            Expression.Equal(source, Expression.Constant(null, source.Type)),
            Expression.Default(resultType),
            target.Type == resultType ? target : Expression.Convert(target, resultType),
            resultType);
    }

    private static bool CanBeNull(Type type)
    {
        return !type.IsValueType || Nullable.GetUnderlyingType(type) is not null;
    }

    private static IEnumerable<MemberInfo> GetSourceMembers(Type sourceType)
    {
        var properties = sourceType
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p =>
                p.CanRead &&
                p.GetGetMethod() is not null &&
                p.GetIndexParameters().Length == 0)
            .Cast<MemberInfo>();

        var fields = sourceType
            .GetFields(BindingFlags.Public | BindingFlags.Instance)
            .Cast<MemberInfo>();

        return properties.Concat(fields);
    }


    private static UnaryExpression? TryConvert(Expression expr, Type targetType)
    {
        var sourceType = expr.Type;
        var key = (targetType, sourceType);
        if (TryConvertCache.TryGetValue(key, out var canConvert) && !canConvert) return null;

        try
        {
            return Expression.Convert(expr, targetType);
        }
        catch (InvalidOperationException)
        {
            TryConvertCache[key] = false;
            return null;
        }
    }

    private static MethodCallExpression BuildStringToEnum(Expression source, Type enumType)
    {
        var parseMethod = typeof(EnumParser)
            .GetMethod(nameof(EnumParser.Parse))!
            .MakeGenericMethod(enumType);

        return Expression.Call(parseMethod, source);
    }

    private static bool IsCollectionType(Type type, [NotNullWhen(true)] out Type? elementType)
    {
        elementType = null;

        if (type == typeof(string))
            return false;

        if (type.IsArray)
        {
            elementType = type.GetElementType()!;
            return true;
        }

        if (type.IsGenericType)
        {
            var genType = type.GetGenericTypeDefinition();

            if (genType == typeof(IEnumerable<>) ||
                genType == typeof(ICollection<>) ||
                genType == typeof(IList<>) ||
                genType == typeof(List<>))
            {
                elementType = type.GetGenericArguments()[0];
                return true;
            }
        }

        var interfaces = type.GetInterfaces();

        foreach (var iface in interfaces)
        {
            if (iface.IsGenericType && iface.GetGenericTypeDefinition() == typeof(IEnumerable<>))
            {
                elementType = iface.GetGenericArguments()[0];
                return true;
            }
        }

        return false;
    }
    private static IEnumerable<MemberInfo> GetWritableMembers(Type type)
    {
        var properties = type
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.GetIndexParameters().Length == 0)
            .Where(p => p.SetMethod is { IsPublic: true })
            .Where(p => !IsInitOnly(p));

        var fields = type
            .GetFields(BindingFlags.Public | BindingFlags.Instance)
            .Where(f => !f.IsInitOnly && !f.IsLiteral);

        return properties.Cast<MemberInfo>().Concat(fields);
    }

    private static IEnumerable<MemberInfo> GetReadableNonWritableMembers(Type type)
    {
        var properties = type
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p =>
                p.CanRead &&
                p.GetGetMethod() is not null &&
                p.GetIndexParameters().Length == 0)
            .Where(p =>
                p.SetMethod is null ||
                !p.SetMethod.IsPublic ||
                IsInitOnly(p));

        var fields = type
            .GetFields(BindingFlags.Public | BindingFlags.Instance)
            .Where(f => f.IsInitOnly && !f.IsLiteral);

        return properties.Cast<MemberInfo>().Concat(fields);
    }

    private static Expression? EnsureType(Expression expression, Type type)
    {
        if (expression.Type == type)
        {
            return expression;
        }

        if (type.IsAssignableFrom(expression.Type))
        {
            return Expression.Convert(expression, type);
        }

        try
        {
            return Expression.Convert(expression, type);
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private static Expression ToVoid(Expression expression)
    {
        if (expression.Type == typeof(void))
        {
            return expression;
        }

        return Expression.Block(typeof(void), expression);
    }

    private static UnaryExpression ThrowNothingMapped(Type sourceType, Type targetType)
    {
        var message =
            $"Nothing were mapped from '{sourceType.FullName}' to '{targetType.FullName}'.";

        return Expression.Throw(
            Expression.New(
                typeof(MappingException).GetConstructor([typeof(string)])!,
                Expression.Constant(message)),
            targetType);
    }


    private static bool IsInitOnly(PropertyInfo property)
    {
        var setMethod = property.SetMethod;
        if (setMethod == null) return true;
        return setMethod.ReturnParameter.GetRequiredCustomModifiers().Contains(typeof(IsExternalInit));
    }

    private static Type GetMemberType(MemberInfo member) => member switch
    {
        PropertyInfo p => p.PropertyType,
        FieldInfo f => f.FieldType,
        _ => throw new InvalidOperationException("Unsupported member type")
    };

    private static NullabilityInfo GetMemberNullability(MemberInfo member) => member switch
    {
        PropertyInfo p => SafeNullability(p),
        FieldInfo f => SafeNullability(f),
        _ => throw new InvalidOperationException("Unsupported member type")
    };

    private static readonly string[] CollectionOperations = [
    nameof(Enumerable.FirstOrDefault),
    nameof(Enumerable.LastOrDefault),
    nameof(Enumerable.First),
    nameof(Enumerable.Last),
    nameof(Enumerable.Count),
    nameof(Enumerable.Average),
    nameof(Enumerable.Sum),
    nameof(Enumerable.Max),
    nameof(Enumerable.Min),
    nameof(Enumerable.Any),
    nameof(Enumerable.All)
    ];

    private static readonly MethodInfo ObjectToStringMethod =
        typeof(object).GetMethod(nameof(object.ToString), Type.EmptyTypes)!;

    private static readonly NullabilityInfoContext NullabilityContext = new();
    private static readonly ConcurrentDictionary<(Type Target, Type Source), bool> TryConvertCache = [];

    private static NullabilityInfo SafeNullability(PropertyInfo info)
    {
        lock (NullabilityContext)
        {
            return NullabilityContext.Create(info);
        }
    }
    private static NullabilityInfo SafeNullability(FieldInfo info)
    {
        lock (NullabilityContext)
        {
            return NullabilityContext.Create(info);
        }
    }
    private static NullabilityInfo SafeNullability(ParameterInfo info)
    {
        lock (NullabilityContext)
        {
            return NullabilityContext.Create(info);
        }
    }

    // ------------------------------------------------------------------
    // User-defined conversions ([FusionMapperConversion])
    // ------------------------------------------------------------------

    private static readonly ConcurrentDictionary<Assembly, Dictionary<(Type Source, Type Target), MethodInfo>> UserConversionCache = new();

    private static Expression? TryBuildUserConversion(Expression source, Type targetType)
    {
        if (TryFindUserConversion(source.Type, targetType) is not { } method)
        {
            return null;
        }

        var parameterType = method.GetParameters()[0].ParameterType;

        return EnsureType(source, parameterType) is { } argument
            ? Expression.Call(method, argument)
            : null;
    }

    private static MethodInfo? TryFindUserConversion(Type sourceType, Type targetType)
    {
        var key = (sourceType, targetType);

        foreach (var assembly in new[] { sourceType.Assembly, targetType.Assembly })
        {
            var conversions = UserConversionCache.GetOrAdd(assembly, ScanUserConversions);

            if (conversions.TryGetValue(key, out var method))
            {
                return method;
            }
        }

        return null;
    }

    private static Dictionary<(Type Source, Type Target), MethodInfo> ScanUserConversions(Assembly assembly)
    {
        var result = new Dictionary<(Type Source, Type Target), MethodInfo>();

        // Фреймворк-сборки не могут содержать пользовательских конверсий — не сканируем их.
        var fusionAssemblyName = typeof(FusionMapperConversionAttribute).Assembly.GetName().Name;
        if (assembly.GetName().Name != fusionAssemblyName &&
            !assembly.GetReferencedAssemblies().Any(r => r.Name == fusionAssemblyName))
        {
            return result;
        }

        Type?[] types;
        try
        {
            types = assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            types = ex.Types;
        }

        foreach (var type in types)
        {
            if (type is null || type.IsGenericTypeDefinition)
            {
                continue;
            }

            MethodInfo[] methods;
            try
            {
                // NonPublic намеренно: генератор принимает и internal-конверсии,
                // рантайм-фолбэк должен находить те же методы.
                methods = type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
            }
            catch (TypeLoadException)
            {
                continue;
            }

            foreach (var method in methods)
            {
                if (method.IsGenericMethod ||
                    method.ReturnType == typeof(void) ||
                    (!method.IsPublic && !method.IsAssembly) ||
                    method.GetParameters() is not [{ } parameter] ||
                    parameter.ParameterType.IsByRef)
                {
                    continue;
                }

                if (method.GetCustomAttribute<FusionMapperConversionAttribute>() is null)
                {
                    continue;
                }

                var key = (parameter.ParameterType, method.ReturnType);

                // Детерминированный выбор при дубликатах, как в генераторе.
                if (result.TryGetValue(key, out var existing) &&
                    string.CompareOrdinal(MethodDisplayName(existing), MethodDisplayName(method)) <= 0)
                {
                    continue;
                }

                result[key] = method;
            }
        }

        return result;
    }

    private static string MethodDisplayName(MethodInfo method) =>
        (method.DeclaringType?.FullName ?? string.Empty) + "." + method.Name;

    // ------------------------------------------------------------------
    // Dictionaries
    // ------------------------------------------------------------------

    private static bool IsDictionaryType(
        Type type,
        [NotNullWhen(true)] out Type? key,
        [NotNullWhen(true)] out Type? value)
    {
        var elements = ResolveDictionaryElements(type);
        key = elements?.Key;
        value = elements?.Value;
        return elements is not null;
    }

    // Зеркало генераторного ResolveDictionaryElements: IDictionary приоритетнее IReadOnlyDictionary.
    private static (Type Key, Type Value)? ResolveDictionaryElements(Type type)
    {
        (Type Key, Type Value)? readOnly = null;

        foreach (var candidate in type.GetInterfaces().Prepend(type))
        {
            if (!candidate.IsGenericType)
            {
                continue;
            }

            var definition = candidate.GetGenericTypeDefinition();
            var arguments = candidate.GetGenericArguments();

            if (definition == typeof(IDictionary<,>))
            {
                return (arguments[0], arguments[1]);
            }

            if (definition == typeof(IReadOnlyDictionary<,>))
            {
                readOnly ??= (arguments[0], arguments[1]);
            }
        }

        return readOnly;
    }

    private static Expression? BuildDictionaryMapping(
        Expression sourceExpr,
        Type sourceKey,
        Type sourceValue,
        Type targetKey,
        Type targetValue,
        Type targetType,
        MappingPath path,
        Expression? destination = null)
    {
        var dictionaryOfT = typeof(Dictionary<,>).MakeGenericType(targetKey, targetValue);

        Type dictType;
        if (targetType.IsInterface || targetType == dictionaryOfT)
        {
            dictType = dictionaryOfT;
        }
        else
        {
            if (targetType.GetConstructor(Type.EmptyTypes) is null ||
                FindDictionaryAddMethod(targetType, targetKey, targetValue) is null)
            {
                return null;
            }

            dictType = targetType;
        }

        var itemType = typeof(KeyValuePair<,>).MakeGenericType(sourceKey, sourceValue);
        var enumerableType = typeof(IEnumerable<>).MakeGenericType(itemType);
        var enumeratorType = typeof(IEnumerator<>).MakeGenericType(itemType);
        var enumeratorVar = Expression.Variable(enumeratorType, "enumerator");
        var dictVar = Expression.Variable(dictType, "dictionary");
        var itemAccess = Expression.Property(enumeratorVar, enumeratorType.GetProperty(nameof(IEnumerator<>.Current))!);

        Expression keyBody;
        using (path.Push(targetKey, sourceKey))
        {
            if (BuildCreationBody(
                    Expression.Property(itemAccess, nameof(KeyValuePair<,>.Key)),
                    NullabilityState.NotNull,
                    targetKey,
                    NullabilityState.Unknown,
                    path) is not { } key ||
                EnsureType(key, targetKey) is not { } typedKey)
            {
                return null;
            }

            keyBody = typedKey;
        }

        Expression valueBody;
        using (path.Push(targetValue, sourceValue))
        {
            if (BuildCreationBody(
                    Expression.Property(itemAccess, nameof(KeyValuePair<,>.Value)),
                    NullabilityState.NotNull,
                    targetValue,
                    NullabilityState.Unknown,
                    path) is not { } val ||
                EnsureType(val, targetValue) is not { } typedValue)
            {
                return null;
            }

            valueBody = typedValue;
        }

        var addMethod = FindDictionaryAddMethod(dictType, targetKey, targetValue)!;
        var getEnumeratorMethod = enumerableType.GetMethod(nameof(IEnumerable<>.GetEnumerator))!;
        var breakLabel = Expression.Label("DictionaryLoopBreak");

        Expression addStatement = Expression.Call(dictVar, addMethod, keyBody, valueBody);

        if (path.WithPaths)
        {
            addStatement = WrapWithAnnotation(
                addStatement,
                BuildKeyPath(Expression.Property(itemAccess, nameof(KeyValuePair<,>.Key)), sourceKey));
        }

        var loop = Expression.Loop(
            Expression.IfThenElse(
                Expression.Call(enumeratorVar, EnumeratorMoveNextMethod),
                addStatement,
                Expression.Break(breakLabel)),
            breakLabel);

        var createDictionary = Expression.New(dictType);
        if (destination is not null)
        {
            var comparerType = typeof(IEqualityComparer<>).MakeGenericType(targetKey);
            var comparer = Expression.Condition(
                Expression.TypeIs(destination, dictionaryOfT),
                Expression.Property(Expression.Convert(destination, dictionaryOfT), "Comparer"),
                Expression.Default(comparerType));
            createDictionary = Expression.New(dictionaryOfT.GetConstructor([comparerType])!, comparer);
        }

        List<Expression> body =
        [
            Expression.Assign(dictVar, createDictionary),
            Expression.Assign(enumeratorVar, Expression.Call(Expression.Convert(sourceExpr, enumerableType), getEnumeratorMethod)),
            Expression.TryFinally(loop, Expression.Call(enumeratorVar, EnumeratorDisposeMethod)),
            dictVar
        ];

        return Expression.Block(dictType, [dictVar, enumeratorVar], body);
    }

    private static Expression? TryBuildDictionaryMutation(
        Expression source,
        Expression target,
        Type targetType,
        MappingPath path)
    {
        if (!IsDictionaryType(targetType, out var targetKey, out var targetValue) ||
            !IsDictionaryType(source.Type, out var sourceKey, out var sourceValue))
        {
            return null;
        }

        var clearMethod = FindCollectionClearMethod(targetType);
        var addMethod = FindDictionaryAddMethod(targetType, targetKey, targetValue);

        if (clearMethod is null || addMethod is null)
        {
            return null;
        }

        var dictType = typeof(Dictionary<,>).MakeGenericType(targetKey, targetValue);

        if (BuildDictionaryMapping(source, sourceKey, sourceValue, targetKey, targetValue, dictType, path, target) is not { } creation)
        {
            return null;
        }

        var mappedVar = Expression.Variable(dictType, "mappedItems");

        // Материализация до Clear: сбой на элементе не должен оставить цель частично очищенной.
        List<Expression> body =
        [
            Expression.Assign(mappedVar, creation),
            Expression.Call(target, clearMethod),
            BuildDictionaryAddLoop(target, addMethod, mappedVar, targetKey, targetValue)
        ];

        return Expression.Block(typeof(void), [mappedVar], body);
    }

    private static BlockExpression BuildDictionaryAddLoop(
        Expression target,
        MethodInfo addMethod,
        Expression source,
        Type keyType,
        Type valueType)
    {
        var itemType = typeof(KeyValuePair<,>).MakeGenericType(keyType, valueType);
        var enumerableType = typeof(IEnumerable<>).MakeGenericType(itemType);
        var enumeratorType = typeof(IEnumerator<>).MakeGenericType(itemType);
        var enumeratorVar = Expression.Variable(enumeratorType, "enumerator");
        var itemAccess = Expression.Property(enumeratorVar, enumeratorType.GetProperty(nameof(IEnumerator<>.Current))!);
        var getEnumeratorMethod = enumerableType.GetMethod(nameof(IEnumerable<>.GetEnumerator))!;
        var breakLabel = Expression.Label("DictionaryAddLoopBreak");

        var loop = Expression.Loop(
            Expression.IfThenElse(
                Expression.Call(enumeratorVar, EnumeratorMoveNextMethod),
                Expression.Call(
                    target,
                    addMethod,
                    Expression.Property(itemAccess, nameof(KeyValuePair<,>.Key)),
                    Expression.Property(itemAccess, nameof(KeyValuePair<,>.Value))),
                Expression.Break(breakLabel)),
            breakLabel);

        return Expression.Block(
            typeof(void),
            [enumeratorVar],
            Expression.Assign(enumeratorVar, Expression.Call(Expression.Convert(source, enumerableType), getEnumeratorMethod)),
            Expression.TryFinally(loop, Expression.Call(enumeratorVar, EnumeratorDisposeMethod)));
    }

    private static MethodInfo? FindDictionaryAddMethod(Type type, Type keyType, Type valueType) =>
        type.GetMethod(
            "Add",
            BindingFlags.Public | BindingFlags.Instance,
            null,
            [keyType, valueType],
            null);

    private static readonly MethodInfo EnumeratorMoveNextMethod =
        typeof(System.Collections.IEnumerator).GetMethod(nameof(System.Collections.IEnumerator.MoveNext))!;

    private static readonly MethodInfo EnumeratorDisposeMethod =
        typeof(IDisposable).GetMethod(nameof(IDisposable.Dispose))!;

    // ------------------------------------------------------------------
    // Explicit source paths ([FusionMapperProperty])
    // ------------------------------------------------------------------

    private static IEnumerable<(Expression Expression, NullabilityState Nullability)> GetMemberSourceAccess(
        Expression sourceExpr,
        NullabilityState nullability,
        MemberInfo member)
    {
        if (member.GetCustomAttribute<FusionMapperPropertyAttribute>() is { SourcePath.Length: > 0 } attribute)
        {
            if (GetExplicitSourceAccess(sourceExpr, nullability, attribute.SourcePath) is { } explicitAccess)
            {
                yield return explicitAccess;
            }

            yield break;
        }

        foreach (var access in GetSourceMemberAccess(sourceExpr, nullability, member.Name))
        {
            yield return access;
        }
    }

    private static (Expression Expression, NullabilityState Nullability)? GetExplicitSourceAccess(
        Expression sourceExpr,
        NullabilityState nullability,
        string path)
    {
        var owners = new List<Expression>();
        var members = new List<MemberInfo>();
        var current = sourceExpr;

        foreach (var rawSegment in path.Split('.'))
        {
            var segment = rawSegment.Trim();

            if (segment.Length == 0)
            {
                return null;
            }

            var candidates = GetSourceMembers(current.Type).ToList();
            var cleanSegment = segment.TrimStart('_');

            var member = candidates.FirstOrDefault(m => m.Name == segment)
                ?? candidates.FirstOrDefault(m => string.Equals(m.Name, segment, StringComparison.OrdinalIgnoreCase))
                ?? candidates.FirstOrDefault(m => m.Name == cleanSegment)
                ?? candidates.FirstOrDefault(m => string.Equals(m.Name, cleanSegment, StringComparison.OrdinalIgnoreCase));

            if (member is null)
            {
                return null;
            }

            owners.Add(current);
            members.Add(member);
            current = Expression.MakeMemberAccess(current, member);
        }

        if (members.Count == 0)
        {
            return null;
        }

        var states = new List<NullabilityState>(members.Count);
        var chain = nullability;

        foreach (var member in members)
        {
            chain = chain == NullabilityState.NotNull
                ? GetMemberNullability(member).ReadState
                : chain;
            states.Add(chain);
        }

        var result = current;

        for (var i = members.Count - 1; i >= 0; i--)
        {
            result = WrapNullCheck(owners[i], result, states[i]);
        }

        return (result, chain);
    }

    private static MemberInfo? FindTargetMember(Type targetType, string name)
    {
        var property = targetType
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .FirstOrDefault(p => p.GetIndexParameters().Length == 0 &&
                string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));

        if (property is not null)
        {
            return property;
        }

        return targetType
            .GetFields(BindingFlags.Public | BindingFlags.Instance)
            .FirstOrDefault(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase));
    }

    private sealed class MemberComparer : IEqualityComparer<(string, Type)>
    {
        public static readonly MemberComparer Instance = new();

        public bool Equals((string, Type) x, (string, Type) y) =>
            x.Item2 == y.Item2 && Normalize(x.Item1) == Normalize(y.Item1);

        public int GetHashCode([DisallowNull] (string, Type) obj) =>
            HashCode.Combine(obj.Item2, Normalize(obj.Item1));

        private static string Normalize(string value) =>
            value.TrimStart('_').ToLowerInvariant() ?? string.Empty;
    }
}
