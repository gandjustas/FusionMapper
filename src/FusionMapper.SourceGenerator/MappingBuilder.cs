using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace FusionMapper.SourceGenerator;

class MappingBuilder(Compilation compilation)
{
    // Roslyn may run syntax Transform calls in parallel for the same Compilation,
    // and the same cached MappingBuilder instance (see the ConditionalWeakTable in
    // FusionMapperSourceGenerator) is then shared between those calls. The recursion
    // path below is per-Build state, so Build must not run concurrently.
    private readonly object buildGate = new();

    private readonly ConcurrentStack<(ITypeSymbol Source, ITypeSymbol Target)> path = new();
    private readonly ConcurrentDictionary<ITypeSymbol, TypeModel> typeModelCache = new (SymbolEqualityComparer.IncludeNullability);

    private readonly ConcurrentDictionary<ITypeSymbol, ImmutableArray<ReadableMember>> readableMembersCache =
    new(SymbolEqualityComparer.IncludeNullability);

    private readonly ConcurrentDictionary<ITypeSymbol, ImmutableArray<ReadableMember>> readableMembersByLengthCache =
        new(SymbolEqualityComparer.IncludeNullability);

    private readonly ConcurrentDictionary<INamedTypeSymbol, ImmutableArray<TargetMemberInfo>> targetMembersCache =
        new(SymbolEqualityComparer.IncludeNullability);

    private readonly ConcurrentDictionary<INamedTypeSymbol, ImmutableArray<string>> requiredMembersCache =
        new(SymbolEqualityComparer.IncludeNullability);

    private readonly ConcurrentDictionary<ITypeSymbol, ITypeSymbol?> collectionElementCache =
        new(SymbolEqualityComparer.IncludeNullability);

    private readonly ConcurrentDictionary<(ITypeSymbol Target, ITypeSymbol Element), CollectionPlan> collectionPlanCache =
        new(SymbolPairComparer.Instance);

    private readonly ConcurrentDictionary<ITypeSymbol, bool> hasCountPropertyCache =
        new(SymbolEqualityComparer.IncludeNullability);

    private readonly ConcurrentDictionary<(ITypeSymbol Source, ITypeSymbol Target), Mapping> mappingsCache =
        new(SymbolPairComparer.Instance);

    private readonly ConcurrentDictionary<(ITypeSymbol Source, ITypeSymbol Target), MappingGenerationException> failedMappingsCache =
        new(SymbolPairComparer.Instance);

    private readonly ConcurrentDictionary<ITypeSymbol, (ITypeSymbol Key, ITypeSymbol Value)?> dictionaryElementsCache =
        new(SymbolEqualityComparer.IncludeNullability);

    // Сканируется лениво один раз на компиляцию; доступ только под buildGate.
    private Dictionary<(ITypeSymbol Source, ITypeSymbol Target), IMethodSymbol>? userConversions;

    private INamedTypeSymbol? dictionaryOfT;

    private readonly INamedTypeSymbol enumerableOfT =
        compilation.GetSpecialType(SpecialType.System_Collections_Generic_IEnumerable_T);

    private readonly INamedTypeSymbol? listOfT =
        compilation.GetTypeByMetadataName("System.Collections.Generic.List`1");

    private readonly INamedTypeSymbol? iCollectionOfT =
        compilation.GetTypeByMetadataName("System.Collections.Generic.ICollection`1");

    private readonly INamedTypeSymbol? readOnlyListOfT =
        compilation.GetTypeByMetadataName("System.Collections.Generic.IReadOnlyList`1");

    private readonly INamedTypeSymbol? readOnlyCollectionOfT =
        compilation.GetTypeByMetadataName("System.Collections.Generic.IReadOnlyCollection`1");

    private readonly INamedTypeSymbol int32Type =
        compilation.GetSpecialType(SpecialType.System_Int32);

    private readonly INamedTypeSymbol boolType =
        compilation.GetSpecialType(SpecialType.System_Boolean);

    public Mapping Build(ITypeSymbol sourceSymbol, ITypeSymbol targetSymbol)
    {
        lock (buildGate)
        {
            var key = (sourceSymbol, targetSymbol);

            if (mappingsCache.TryGetValue(key, out var cached))
            {
                return cached;
            }

            if (failedMappingsCache.TryGetValue(key, out var failure))
            {
                throw new MappingGenerationException(failure.Message, failure.Descriptor);
            }

            try
            {
                var mapping = ResolveMapping(sourceSymbol, targetSymbol);
                mappingsCache[key] = mapping;
                return mapping;
            }
            catch (MappingGenerationException ex) when (ex is not RecursiveMappingGenerationException)
            {
                failedMappingsCache.TryAdd(key, ex);
                throw;
            }
        }
    }

    private Mapping ResolveMapping(ITypeSymbol source, ITypeSymbol target)
    {
        // Пользовательская конверсия побеждает все конвенции и не рекурсирует в тело метода,
        // поэтому проверяется до guards рекурсии: user-метод разрывает циклические графы.
        if (FindUserConversion(source, target) is { } conversion)
        {
            return new UserConversionMapping
            {
                SourceType = typeModelCache.GetOrAdd(source, TypeModel.Create),
                TargetType = typeModelCache.GetOrAdd(target, TypeModel.Create),
                MethodFullName = GetMethodFullName(conversion)
            };
        }

        using (Push(source, target)) return ResolveCore(source, target);
    }

    private Mapping ResolveCore(ITypeSymbol source, ITypeSymbol target)
    {
        if (source.IsAnonymousType || target.IsAnonymousType)
        {
            throw new MappingGenerationException(
                "Anonymous types are not supported by generated compile-time mapping.");
        }

        if (source is IArrayTypeSymbol sourceArray &&
            target is IArrayTypeSymbol targetArray)
        {
            return ResolveCollectionMapping(
                source,
                target,
                sourceArray.ElementType,
                targetArray.ElementType);
        }

        if (SymbolEqualityComparer.Default.Equals(source, target))
        {
            return CreateAssignMapping(source, target, AssignmentKind.SameType);
        }

        var conversion = compilation.ClassifyConversion(source, target);

        if (conversion.Exists && conversion.IsImplicit)
        {
            return CreateAssignMapping(source, target, AssignmentKind.ImplicitConversion);
        }

        var sourceCore = UnwrapNullable(source);
        var targetCore = UnwrapNullable(target);

        if (sourceCore.TypeKind == TypeKind.Enum && targetCore.SpecialType == SpecialType.System_String)
        {
            return CreateAssignMapping(source, target, AssignmentKind.EnumToString);
        }

        if (sourceCore.SpecialType == SpecialType.System_String && targetCore.TypeKind == TypeKind.Enum)
        {
            return CreateAssignMapping(source, target, AssignmentKind.StringToEnum);
        }

        // Словари проверяются до коллекций: IDictionary<K,V> — тоже IEnumerable<KeyValuePair<K,V>>,
        // но маппить его как коллекцию KVP нельзя.
        if (TryGetDictionaryElements(source, out _, out _) &&
            TryGetDictionaryElements(target, out _, out _))
        {
            return ResolveDictionaryMapping(source, target);
        }

        if (IsCollection(source, out var sourceElement) && IsCollection(target, out var targetElement))
        {
            return ResolveCollectionMapping(source, target, sourceElement, targetElement);
        }

        if (conversion.Exists && conversion.IsExplicit)
        {
            return CreateAssignMapping(source, target, AssignmentKind.ExplicitCast);
        }

        if (target is INamedTypeSymbol namedTarget && !IsSimpleType(namedTarget))
        {
            return ResolveObjectMapping(source, namedTarget);
        }

        throw new MappingGenerationException(
            $"Cannot map '{source.ToDisplayString()}' to '{target.ToDisplayString()}'.");
    }

    private AssignMapping CreateAssignMapping(
    ITypeSymbol source,
    ITypeSymbol target,
    AssignmentKind kind)
    {
        return new AssignMapping
        {
            SourceType = typeModelCache.GetOrAdd(source, TypeModel.Create),
            TargetType = typeModelCache.GetOrAdd(target, TypeModel.Create),
            Kind = kind
        };
    }

    private IMethodSymbol? FindUserConversion(ITypeSymbol source, ITypeSymbol target)
    {
        userConversions ??= ScanUserConversions();

        return userConversions.TryGetValue((source, target), out var method) ? method : null;
    }

    private Dictionary<(ITypeSymbol Source, ITypeSymbol Target), IMethodSymbol> ScanUserConversions()
    {
        var result = new Dictionary<(ITypeSymbol Source, ITypeSymbol Target), IMethodSymbol>(
            SymbolPairComparer.IgnoreNullabilityInstance);

        var attributeType = compilation.GetTypeByMetadataName("FusionMapper.FusionMapperConversionAttribute");
        if (attributeType is null)
        {
            return result;
        }

        foreach (var method in EnumerateAssemblyMethods(compilation.Assembly.GlobalNamespace))
        {
            // Невалидные сигнатуры диагностируются отдельно (FMAP012) и здесь просто пропускаются.
            if (ConversionSignature.Validate(method) is not null)
            {
                continue;
            }

            if (!method.GetAttributes().Any(a =>
                    SymbolEqualityComparer.Default.Equals(a.AttributeClass, attributeType)))
            {
                continue;
            }

            var key = (method.Parameters[0].Type, method.ReturnType);

            // Детерминированный выбор при дубликатах: побеждает лексикографически первое полное имя.
            if (result.TryGetValue(key, out var existing) &&
                string.CompareOrdinal(GetMethodFullName(existing), GetMethodFullName(method)) <= 0)
            {
                continue;
            }

            result[key] = method;
        }

        return result;
    }

    private static IEnumerable<IMethodSymbol> EnumerateAssemblyMethods(INamespaceSymbol ns)
    {
        foreach (var member in ns.GetMembers())
        {
            switch (member)
            {
                case INamespaceSymbol child:
                    foreach (var method in EnumerateAssemblyMethods(child))
                    {
                        yield return method;
                    }

                    break;

                case INamedTypeSymbol type:
                    foreach (var method in EnumerateTypeMethods(type))
                    {
                        yield return method;
                    }

                    break;
            }
        }
    }

    private static IEnumerable<IMethodSymbol> EnumerateTypeMethods(INamedTypeSymbol type)
    {
        foreach (var method in type.GetMembers().OfType<IMethodSymbol>())
        {
            yield return method;
        }

        foreach (var nested in type.GetTypeMembers())
        {
            foreach (var method in EnumerateTypeMethods(nested))
            {
                yield return method;
            }
        }
    }

    private static readonly SymbolDisplayFormat MethodContainerFormat = new(
        globalNamespaceStyle: SymbolDisplayGlobalNamespaceStyle.Included,
        typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypesAndNamespaces,
        miscellaneousOptions:
            SymbolDisplayMiscellaneousOptions.UseSpecialTypes |
            SymbolDisplayMiscellaneousOptions.EscapeKeywordIdentifiers);

    internal static string GetMethodFullName(IMethodSymbol method)
    {
        return method.ContainingType.ToDisplayString(MethodContainerFormat) + "." + method.Name;
    }

    private bool TryGetDictionaryElements(
        ITypeSymbol type,
        [NotNullWhen(true)] out ITypeSymbol? key,
        [NotNullWhen(true)] out ITypeSymbol? value)
    {
        if (dictionaryElementsCache.TryGetValue(type, out var cached))
        {
            key = cached?.Key;
            value = cached?.Value;
            return cached is not null;
        }

        var elements = ResolveDictionaryElements(type);
        dictionaryElementsCache[type] = elements;
        key = elements?.Key;
        value = elements?.Value;
        return elements is not null;
    }

    private static (ITypeSymbol Key, ITypeSymbol Value)? ResolveDictionaryElements(ITypeSymbol type)
    {
        (ITypeSymbol Key, ITypeSymbol Value)? readOnly = null;

        foreach (var candidate in EnumerateSelfAndInterfaces(type))
        {
            if (candidate is not INamedTypeSymbol { IsGenericType: true } named)
            {
                continue;
            }

            var definition = named.ConstructedFrom.ToDisplayString();

            if (definition == "System.Collections.Generic.IDictionary<TKey, TValue>")
            {
                return (named.TypeArguments[0], named.TypeArguments[1]);
            }

            if (definition == "System.Collections.Generic.IReadOnlyDictionary<TKey, TValue>")
            {
                readOnly ??= (named.TypeArguments[0], named.TypeArguments[1]);
            }
        }

        return readOnly;
    }

    private static IEnumerable<ITypeSymbol> EnumerateSelfAndInterfaces(ITypeSymbol type)
    {
        yield return type;

        foreach (var iface in type.AllInterfaces)
        {
            yield return iface;
        }
    }

    private DictionaryMapping ResolveDictionaryMapping(ITypeSymbol source, ITypeSymbol target)
    {
        if (!TryGetDictionaryElements(source, out var sourceKey, out var sourceValue) ||
            !TryGetDictionaryElements(target, out var targetKey, out var targetValue))
        {
            throw new MappingGenerationException(
                $"Cannot map '{source.ToDisplayString()}' to '{target.ToDisplayString()}': not a dictionary pair.");
        }

        var keyMapping = ResolveMapping(sourceKey, targetKey);
        var valueMapping = ResolveMapping(sourceValue, targetValue);

        var hasAdd = HasPublicInstanceMethod(target, "Add", parameterCount: 2);
        INamedTypeSymbol? materialized = null;

        if (target.TypeKind == TypeKind.Interface)
        {
            dictionaryOfT ??= compilation.GetTypeByMetadataName("System.Collections.Generic.Dictionary`2");
            materialized = dictionaryOfT?.Construct(targetKey, targetValue);
        }
        else
        {
            var hasParameterlessConstructor = target is INamedTypeSymbol named &&
                named.InstanceConstructors.Any(c =>
                    c.DeclaredAccessibility == Accessibility.Public && c.Parameters.Length == 0);

            if (hasParameterlessConstructor && hasAdd)
            {
                materialized = (INamedTypeSymbol)target;
            }
        }

        var supportsMutation =
            materialized is not null &&
            hasAdd &&
            HasPublicInstanceMethod(target, "Clear", parameterCount: 0);

        var useCapacityConstructor =
            materialized is not null &&
            HasCountProperty(source) &&
            materialized.ConstructedFrom.ToDisplayString() == "System.Collections.Generic.Dictionary<TKey, TValue>";

        return new DictionaryMapping
        {
            SourceType = typeModelCache.GetOrAdd(source, TypeModel.Create),
            TargetType = typeModelCache.GetOrAdd(target, TypeModel.Create),
            KeyMapping = keyMapping,
            ValueMapping = valueMapping,
            MaterializedType = typeModelCache.GetOrAdd(materialized ?? (INamedTypeSymbol)target, TypeModel.Create),
            IsMaterializable = materialized is not null,
            SupportsMutation = supportsMutation,
            UseCapacityConstructor = useCapacityConstructor
        };
    }

    private static bool IsKnownCollectionInterfaceSymbol(ITypeSymbol type)
    {
        if (type is not INamedTypeSymbol named || !named.IsGenericType)
        {
            return false;
        }

        var constructedFrom = named.ConstructedFrom.ToDisplayString();

        return constructedFrom is
            "System.Collections.Generic.IEnumerable<T>" or
            "System.Collections.Generic.ICollection<T>" or
            "System.Collections.Generic.IList<T>" or
            "System.Collections.Generic.IReadOnlyCollection<T>" or
            "System.Collections.Generic.IReadOnlyList<T>";
    }

    private CollectionSourceShape GetCollectionSourceShape(ITypeSymbol source, ITypeSymbol sourceElement)
    {
        if (source is IArrayTypeSymbol { IsSZArray: true })
        {
            return CollectionSourceShape.Array;
        }

        if (readOnlyListOfT is { } readOnlyList &&
            ImplementsInterface(source, readOnlyList.Construct(sourceElement)))
        {
            return CollectionSourceShape.Indexed;
        }

        if ((readOnlyCollectionOfT is { } readOnlyCollection &&
             ImplementsInterface(source, readOnlyCollection.Construct(sourceElement))) ||
            (iCollectionOfT is { } collection &&
             ImplementsInterface(source, collection.Construct(sourceElement))))
        {
            return CollectionSourceShape.CountOnly;
        }

        return CollectionSourceShape.Unknown;
    }

    // Интерфейсы, которые реализует T[]: материализация массивом сохраняет контракт.
    // IList<T>/ICollection<T> исключены — массив фиксированного размера, а эти
    // интерфейсы подразумевают возможность добавления элементов.
    private static bool IsReadOnlyCollectionInterface(ITypeSymbol type)
    {
        if (type is not INamedTypeSymbol named || !named.IsGenericType)
        {
            return false;
        }

        var constructedFrom = named.ConstructedFrom.ToDisplayString();

        return constructedFrom is
            "System.Collections.Generic.IEnumerable<T>" or
            "System.Collections.Generic.IReadOnlyCollection<T>" or
            "System.Collections.Generic.IReadOnlyList<T>";
    }

    private ObjectMapping ResolveObjectMapping(
        ITypeSymbol source,
        INamedTypeSymbol target)
    {
        var bindings = ImmutableArray.CreateBuilder<MemberBinding>();
        var unmappedMembers = ImmutableArray.CreateBuilder<string>();
        var assignableMembers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var member in GetTargetMembers(target))
        {
            if (!TryResolveMemberValue(
                    source,
                    member.Name,
                    member.Type,
                    out var sourcePath,
                    out var valueMapping,
                    out var explicitFailure,
                    member.ExplicitSourcePath))
            {
                // Явный путь, который не разрешился, — ошибка конфигурации, а не unmapped-член.
                if (member.ExplicitSourcePath is { Length: > 0 } && !member.IsIgnored)
                {
                    throw BuildExplicitPathException(source, target, member, explicitFailure);
                }

                // Член цели без источника: молча оставить default опасно,
                // поэтому имя сохраняется для диагностики FMAP005.
                if (member.CanWrite && !member.IsIgnored)
                {
                    unmappedMembers.Add(member.Name);
                }

                continue;
            }

            // Same-type словарь превращаем в DictionaryMapping, чтобы existing mutation работал.
            if (valueMapping is AssignMapping &&
                TryGetDictionaryElements(member.Type, out _, out _) &&
                TryGetDictionaryElements(sourcePath.FinalType, out _, out _))
            {
                valueMapping = ResolveDictionaryMapping(sourcePath.FinalType, member.Type);
            }

            // Если same-type коллекция поддерживает Clear/Add/AddRange,
            // превращаем AssignMapping в CollectionMapping, чтобы existing mutation работал.
            else if (valueMapping is AssignMapping &&
                IsCollection(member.Type, out var targetElement) &&
                IsCollection(sourcePath.FinalType, out var sourceElement))
            {
                var plan = GetCollectionPlan(member.Type, targetElement);

                if (!plan.IsArray && plan.Mutation != CollectionMutationKind.None)
                {
                    valueMapping = ResolveCollectionMapping(
                        sourcePath.FinalType,
                        member.Type,
                        sourceElement,
                        targetElement);
                }
            }

            var mutationKind = DetermineMutationKind(member, valueMapping);

            // A nullable source path assigned to a non-nullable reference member
            // must fail the mapping instead of silently writing null.
            var finalType = sourcePath.FinalType;
            var targetIsNonNullableReference =
                member.Type.IsReferenceType && member.Type.NullableAnnotation == NullableAnnotation.NotAnnotated;
            var sourceMayBeNull =
                finalType.IsReferenceType && finalType.NullableAnnotation != NullableAnnotation.NotAnnotated;

            bindings.Add(new MemberBinding
            {
                TargetMemberName = member.Name,
                Source = MaterializePath(sourcePath),
                Value = valueMapping,
                CanWrite = member.CanWrite,
                MutationKind = mutationKind,
                RequiresNullGuard = targetIsNonNullableReference && sourceMayBeNull
            });

            if (member.CanWrite)
            {
                assignableMembers.Add(member.Name);
            }
        }

        // A source with readable members must not silently map to an object that
        // receives none of them (e.g. List<int> -> class with an incompatible Add).
        if (bindings.Count == 0 && GetReadableMembers(source).Length > 0)
        {
            throw new MappingGenerationException(
                $"Cannot map '{source.ToDisplayString()}' to '{target.ToDisplayString()}': " +
                "none of the source members could be matched to the target.",
                FusionMapperInterceptorGenerator.NoMatchingMembersRule);
        }

        var requiredMembers = GetRequiredMemberNames(target).ToImmutableArray();

        var constructor = SelectConstructor(
            source,
            target,
            assignableMembers,
            requiredMembers);

        var creationMembers = bindings
            .Where(member => member.CanWrite)
            .Where(member => !constructor.AssignedMemberNames.Contains(member.TargetMemberName))
            .ToImmutableArray();

        // Члены, заполненные конструктором (например, позиционные record'ы), не считаются непокрытыми.
        var unmappedMemberNames = unmappedMembers
            .Where(name => !constructor.AssignedMemberNames.Contains(name))
            .ToImmutableArray();

        return new ObjectMapping
        {
            SourceType = typeModelCache.GetOrAdd(source, TypeModel.Create),
            TargetType = typeModelCache.GetOrAdd(target, TypeModel.Create),
            Constructor = constructor,
            Members = bindings.ToImmutable(),
            CreationMembers = creationMembers,
            UnmappedMemberNames = unmappedMemberNames
        };
    }

    private MemberMutationKind DetermineMutationKind(
        TargetMemberInfo member,
        Mapping value)
    {
        if (member.IsInitOnly)
        {
            return MemberMutationKind.Skip;
        }

        if (value is DictionaryMapping dictionary)
        {
            if (member.CanRead && dictionary.SupportsMutation)
            {
                return MemberMutationKind.MutateDictionary;
            }

            if (!member.CanRead && member.CanWrite)
            {
                return MemberMutationKind.Assign;
            }

            return MemberMutationKind.Skip;
        }

        if (value is CollectionMapping collection)
        {
            // Существующие массивы не мутируем и не заменяем.
            if (collection.Plan.IsArray)
            {
                return MemberMutationKind.Skip;
            }

            // Если коллекцию можно очистить и заполнить — мутируем её.
            if (member.CanRead && collection.Plan.Mutation != CollectionMutationKind.None)
            {
                return MemberMutationKind.MutateCollection;
            }

            // Если читать нельзя, но писать можно, можно только назначить заново.
            if (!member.CanRead && member.CanWrite)
            {
                return MemberMutationKind.Assign;
            }

            // Остальные существующие коллекции пропускаем.
            return MemberMutationKind.Skip;
        }

        // Если это AssignMapping (например, SameType для IEnumerable<int> -> IEnumerable<int>),
        // но целевой член — коллекция, то при existing mapping мы не перезаписываем ссылку.
        // Это защищает от потери ссылки на существующую коллекцию,
        // особенно для интерфейсов вроде IEnumerable<T>, которые нельзя безопасно мутировать.
        if (value is AssignMapping && IsCollection(member.Type, out _))
        {
            return MemberMutationKind.Skip;
        }

        if (member.CanRead &&
            value is ObjectMapping nestedObject &&
            !member.IsValueType &&
            nestedObject.TargetType.IsReference)
        {
            return MemberMutationKind.MutateObject;
        }

        if (member.CanWrite)
        {
            return MemberMutationKind.Assign;
        }

        return MemberMutationKind.Skip;
    }


    private SelectedConstructor SelectConstructor(
    ITypeSymbol source,
    INamedTypeSymbol target,
    ISet<string> assignableMembers,
    ImmutableArray<string> requiredMembers)
    {
        var candidates = ImmutableArray.CreateBuilder<SelectedConstructor>();

        foreach (var constructor in target.InstanceConstructors
                     .Where(c => c.DeclaredAccessibility == Accessibility.Public))
        {
            if (TryBuildConstructor(
                    source,
                    constructor,
                    assignableMembers,
                    requiredMembers,
                    out var selected))
            {
                candidates.Add(selected);
            }
        }

        if (target.IsValueType && requiredMembers.All(assignableMembers.Contains))
        {
            candidates.Add(new SelectedConstructor
            {
                Arguments = [],
                AssignedMemberNames = ImmutableHashSet.Create<string>(StringComparer.OrdinalIgnoreCase)
            });
        }

        if (candidates
            .OrderByDescending(c => c.Arguments.Count(a => a.IsMapped))
            .ThenByDescending(c => c.Arguments.Length)
            .Take(1)
            .ToArray()  
            is [{ } best ])
        {
            return best;

        }

        throw new NoSuitableConstructorException(
            $"No suitable constructor or required members are not mapped for type '{target.ToDisplayString()}'.");
    }

    private bool TryBuildConstructor(
    ITypeSymbol source,
    IMethodSymbol constructor,
    ISet<string> assignableMembers,
    ImmutableArray<string> requiredMembers,
    out SelectedConstructor result)
    {
        result = default;

        var arguments = ImmutableArray.CreateBuilder<ConstructorArgument>(constructor.Parameters.Length);
        var assignedNames = ImmutableHashSet.CreateBuilder<string>(StringComparer.OrdinalIgnoreCase);
        var targetMembers = GetTargetMembers(constructor.ContainingType);

        foreach (var parameter in constructor.Parameters)
        {
            // Явный путь члена цели применяется и к соответствующему параметру конструктора
            // (позиционные record'ы заполняются через конструктор).
            string? explicitSourcePath = null;

            if (parameter.Name is { Length: > 0 } name)
            {
                foreach (var targetMember in targetMembers)
                {
                    if (string.Equals(targetMember.Name, name, StringComparison.OrdinalIgnoreCase) &&
                        targetMember.ExplicitSourcePath is { Length: > 0 } memberPath)
                    {
                        explicitSourcePath = memberPath;
                        break;
                    }
                }
            }

            if (parameter.Name is { Length: > 0 } parameterName &&
                TryResolveMemberValue(
                    source,
                    parameterName,
                    parameter.Type,
                    out var sourcePath,
                    out var valueMapping,
                    out _,
                    explicitSourcePath))
            {
                arguments.Add(new ConstructorArgument
                {
                    ParameterType = typeModelCache.GetOrAdd(parameter.Type, TypeModel.Create),
                    IsMapped = true,
                    ParameterName = parameterName,
                    Source = MaterializePath(sourcePath),
                    Value = valueMapping
                });

                assignedNames.Add(parameterName);
                continue;
            }

            var parameterModel = typeModelCache.GetOrAdd(parameter.Type, TypeModel.Create);

            if (CanUseNullForUnmappedConstructorParameter(parameterModel))
            {
                arguments.Add(new ConstructorArgument
                {
                    ParameterType = parameterModel,
                    IsMapped = false,
                    ParameterName = parameter.Name ?? string.Empty,
                    Source = null,
                    Value = null
                });

                if (parameter.Name is { Length: > 0 } fallbackName)
                {
                    assignedNames.Add(fallbackName);
                }

                continue;
            }

            return false;
        }

        var setsRequiredMembers = constructor
            .GetAttributes()
            .Any(a => a.AttributeClass?.ToDisplayString()
                == "System.Diagnostics.CodeAnalysis.SetsRequiredMembersAttribute");

        if (!setsRequiredMembers)
        {
            var unassignedRequired = requiredMembers
                .Where(required =>
                    !assignableMembers.Contains(required) &&
                    !assignedNames.Contains(required))
                .ToList();

            if (unassignedRequired.Count > 0)
            {
                return false;
            }
        }

        result = new SelectedConstructor
        {
            Arguments = arguments.ToImmutable(),
            AssignedMemberNames = assignedNames.ToImmutable()
        };

        return true;
    }

    private CollectionMapping ResolveCollectionMapping(
    ITypeSymbol source,
    ITypeSymbol target,
    ITypeSymbol sourceElement,
    ITypeSymbol targetElement)
    {
        var elementMapping = ResolveMapping(sourceElement, targetElement);

        var plan = GetCollectionPlan(target, targetElement);
        var sourceShape = GetCollectionSourceShape(source, sourceElement);

        // План кешируется по целевому типу и не знает источник. Цикл с точной аллокацией
        // нужен только при преобразовании элементов; однотипные SZ-массивы остаются на
        // collection expression (компилятор сам даёт точноразмерную аллокацию и memmove),
        // а источники-не-массивы (List<T> -> T[]) — тоже, spread работает с любым
        // перечислением.
        if (source is IArrayTypeSymbol { IsSZArray: true } &&
            target is IArrayTypeSymbol { IsSZArray: true } &&
            elementMapping is not AssignMapping { Kind: AssignmentKind.SameType })
        {
            plan = plan with { MethodBodyCreation = CollectionCreationKind.ArrayMapLoop };
        }
        else if (elementMapping is AssignMapping { Kind: AssignmentKind.SameType })
        {
            // Конструктор List<T>(IEnumerable<T>) делает точную аллокацию и bulk-копирование
            // и для любых источников не медленнее collection expression.
            if (target is INamedTypeSymbol { IsGenericType: true } targetList &&
                SymbolEqualityComparer.Default.Equals(targetList.ConstructedFrom, listOfT))
            {
                plan = plan with { MethodBodyCreation = CollectionCreationKind.EnumerableConstructor };
            }
            // ICollection<T> -> T[]: bulk CopyTo вместо поэлементного переноса
            // collection expression; аллокация точная в обоих случаях.
            else if (target is IArrayTypeSymbol { IsSZArray: true } &&
                     source is not IArrayTypeSymbol &&
                     iCollectionOfT is { } iCollection &&
                     ImplementsInterface(source, iCollection.Construct(sourceElement)))
            {
                plan = plan with { MethodBodyCreation = CollectionCreationKind.CopyToArray };
            }
        }
        else if (target is IArrayTypeSymbol { IsSZArray: true } &&
                 source is not IArrayTypeSymbol)
        {
            // Преобразование элементов из не-массивного источника: sized — специализированный
            // inline-цикл (точная аллокация по Count), неизвестный размер — MapCollection
            // с LINQ ToArray вместо Select-итератора collection expression.
            plan = plan with
            {
                MethodBodyCreation = sourceShape == CollectionSourceShape.Unknown
                    ? CollectionCreationKind.CollectionMapLoop
                    : CollectionCreationKind.InlineCollectionMapLoop
            };
        }
        else if (target is INamedTypeSymbol { IsGenericType: true } listTarget &&
                 SymbolEqualityComparer.Default.Equals(listTarget.ConstructedFrom, listOfT))
        {
            // List<T> с преобразованием элементов: sized — inline-цикл с предвыделением
            // ёмкости по Count, неизвестный размер — MapList (рост списка).
            plan = plan with
            {
                MethodBodyCreation = sourceShape == CollectionSourceShape.Unknown
                    ? CollectionCreationKind.ListMapLoop
                    : CollectionCreationKind.InlineCollectionMapLoop
            };
        }
        else if (IsReadOnlyCollectionInterface(target))
        {
            // ReadOnly-интерфейсы с преобразованием элементов: точноразмерный T[].
            // Sized-источник — специализированный inline-цикл без делегата на элемент;
            // неизвестный размер — MapCollection с LINQ ToArray. Collection expression
            // [.. Select(...)] дал бы Select-итератор + растущий List<T>.
            plan = plan with
            {
                MethodBodyCreation = sourceShape == CollectionSourceShape.Unknown
                    ? CollectionCreationKind.CollectionMapLoop
                    : CollectionCreationKind.InlineCollectionMapLoop
            };
        }

        return new CollectionMapping
        {
            SourceType = typeModelCache.GetOrAdd(source, TypeModel.Create),
            TargetType = typeModelCache.GetOrAdd(target, TypeModel.Create),
            ElementTypeName = typeModelCache.GetOrAdd(targetElement, TypeModel.Create),
            ElementMapping = elementMapping,
            Plan = plan,
            SourceShape = sourceShape,
            InlineDestination = target is INamedTypeSymbol { IsGenericType: true } inlineListTarget &&
                SymbolEqualityComparer.Default.Equals(inlineListTarget.ConstructedFrom, listOfT)
                    ? CollectionInlineDestination.List
                    : CollectionInlineDestination.Array
        };
    }

    private static bool ImplementsInterface(ITypeSymbol type, INamedTypeSymbol interfaceType)
    {
        return SymbolEqualityComparer.Default.Equals(type, interfaceType) ||
               type.AllInterfaces.Any(i => SymbolEqualityComparer.Default.Equals(i, interfaceType));
    }

    private CollectionPlan GetCollectionPlan(ITypeSymbol target, ITypeSymbol elementType)
    {
        return collectionPlanCache.GetOrAdd(
            (target, elementType),
            key => this.BuildCollectionPlan(key.Target, key.Element));    
    }

    private CollectionPlan BuildCollectionPlan(
    ITypeSymbol target,
    ITypeSymbol elementType)
    {
        var isArray = target is IArrayTypeSymbol;

        var isGenericList = target is INamedTypeSymbol
        {
            IsGenericType: true
        } genericList && SymbolEqualityComparer.Default.Equals(
            genericList.ConstructedFrom,listOfT);

        var isKnownCollectionInterface = IsKnownCollectionInterfaceSymbol(target);

        var hasClear = HasPublicInstanceMethod(target, "Clear", parameterCount: 0);
        var hasAdd = HasPublicInstanceMethod(target, "Add", parameterCount: 1);
        var hasAddRange = HasPublicInstanceMethod(target, "AddRange", parameterCount: 1);

        var enumerableOfElement = compilation
            .GetSpecialType(SpecialType.System_Collections_Generic_IEnumerable_T)
            .Construct(elementType);

        var hasEnumerableConstructor = target is INamedTypeSymbol named &&
            named.InstanceConstructors.Any(c =>
                c.DeclaredAccessibility == Accessibility.Public &&
                c.Parameters.Length == 1 &&
                compilation.ClassifyConversion(enumerableOfElement, c.Parameters[0].Type).IsImplicit);

        var mutation = CollectionMutationKind.None;

        if (!isArray)
        {
            if (hasClear && hasAddRange)
            {
                mutation = CollectionMutationKind.ClearAddRange;
            }
            else if (hasClear && hasAdd)
            {
                mutation = CollectionMutationKind.ClearAdd;
            }
        }

        var methodBodyCreation = ChooseMethodBodyCollectionCreation(
            isArray,
            isGenericList,
            isKnownCollectionInterface,
            hasAdd,
            hasAddRange,
            hasEnumerableConstructor);

        var expressionTreeCreation = ChooseExpressionTreeCollectionCreation(
            isArray,
            isGenericList,
            isKnownCollectionInterface,
            hasEnumerableConstructor);

        return new CollectionPlan
        {
            IsArray = isArray,
            Mutation = mutation,
            MethodBodyCreation = methodBodyCreation,
            ExpressionTreeCreation = expressionTreeCreation
        };
    }

    private static CollectionCreationKind ChooseMethodBodyCollectionCreation(
    bool isArray,
    bool isGenericList,
    bool isKnownCollectionInterface,
    bool hasAdd,
    bool hasAddRange,
    bool hasEnumerableConstructor)
    {
        if (isArray || isGenericList || isKnownCollectionInterface || hasAdd)
        {
            return CollectionCreationKind.CollectionExpression;
        }

        if (hasAddRange)
        {
            return CollectionCreationKind.AddRangeClosure;
        }

        if (hasEnumerableConstructor)
        {
            return CollectionCreationKind.EnumerableConstructor;
        }

        return CollectionCreationKind.Unsupported;
    }

    private static CollectionCreationKind ChooseExpressionTreeCollectionCreation(
    bool isArray,
    bool isGenericList,
    bool isKnownCollectionInterface,
    bool hasEnumerableConstructor)
    {
        if (isArray)
        {
            return CollectionCreationKind.Array;
        }

        if (isGenericList || isKnownCollectionInterface)
        {
            return CollectionCreationKind.List;
        }

        if (hasEnumerableConstructor)
        {
            return CollectionCreationKind.EnumerableConstructor;
        }

        // Раньше здесь мог возвращаться ParameterlessEmpty.
        // Но для projection это тихо теряет данные.
        // Лучше запретить unsupported-коллекции в expression tree.
        return CollectionCreationKind.Unsupported;
    }

    private static bool HasPublicInstanceMethod(
    ITypeSymbol type,
    string name,
    int parameterCount)
    {
        return type
            .GetMembers(name)
            .OfType<IMethodSymbol>()
            .Any(method =>
                !method.IsStatic &&
                method.DeclaredAccessibility == Accessibility.Public &&
                method.Parameters.Length == parameterCount);
    }

    private bool TryResolveMemberValue(
    ITypeSymbol sourceType,
    string targetMemberName,
    ITypeSymbol targetMemberType,
    out ResolvedPath sourcePath,
    out Mapping valueMapping,
    out ExplicitPathFailure? explicitFailure,
    string? explicitSourcePath = null)
    {
        sourcePath = default!;
        valueMapping = default!;
        explicitFailure = null;

        // 0. Явный путь из [FusionMapperProperty]: только точное разрешение пути,
        // без конвенций, агрегатов и flattening.
        if (explicitSourcePath is { Length: > 0 })
        {
            if (!TryResolveExplicitSourcePath(sourceType, explicitSourcePath, out var explicitPath, out explicitFailure))
            {
                return false;
            }

            if (TryResolveMapping(explicitPath.FinalType, targetMemberType, out var explicitMapping))
            {
                sourcePath = explicitPath;
                valueMapping = explicitMapping;
                return true;
            }

            return false;
        }

        // 1. Если есть точное совпадение имени source-члена,
        // оно должно победить.
        if (TryResolveExactOrCaseInsensitiveSourcePath(
                sourceType,
                targetMemberName,
                out var exactPath) &&
            TryResolveMapping(exactPath.FinalType, targetMemberType, out var exactMapping))
        {
            sourcePath = exactPath;
            valueMapping = exactMapping;
            return true;
        }

        // 2. Агрегаты: ItemsCount, ItemsAny, ItemsValueSum,
        // ItemsNameFirstOrDefault и т.д.
        if (TryResolveAggregate(
                sourceType,
                targetMemberName,
                targetMemberType,
                out var aggregatePath,
                out var aggregateMapping))
        {
            sourcePath = aggregatePath;
            valueMapping = aggregateMapping;
            return true;
        }

        // 3. Обычный flattening.
        if (TryResolveSourcePath(sourceType, targetMemberName, out var flattenedPath) &&
            TryResolveMapping(flattenedPath.FinalType, targetMemberType, out var flattenedMapping))
        {
            sourcePath = flattenedPath;
            valueMapping = flattenedMapping;
            return true;
        }

        return false;
    }

    private bool TryResolveExactOrCaseInsensitiveSourcePath(
    ITypeSymbol sourceType,
    string suffix,
    out ResolvedPath path)
    {
        path = default!;

        if (string.IsNullOrEmpty(suffix))
        {
            return false;
        }

        var cleanSuffix = suffix.TrimStart('_');
        var members = GetReadableMembers(sourceType);

        var exact = members.FirstOrDefault(m => m.Name == cleanSuffix || m.Name == suffix);

        if (exact is { Name: { }, Type: { } exactType })
        {
            path = new ResolvedPath(
                [new ResolvedSegment(exact.Name, exactType)],
                exactType);

            return true;
        }

        var caseInsensitive = members.FirstOrDefault(m =>
            string.Equals(m.Name, cleanSuffix, StringComparison.OrdinalIgnoreCase));

        if (caseInsensitive is { Name: { }, Type: { } caseInsensitiveType })
        {
            path = new ResolvedPath(
                [new ResolvedSegment(caseInsensitive.Name, caseInsensitiveType)],
                caseInsensitiveType);

            return true;
        }

        return false;
    }

    private bool TryResolveAggregate(
        ITypeSymbol sourceRoot,
        string targetMemberName,
        ITypeSymbol targetType,
        out ResolvedPath collectionPath,
        out AggregateMapping mapping)
    {
        collectionPath = default!;
        mapping = default!;

        var cleanName = targetMemberName.TrimStart('_');

        foreach (var (kind, suffix) in AggregateSuffixes)
        {
            // Старый вариант: ItemsCount, ItemsValueSum, ItemsNameFirstOrDefault
            if (cleanName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                var prefix = cleanName[..^suffix.Length].TrimEnd('_');

                if (prefix.Length > 0 &&
                    TryResolveAggregateCore(
                        kind,
                        sourceRoot,
                        prefix,
                        trailingSelectorSuffix: string.Empty,
                        targetType,
                        out collectionPath,
                        out mapping))
                {
                    return true;
                }
            }

            // Новый вариант: CustomerAddressesFirstOrDefaultCity
            var searchStart = 0;

            while (searchStart < cleanName.Length)
            {
                var index = cleanName.IndexOf(
                    suffix,
                    searchStart,
                    StringComparison.OrdinalIgnoreCase);

                if (index < 0)
                {
                    break;
                }

                searchStart = index + suffix.Length;

                // Суффикс не должен быть в самом начале или в самом конце.
                // Конец уже обработан выше.
                if (index == 0 || index + suffix.Length >= cleanName.Length)
                {
                    continue;
                }

                var prefix = cleanName[..index].TrimEnd('_');
                var trailingSelector = cleanName[(index + suffix.Length)..].TrimStart('_');

                if (prefix.Length == 0 || trailingSelector.Length == 0)
                {
                    continue;
                }

                if (TryResolveAggregateCore(
                        kind,
                        sourceRoot,
                        prefix,
                        trailingSelector,
                        targetType,
                        out collectionPath,
                        out mapping))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private bool TryResolveAggregateCore(
        AggregateKind kind,
        ITypeSymbol sourceRoot,
        string prefix,
        string trailingSelectorSuffix,
        ITypeSymbol targetType,
        out ResolvedPath collectionPath,
        out AggregateMapping mapping)
    {
        collectionPath = default!;
        mapping = default!;

        if (!TryResolveCollectionPrefix(
                sourceRoot,
                prefix,
                out var resolvedCollectionPath,
                out var selectorSuffix))
        {
            return false;
        }

        if (!IsCollection(resolvedCollectionPath.FinalType, out var elementType))
        {
            return false;
        }

        if (!TryBuildLoweredAggregate(
                kind,
                resolvedCollectionPath,
                elementType,
                selectorSuffix,
                trailingSelectorSuffix,
                targetType,
                out mapping))
        {
            return false;
        }

        collectionPath = resolvedCollectionPath;
        return true;
    }


    private bool TryResolveCollectionPrefix(
    ITypeSymbol type,
    string suffix,
    out ResolvedPath path,
    out string remaining)
    {
        var membersByLength = GetReadableMembersByLength(type);

        path = default!;
        remaining = string.Empty;

        if (string.IsNullOrEmpty(suffix))
        {
            return false;
        }

        // Сначала пробуем весь suffix как путь к коллекции.
        if (TryResolveSourcePath(type, suffix, out var fullPath) &&
            IsCollection(fullPath.FinalType, out _))
        {
            path = fullPath;
            return true;
        }

        foreach (var member in membersByLength)
        {
            if (!TryCutPrefix(suffix, member.Name, out var rest))
            {
                continue;
            }

            if (IsCollection(member.Type, out _))
            {
                path = new ResolvedPath(
                    [new ResolvedSegment(member.Name, member.Type)],
                    member.Type);

                remaining = rest;
                return true;
            }

            if (TryResolveCollectionPrefix(member.Type, rest, out var nestedPath, out remaining))
            {
                path = new ResolvedPath(
                    [
                        new ResolvedSegment(member.Name, member.Type),
                    .. nestedPath.Segments
                    ],
                    nestedPath.FinalType);

                return true;
            }
        }

        return false;
    }

    private static bool TryCutPrefix(string text, string prefix, out string rest)
    {
        rest = string.Empty;

        if (text.Length < prefix.Length)
        {
            return false;
        }

        if (!text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        rest = text[prefix.Length..];
        return true;
    }

    private bool TryBuildLoweredAggregate(
        AggregateKind kind,
        ResolvedPath collectionPath,
        ITypeSymbol elementType,
        string leftSelectorSuffix,
        string trailingSelectorSuffix,
        ITypeSymbol targetType,
        out AggregateMapping mapping)
    {
        mapping = default!;

        var sourceModel = typeModelCache.GetOrAdd(collectionPath.FinalType, TypeModel.Create);
        var targetModel = typeModelCache.GetOrAdd(targetType, TypeModel.Create);
        var elementModel = typeModelCache.GetOrAdd(elementType, TypeModel.Create);

        var useCountProperty = HasCountProperty(collectionPath.FinalType);

        switch (kind)
        {
            case AggregateKind.Count:
                {
                    if (leftSelectorSuffix.Length > 0 || trailingSelectorSuffix.Length > 0)
                    {
                        return false;
                    }

                    if (!TryResolveMapping(
                            int32Type,
                            targetType,
                            out var resultMapping))
                    {
                        return false;
                    }

                    mapping = new AggregateMapping
                    {
                        Kind = kind,
                        SourceType = sourceModel,
                        TargetType = targetModel,
                        ElementType = elementModel,
                        Predicate = null,
                        Projection = null,
                        ResultMapping = resultMapping,
                        UseCountProperty = useCountProperty,
                        RequiresNullForgiving = false
                    };

                    return true;
                }

            case AggregateKind.Any:
            case AggregateKind.All:
                {
                    var hasSelector = leftSelectorSuffix.Length > 0 || trailingSelectorSuffix.Length > 0;

                    ResolvedPath? predicatePath = null;

                    if (hasSelector &&
                        !TryResolveAggregateSelectorPath(
                            elementType,
                            leftSelectorSuffix,
                            trailingSelectorSuffix,
                            out predicatePath))
                    {
                        return false;
                    }

                    if (predicatePath is { } resolvedPredicate &&
                        resolvedPredicate.FinalType.SpecialType != SpecialType.System_Boolean)
                    {
                        return false;
                    }

                    if (!TryResolveMapping(
                            boolType,
                            targetType,
                            out var resultMapping))
                    {
                        return false;
                    }

                    mapping = new AggregateMapping
                    {
                        Kind = kind,
                        SourceType = sourceModel,
                        TargetType = targetModel,
                        ElementType = elementModel,
                        Predicate = predicatePath is null
                            ? null
                            : new AggregatePredicate(MaterializePath(predicatePath)),
                        Projection = null,
                        ResultMapping = resultMapping,
                        UseCountProperty = useCountProperty,
                        RequiresNullForgiving = false
                    };

                    return true;
                }

            case AggregateKind.Sum:
            case AggregateKind.Average:
            case AggregateKind.Max:
            case AggregateKind.Min:
                {
                    var hasSelector = leftSelectorSuffix.Length > 0 || trailingSelectorSuffix.Length > 0;

                    AggregateProjection? projection = null;
                    var resultType = elementType;

                    if (hasSelector)
                    {
                        if (!TryResolveAggregateSelectorPath(
                                elementType,
                                leftSelectorSuffix,
                                trailingSelectorSuffix,
                                out var selectorPath))
                        {
                            return false;
                        }

                        var selectorModel = typeModelCache.GetOrAdd(selectorPath.FinalType, TypeModel.Create);

                        var selectorMapping = new AssignMapping
                        {
                            SourceType = selectorModel,
                            TargetType = selectorModel,
                            Kind = AssignmentKind.SameType
                        };

                        projection = new AggregateProjection(MaterializePath(selectorPath), selectorMapping);

                        resultType = selectorPath.FinalType;
                    }

                    if (!TryResolveMapping(resultType, targetType, out var resultMapping))
                    {
                        return false;
                    }

                    mapping = new AggregateMapping
                    {
                        Kind = kind,
                        SourceType = sourceModel,
                        TargetType = targetModel,
                        ElementType = elementModel,
                        Predicate = null,
                        Projection = projection,
                        ResultMapping = resultMapping,
                        UseCountProperty = useCountProperty,
                        RequiresNullForgiving = false
                    };

                    return true;
                }

            case AggregateKind.First:
            case AggregateKind.Last:
            case AggregateKind.FirstOrDefault:
            case AggregateKind.LastOrDefault:
                {
                    AggregatePredicate? predicate = null;

                    // Новый сценарий:
                    // CustomerAddressesIsPrimaryFirstOrDefaultCity
                    //
                    // leftSelectorSuffix = IsPrimary
                    // trailingSelectorSuffix = City
                    if (trailingSelectorSuffix.Length > 0)
                    {
                        if (leftSelectorSuffix.Length > 0)
                        {
                            if (!TryResolveSourcePath(
                                    elementType,
                                    leftSelectorSuffix,
                                    out var predicatePath))
                            {
                                return false;
                            }

                            if (predicatePath.FinalType.SpecialType != SpecialType.System_Boolean)
                            {
                                return false;
                            }

                            predicate = new AggregatePredicate(MaterializePath(predicatePath));
                        }

                        if (!TryResolveMemberValue(
                                elementType,
                                trailingSelectorSuffix,
                                targetType,
                                out var postPath,
                                out var postMapping,
                                out _))
                        {
                            return false;
                        }

                        mapping = new AggregateMapping
                        {
                            Kind = kind,
                            SourceType = sourceModel,
                            TargetType = targetModel,
                            ElementType = elementModel,
                            Predicate = predicate,
                            Projection = new AggregateProjection(MaterializePath(postPath), postMapping),
                            ResultMapping = null,
                            UseCountProperty = useCountProperty,
                            RequiresNullForgiving = RequiresNullForgiving(kind, targetModel)
                        };

                        return true;
                    }

                    // Старый сценарий:
                    // ItemsFirst
                    // ItemsNameFirstOrDefault
                    if (leftSelectorSuffix.Length == 0)
                    {
                        if (!TryResolveMapping(elementType, targetType, out var elementMapping))
                        {
                            return false;
                        }

                        mapping = new AggregateMapping
                        {
                            Kind = kind,
                            SourceType = sourceModel,
                            TargetType = targetModel,
                            ElementType = elementModel,
                            Predicate = null,
                            Projection = new AggregateProjection(null, elementMapping),
                            ResultMapping = null,
                            UseCountProperty = useCountProperty,
                            RequiresNullForgiving = RequiresNullForgiving(kind, targetModel)
                        };

                        return true;
                    }

                    if (!TryResolveSourcePath(
                            elementType,
                            leftSelectorSuffix,
                            out var simpleSelectorPath))
                    {
                        return false;
                    }

                    if (!TryResolveMapping(
                            simpleSelectorPath.FinalType,
                            targetType,
                            out var selectorMapping))
                    {
                        return false;
                    }

                    mapping = new AggregateMapping
                    {
                        Kind = kind,
                        SourceType = sourceModel,
                        TargetType = targetModel,
                        ElementType = elementModel,
                        Predicate = null,
                        Projection = new AggregateProjection(MaterializePath(simpleSelectorPath),selectorMapping),
                        ResultMapping = null,
                        UseCountProperty = useCountProperty,
                        RequiresNullForgiving = RequiresNullForgiving(kind, targetModel)
                    };

                    return true;
                }

            default:
                return false;
        }
    }

    private bool TryResolveAggregateSelectorPath(
    ITypeSymbol elementType,
    string leftSelectorSuffix,
    string trailingSelectorSuffix,
    out ResolvedPath path)
    {
        path = default!;

        var candidates = (leftSelectorSuffix.Length, trailingSelectorSuffix.Length) switch
        {
            (0, _) => new[] { trailingSelectorSuffix },
            (_, 0) => [leftSelectorSuffix],
            _ =>
            [
            leftSelectorSuffix + trailingSelectorSuffix,
            trailingSelectorSuffix,
            leftSelectorSuffix
        ]
        };

        foreach (var candidate in candidates)
        {
            if (candidate.Length == 0)
            {
                continue;
            }

            if (TryResolveSourcePath(elementType, candidate, out path))
            {
                return true;
            }
        }

        return false;
    }

    private bool HasCountProperty(ITypeSymbol type)
    {
        return hasCountPropertyCache.GetOrAdd(type, static t => HasCountPropertyCore(t));
    }

    private static bool HasCountPropertyCore(ITypeSymbol type)
    {
        return type
            .GetMembers("Count")
            .OfType<IPropertySymbol>()
            .Any(p =>
                !p.IsStatic &&
                p.GetMethod is not null &&
                IsAccessibleFromGeneratedCode(p) &&
                IsAccessibleFromGeneratedCode(p.GetMethod));
    }


    private static bool RequiresNullForgiving(AggregateKind kind, TypeModel targetType)
    {
        return kind is AggregateKind.FirstOrDefault or AggregateKind.LastOrDefault &&
               targetType.IsReference &&
               !targetType.IsNullableByNullability;
    }

    private bool TryResolveMapping(
        ITypeSymbol source,
        ITypeSymbol target,
        [NotNullWhen(true)] out Mapping? mapping)
    {
        var key = (source, target);

        if (mappingsCache.TryGetValue(key, out mapping))
        {
            return mapping is not null;
        }

        if (failedMappingsCache.ContainsKey(key))
        {
            mapping = null;
            return false;
        }

        try
        {
            mapping = ResolveMapping(source, target);
            mappingsCache[key] = mapping;
            return true;
        }
        catch (MappingGenerationException ex) when (ex is not RecursiveMappingGenerationException)
        {
            failedMappingsCache.TryAdd(key, ex);
            mapping = null;
            return false;
        }
    }

    private bool TryResolveSourcePath(
    ITypeSymbol sourceType,
    string suffix,
    out ResolvedPath path)
    {
        path = default!;

        if (string.IsNullOrEmpty(suffix))
        {
            return false;
        }

        var cleanSuffix = suffix.TrimStart('_');

        var members = GetReadableMembers(sourceType);

        var exact = members.FirstOrDefault(m => m.Name == cleanSuffix || m.Name == suffix);

        if (exact is { Name: { }, Type: { } exactType })
        {
            path = new ResolvedPath(
                [new ResolvedSegment(exact.Name, exactType)],
                exactType);

            return true;
        }

        var caseInsensitive = members.FirstOrDefault(m =>
            string.Equals(m.Name, cleanSuffix, StringComparison.OrdinalIgnoreCase));

        if (caseInsensitive is { Name: { }, Type: { } caseInsensitiveType })
        {
            path = new ResolvedPath(
                [new ResolvedSegment(caseInsensitive.Name, caseInsensitiveType)],
                caseInsensitiveType);

            return true;
        }

        foreach (var member in members.OrderByDescending(m => m.Name.Length))
        {
            if (!cleanSuffix.StartsWith(member.Name, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (cleanSuffix.Length <= member.Name.Length)
            {
                continue;
            }

            var remainingSuffix = cleanSuffix[member.Name.Length..];

            if (!TryResolveSourcePath(member.Type, remainingSuffix, out var nestedPath))
            {
                continue;
            }

            path = new ResolvedPath(
                [new ResolvedSegment(member.Name, member.Type), .. nestedPath.Segments],
                nestedPath.FinalType);

            return true;
        }

        return false;
    }

    private bool TryResolveExplicitSourcePath(
        ITypeSymbol sourceType,
        string path,
        out ResolvedPath resolved,
        out ExplicitPathFailure? failure)
    {
        resolved = default!;
        failure = null;

        var current = sourceType;
        var segments = ImmutableArray.CreateBuilder<ResolvedSegment>();
        var resolvedNames = new List<string>();

        foreach (var rawSegment in path.Split('.'))
        {
            var segment = rawSegment.Trim();

            if (segment.Length == 0)
            {
                failure = new ExplicitPathFailure(segment, [], string.Join(".", resolvedNames));
                return false;
            }

            var members = GetReadableMembers(current).ToArray();
            var cleanSegment = segment.TrimStart('_');

            var match = members.FirstOrDefault(m => m.Name == segment)
                ?? members.FirstOrDefault(m => string.Equals(m.Name, segment, StringComparison.OrdinalIgnoreCase))
                ?? members.FirstOrDefault(m => m.Name == cleanSegment)
                ?? members.FirstOrDefault(m => string.Equals(m.Name, cleanSegment, StringComparison.OrdinalIgnoreCase));

            if (match is null)
            {
                failure = new ExplicitPathFailure(
                    segment,
                    [.. members.Select(m => m.Name)],
                    string.Join(".", resolvedNames));
                return false;
            }

            segments.Add(new ResolvedSegment(match.Name, match.Type));
            resolvedNames.Add(match.Name);
            current = match.Type;
        }

        if (segments.Count == 0)
        {
            failure = new ExplicitPathFailure(path, [], string.Empty);
            return false;
        }

        resolved = new ResolvedPath(segments.ToImmutable(), current);
        return true;
    }

    private static MappingGenerationException BuildExplicitPathException(
        ITypeSymbol source,
        ITypeSymbol target,
        TargetMemberInfo member,
        ExplicitPathFailure? failure)
    {
        var explicitPath = member.ExplicitSourcePath!;
        var on = $"[FusionMapperProperty(\"{explicitPath}\")] on '{target.ToDisplayString()}.{member.Name}'";

        var properties = new List<DiagnosticProperty>
        {
            new(DiagnosticProperties.MemberName, member.Name),
            new(DiagnosticProperties.ExplicitPath, explicitPath)
        };

        // failure == null означает: путь разрешился, но его тип не маппится в тип члена.
        if (failure is null)
        {
            return new MappingGenerationException(
                $"{on}: the path resolves on '{source.ToDisplayString()}', but its type cannot be mapped " +
                $"to '{member.Type.ToDisplayString()}'. Provide a [FusionMapperConversion] for that pair.",
                FusionMapperInterceptorGenerator.UnresolvedExplicitSourcePathRule,
                [.. properties]);
        }

        properties.Add(new(DiagnosticProperties.FailedSegment, failure.FailedSegment));
        properties.Add(new(DiagnosticProperties.CandidateSegments, string.Join(",", failure.Candidates)));
        properties.Add(new(DiagnosticProperties.ResolvedPrefix, failure.ResolvedPrefix));

        var after = failure.ResolvedPrefix.Length > 0 ? $" after '{failure.ResolvedPrefix}'" : string.Empty;
        var closest = MemberNameSimilarity.RankClosest(failure.FailedSegment, failure.Candidates, 3).ToArray();

        var suggestion = closest.Length > 0
            ? $" Did you mean: {string.Join(", ", closest.Select(c => $"'{c}'"))}?"
            : " No readable members are available at that point.";

        return new MappingGenerationException(
            $"{on}: segment '{failure.FailedSegment}' not found{after}.{suggestion}",
            FusionMapperInterceptorGenerator.UnresolvedExplicitSourcePathRule,
            [.. properties]);
    }

    private SourcePath MaterializePath(ResolvedPath path)
    {
        return new SourcePath
        {
            Segments = [.. path.Segments
                .Select(segment => new SourcePathSegment
                {
                    MemberName = segment.Name,
                    Type = typeModelCache.GetOrAdd(segment.Type, TypeModel.Create)
                })]
        };
    }

    private static bool CanUseNullForUnmappedConstructorParameter(TypeModel parameterType)
    {
        return parameterType.IsNullableValue ||
               (parameterType.IsReference && parameterType.Annotation == NullableAnnotation.Annotated);
    }

    internal ImmutableArray<string> GetReadableMemberNames(ITypeSymbol type) =>
        [.. GetReadableMembers(type).Select(member => member.Name)];

    internal ImmutableArray<(string Name, ITypeSymbol Type)> GetReadableMembersWithType(ITypeSymbol type) =>
        [.. GetReadableMembers(type).Select(member => (member.Name, member.Type))];

    internal ITypeSymbol? GetTargetMemberType(INamedTypeSymbol type, string memberName) =>
        GetTargetMembers(type).FirstOrDefault(member => member.Name == memberName)?.Type;

    private ImmutableArray<ReadableMember> GetReadableMembers(ITypeSymbol type)
    {
        return readableMembersCache.GetOrAdd(type, static t => [.. GetReadableMembersCore(t)]);
    }

    private ImmutableArray<ReadableMember> GetReadableMembersByLength(ITypeSymbol type)
    {
        return readableMembersByLengthCache.GetOrAdd(
            type,
            t => [.. GetReadableMembers(t).OrderByDescending(m => m.Name.Length)]);
    }

    private ImmutableArray<TargetMemberInfo> GetTargetMembers(INamedTypeSymbol type)
    {
        return targetMembersCache.GetOrAdd(type, static t => [.. GetTargetMembersCore(t)]);
    }

    private ImmutableArray<string> GetRequiredMemberNames(INamedTypeSymbol type)
    {
        return requiredMembersCache.GetOrAdd(type, static t => [.. GetRequiredMemberNamesCore(t)]);
    }

    private static IEnumerable<ReadableMember> GetReadableMembersCore(ITypeSymbol type)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var currentType in GetTypeAndBaseTypes(type))
        {
            foreach (var property in currentType.GetMembers().OfType<IPropertySymbol>())
            {
                if (property.IsStatic || property.Parameters.Length > 0 || property.GetMethod is null)
                {
                    continue;
                }

                if (!IsAccessibleFromGeneratedCode(property) ||
                    !IsAccessibleFromGeneratedCode(property.GetMethod))
                {
                    continue;
                }

                if (!seen.Add(property.Name))
                {
                    continue;
                }

                yield return new ReadableMember(property.Name, property.Type);
            }

            foreach (var field in currentType.GetMembers().OfType<IFieldSymbol>())
            {
                if (field.IsStatic)
                {
                    continue;
                }

                if (!IsAccessibleFromGeneratedCode(field))
                {
                    continue;
                }

                if (!seen.Add(field.Name))
                {
                    continue;
                }

                yield return new ReadableMember(field.Name, field.Type);
            }
        }
    }
    private static IEnumerable<TargetMemberInfo> GetTargetMembersCore(INamedTypeSymbol type)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var currentType in GetTypeAndBaseTypes(type))
        {
            foreach (var property in currentType.GetMembers().OfType<IPropertySymbol>())
            {
                if (property.IsStatic || property.Parameters.Length > 0)
                {
                    continue;
                }

                var canRead = property.GetMethod is not null &&
                    IsAccessibleFromGeneratedCode(property) &&
                    IsAccessibleFromGeneratedCode(property.GetMethod);

                var canWrite = property.SetMethod is not null &&
                    IsAccessibleFromGeneratedCode(property) &&
                    IsAccessibleFromGeneratedCode(property.SetMethod);

                if (!canRead && !canWrite)
                {
                    continue;
                }

                if (!seen.Add(property.Name))
                {
                    continue;
                }

                yield return new TargetMemberInfo(
                    property.Name,
                    property.Type,
                    property.IsRequired,
                    IsInitOnlyProperty(property),
                    canRead,
                    canWrite,
                    property.Type.IsValueType,
                    HasFusionMapperIgnoreAttribute(property),
                    GetExplicitSourcePath(property));
            }

            foreach (var field in currentType.GetMembers().OfType<IFieldSymbol>())
            {
                if (field.IsStatic || field.IsConst)
                {
                    continue;
                }

                if (!IsAccessibleFromGeneratedCode(field))
                {
                    continue;
                }

                if (!seen.Add(field.Name))
                {
                    continue;
                }

                yield return new TargetMemberInfo(
                    field.Name,
                    field.Type,
                    field.IsRequired,
                    IsInitOnly: false,
                    CanRead: true,
                    CanWrite: !field.IsReadOnly,
                    field.Type.IsValueType,
                    HasFusionMapperIgnoreAttribute(field),
                    GetExplicitSourcePath(field));
            }
        }
    }

    private static bool HasFusionMapperIgnoreAttribute(ISymbol symbol)
    {
        return symbol.GetAttributes().Any(attribute =>
            attribute.AttributeClass is { } attributeClass &&
            attributeClass.ToDisplayString() == "FusionMapper.FusionMapperIgnoreAttribute");
    }

    private static string? GetExplicitSourcePath(ISymbol symbol)
    {
        foreach (var attribute in symbol.GetAttributes())
        {
            if (attribute.AttributeClass?.ToDisplayString() == "FusionMapper.FusionMapperPropertyAttribute" &&
                attribute.ConstructorArguments is [{ Value: string path }])
            {
                return path;
            }
        }

        return null;
    }

    private static IEnumerable<string> GetRequiredMemberNamesCore(INamedTypeSymbol type)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var currentType in GetTypeAndBaseTypes(type))
        {
            foreach (var property in currentType.GetMembers().OfType<IPropertySymbol>())
            {
                if (property.IsRequired && seen.Add(property.Name))
                {
                    yield return property.Name;
                }
            }

            foreach (var field in currentType.GetMembers().OfType<IFieldSymbol>())
            {
                if (field.IsRequired && seen.Add(field.Name))
                {
                    yield return field.Name;
                }
            }
        }
    }

    private static bool IsInitOnlyProperty(IPropertySymbol property)
    {
        var setter = property.SetMethod;

        if (setter is null)
        {
            return false;
        }

        foreach (var modifier in setter.ReturnTypeCustomModifiers)
        {
            if (modifier.IsOptional)
            {
                continue;
            }

            var modifierType = modifier.Modifier;

            if (modifierType.Name == "IsExternalInit" &&
                modifierType.ContainingNamespace.ToDisplayString() == "System.Runtime.CompilerServices")
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsAccessibleFromGeneratedCode(ISymbol symbol) => symbol.DeclaredAccessibility == Accessibility.Public;

    private bool IsCollection(
        ITypeSymbol type,
        [NotNullWhen(true)] out ITypeSymbol? elementType)
    {
        if (collectionElementCache.TryGetValue(type, out var cached))
        {
            elementType = cached;
            return cached is not null;
        }

        elementType = ResolveCollectionElement(type);
        collectionElementCache[type] = elementType;

        return elementType is not null;
    }

    private ITypeSymbol? ResolveCollectionElement(ITypeSymbol type)
    {
        if (type.SpecialType == SpecialType.System_String)
        {
            return null;
        }

        if (type is IArrayTypeSymbol array)
        {
            return array.ElementType;
        }

        if (type is INamedTypeSymbol named &&
            named.IsGenericType &&
            SymbolEqualityComparer.Default.Equals(named.ConstructedFrom, enumerableOfT))
        {
            return named.TypeArguments[0];
        }

        foreach (var iface in type.AllInterfaces)
        {
            if (iface.IsGenericType &&
                SymbolEqualityComparer.Default.Equals(iface.ConstructedFrom, enumerableOfT))
            {
                return iface.TypeArguments[0];
            }
        }

        return null;
    }


    private PopScope Push(ITypeSymbol source, ITypeSymbol target)
    {
        foreach (var (Source, Target) in path)
        {
            if (SymbolEqualityComparer.Default.Equals(Source, source)
                && SymbolEqualityComparer.Default.Equals(Target, target))
            {
                var chain = string.Join(" -> ", path.Reverse()
                    .Select(p => $"{p.Source.ToDisplayString()}->{p.Target.ToDisplayString()}"));

                throw new RecursiveMappingGenerationException(
                    $"Recursive mapping detected between '{source.ToDisplayString()}' and '{target.ToDisplayString()}'. " +
                    $"Cycle: {chain} -> {source.ToDisplayString()}. " +
                    "Break it with a [FusionMapperConversion] static method for one of these pairs: " +
                    "the generator calls it as-is and never recurses into its body.");
            }
        }

        path.Push((source, target));
        return new PopScope(this, source, target);
    }

    private readonly struct PopScope(MappingBuilder owner, ITypeSymbol source, ITypeSymbol target) : IDisposable
    {
        public void Dispose()
        {
            while (true)
            {
                if(owner.path.TryPop(out var e))
                {
                    if(ReferenceEquals(e.Source, source) && ReferenceEquals(e.Target, target))
                    {
                        break;
                    }
                    throw new InvalidOperationException();
                }
            }
            
                
        }
    }


    private static bool IsSimpleType(INamedTypeSymbol type)
    {
        return type.SpecialType switch
        {
            SpecialType.System_Boolean => true,
            SpecialType.System_Char => true,
            SpecialType.System_SByte => true,
            SpecialType.System_Byte => true,
            SpecialType.System_Int16 => true,
            SpecialType.System_UInt16 => true,
            SpecialType.System_Int32 => true,
            SpecialType.System_UInt32 => true,
            SpecialType.System_Int64 => true,
            SpecialType.System_UInt64 => true,
            SpecialType.System_Decimal => true,
            SpecialType.System_Single => true,
            SpecialType.System_Double => true,
            SpecialType.System_String => true,
            SpecialType.System_DateTime => true,
            _ => type.TypeKind == TypeKind.Enum,
        };
    }

    private static ITypeSymbol UnwrapNullable(ITypeSymbol type)
    {
        return type is INamedTypeSymbol
        {
            IsValueType: true,
            ConstructedFrom.SpecialType: SpecialType.System_Nullable_T
        } nullable
            ? nullable.TypeArguments[0]
            : type;
    }

    private static IEnumerable<ITypeSymbol> GetTypeAndBaseTypes(ITypeSymbol type)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            yield return current;
        }
    }

    private static readonly (AggregateKind Kind, string Suffix)[] AggregateSuffixes =
[
        (AggregateKind.FirstOrDefault, nameof(AggregateKind.FirstOrDefault)),
        (AggregateKind.LastOrDefault, nameof(AggregateKind.LastOrDefault)),
        (AggregateKind.First, nameof(AggregateKind.First)),
        (AggregateKind.Last, nameof(AggregateKind.Last)),
        (AggregateKind.Count, nameof(AggregateKind.Count)),
        (AggregateKind.Any, nameof(AggregateKind.Any)),
        (AggregateKind.All, nameof(AggregateKind.All)),
        (AggregateKind.Sum, nameof(AggregateKind.Sum)),
        (AggregateKind.Average, nameof(AggregateKind.Average)),
        (AggregateKind.Max, nameof(AggregateKind.Max)),
        (AggregateKind.Min, nameof(AggregateKind.Min))
    ];

    private sealed record ReadableMember(string Name, ITypeSymbol Type);

    private sealed record ResolvedPath(ImmutableArray<ResolvedSegment> Segments, ITypeSymbol FinalType);

    private sealed record ResolvedSegment(string Name, ITypeSymbol Type);

    /// <summary>
    /// Детали сбоя явного пути: какой сегмент не нашёлся, что было доступно в этой точке
    /// и какой префикс уже разрешился. Основа для actionable-сообщения и фикса опечатки.
    /// </summary>
    private sealed record ExplicitPathFailure(
        string FailedSegment,
        ImmutableArray<string> Candidates,
        string ResolvedPrefix);

    private sealed record TargetMemberInfo(
        string Name,
        ITypeSymbol Type,
        bool IsRequired,
        bool IsInitOnly,
        bool CanRead,
        bool CanWrite,
        bool IsValueType,
        bool IsIgnored = false,
        string? ExplicitSourcePath = null);

    private sealed class SymbolPairComparer : IEqualityComparer<(ITypeSymbol Source, ITypeSymbol Target)>
    {
        public static SymbolPairComparer Instance { get; } = new(SymbolEqualityComparer.IncludeNullability);

        public static SymbolPairComparer IgnoreNullabilityInstance { get; } = new(SymbolEqualityComparer.Default);

        private readonly SymbolEqualityComparer comparer;

        private SymbolPairComparer(SymbolEqualityComparer comparer)
        {
            this.comparer = comparer;
        }

        public bool Equals(
            (ITypeSymbol Source, ITypeSymbol Target) x,
            (ITypeSymbol Source, ITypeSymbol Target) y)
        {
            return comparer.Equals(x.Source, y.Source) &&
                   comparer.Equals(x.Target, y.Target);
        }

        public int GetHashCode((ITypeSymbol Source, ITypeSymbol Target) obj)
        {
            return HashCode.Combine(
                comparer.GetHashCode(obj.Source),
                comparer.GetHashCode(obj.Target));
        }
    }
}

