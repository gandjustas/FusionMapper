using System.Text;
using Microsoft.CodeAnalysis;

namespace FusionMapper.SourceGenerator;

internal static class MappingEmitter
{
    private enum EmitContext
    {
        MethodBody,
        ExpressionTree,

        /// <summary>
        /// TryMap-граф: каждый член/элемент оборачивается в try/catch, компонующий полный
        /// PropertyPath. Map-путь (MethodBody) не затрагивается и сохраняет измеренную скорость.
        /// </summary>
        PathAware
    }

    public static IEnumerable<string> Emit(CallKind kind, Mapping mapping)
    {
        return kind switch
        {
            CallKind.SourceTo => EmitCreateBody(mapping),
            CallKind.SourceToExisting => EmitExistingBody(mapping),
            CallKind.TrySourceTo => EmitTryCreateBody(mapping),
            CallKind.ProjectionTo => [EmitExpressionLambda(mapping)],
            _ => throw new InvalidOperationException()
        };
    }

    // ------------------------------------------------------------------
    // Creation body: SourceTo
    // ------------------------------------------------------------------
    private static IEnumerable<string> EmitCreateBody(Mapping mapping)
    {
        ThrowIfUnsupportedCollection(mapping);

        if (mapping.SourceType.IsNullableByNullability &&
            !IsNullableValueToNonNullableValue(mapping))
        {
            if (mapping.TargetType.IsReference || mapping.TargetType.IsNullableByNullability)
            {
                yield return $"if (source == null) return {DefaultLiteral(mapping.TargetType)};";
            }
            else
            {
                yield return "if (source == null) throw new global::System.InvalidOperationException(\"Cannot map null source to a non-nullable value type.\");";
            }
        }

        yield return $"return {EmitCore(mapping, "source", EmitContext.MethodBody)};";
    }

    // ------------------------------------------------------------------
    // Fallible creation body: TrySourceTo
    // ------------------------------------------------------------------
    private static IEnumerable<string> EmitTryCreateBody(Mapping mapping)
    {
        ThrowIfUnsupportedCollection(mapping);

        var resultType = $"global::FusionMapper.MappingResult<{mapping.TargetType.Signature}>";

        yield return "try";
        yield return "{";

        // Guard on runtime nullability, not just annotations: pre-registration keys by
        // runtime type, so a non-nullable call site's mapper can serve a null source.
        if (mapping.SourceType.CanBeNullRuntime &&
            !IsNullableValueToNonNullableValue(mapping))
        {
            if (mapping.TargetType.IsReference || mapping.TargetType.IsNullableByNullability)
            {
                yield return $"    if (source == null) return {resultType}.Success({DefaultLiteral(mapping.TargetType)});";
            }
            else
            {
                yield return "    if (source == null) throw new global::System.InvalidOperationException(\"Cannot map null source to a non-nullable value type.\");";
            }
        }

        yield return $"    return {resultType}.Success({EmitCore(mapping, "source", EmitContext.PathAware)});";
        yield return "}";
        yield return "catch (global::System.Exception __ex)";
        yield return "{";
        yield return $"    return {resultType}.Failure(global::FusionMapper.MappingError.FromException(__ex));";
        yield return "}";
    }

    private static void ThrowIfUnsupportedCollection(Mapping mapping)
    {
        if (mapping is CollectionMapping
            {
                Plan.MethodBodyCreation: CollectionCreationKind.Unsupported
            } unsupportedCollection)
        {
            throw new MappingGenerationException(
                $"Cannot materialize collection '{unsupportedCollection.TargetType.FullName}'. " +
                "The target collection does not have a suitable constructor, Add or AddRange.",
                FusionMapperInterceptorGenerator.UnsupportedCollectionRule);
        }
    }

    // ------------------------------------------------------------------
    // Existing body: SourceToExisting
    // ------------------------------------------------------------------
    private static IEnumerable<string> EmitExistingBody(Mapping mapping)
    {
        if (mapping.SourceType.CanBeNullRuntime && !IsNullableValueToNonNullableValue(mapping))
        {
            yield return "if (source == null) return target;";
        }

        if (mapping.TargetType.CanBeNullRuntime)
        {
            yield return $"if (target == null) return {EmitCore(mapping, "source", EmitContext.MethodBody)};";
        }

        switch (mapping)
        {
            case CollectionMapping collection:
                {
                    if (collection.Plan.IsArray)
                    {
                        yield return
                            $"throw new global::FusionMapper.MappingException(\"Mapping into an existing array of '{collection.TargetType.FullName}' is not supported.\");";
                        yield break;
                    }

                    if (collection.Plan.Mutation == CollectionMutationKind.None)
                    {
                        yield return "return target;";
                        yield break;
                    }

                    foreach (var line in EmitCollectionMutationStatements(collection, "source", "target"))
                    {
                        yield return line;
                    }

                    yield return "return target;";
                    yield break;
                }

            case DictionaryMapping dictionary:
                {
                    foreach (var line in EmitDictionaryMutationStatements(dictionary, "source", "target"))
                    {
                        yield return line;
                    }

                    yield return "return target;";
                    yield break;
                }

            case ObjectMapping objectMapping:
                {
                    var statements = EmitObjectMutationStatements(objectMapping, "source", "target").ToList();

                    if (statements.Count == 0)
                    {
                        throw new MappingGenerationException(
                            $"Mapping into an existing instance of '{objectMapping.TargetType.FullName}' is not supported.",
                            FusionMapperInterceptorGenerator.UnsupportedExistingTargetRule);
                    }

                    foreach (var statement in statements)
                    {
                        yield return statement;
                    }

                    yield return "return target;";
                    yield break;
                }

            default:
                yield return $"return {EmitCore(mapping, "source", EmitContext.MethodBody)};";
                yield break;
        }
    }

    private static IEnumerable<string> EmitObjectMutationStatements(
        ObjectMapping mapping,
        string sourceExpression,
        string targetExpression)
    {
        foreach (var member in mapping.Members)
        {
            switch (member.MutationKind)
            {
                case MemberMutationKind.Skip:
                    continue;

                case MemberMutationKind.Assign:
                    {
                        if (member.Value.SourceType.CanBeNullRuntime &&
                            member.Value.TargetType.IsValueType &&
                            !member.Value.TargetType.IsNullableValue)
                        {
                            var access = BuildAccessExpression(sourceExpression, member.Source, nullConditional: true);
                            var mappedValue = EmitValue(member.Value, "__value", EmitContext.MethodBody);
                            yield return "{";
                            yield return $"    var __value = {access};";
                            yield return $"    if (__value != null) {targetExpression}.{member.TargetMemberName} = {mappedValue};";
                            yield return "}";
                        }
                        else
                        {
                            var value = EmitMemberBinding(member, sourceExpression, EmitContext.MethodBody);
                            yield return $"{targetExpression}.{member.TargetMemberName} = {value};";
                        }

                        continue;
                    }

                case MemberMutationKind.MutateObject:
                    {
                        foreach (var statement in EmitNestedObjectMutation(member, sourceExpression, targetExpression))
                        {
                            yield return statement;
                        }

                        continue;
                    }

                case MemberMutationKind.MutateCollection:
                case MemberMutationKind.MutateDictionary:
                    {
                        foreach (var statement in EmitNestedContainerMutation(member, sourceExpression, targetExpression))
                        {
                            yield return statement;
                        }

                        continue;
                    }
            }
        }
    }

    private static IEnumerable<string> EmitNestedObjectMutation(
        MemberBinding member,
        string sourceExpression,
        string targetExpression)
    {
        var sourceAccess = BuildAccessExpression(sourceExpression, member.Source);
        var mappedValue = EmitValue(member.Value, sourceAccess, EmitContext.MethodBody);

        yield return "{";
        yield return $"    var __current = {targetExpression}.{member.TargetMemberName};";
        yield return "    if (__current == null)";
        yield return "    {";

        if (member.CanWrite)
        {
            if (member.Value.SourceType.CanBeNullRuntime)
            {
                var guard = $"{sourceAccess} != null";
                guard = WrapIntermediateNullChecks(
                    sourceExpression,
                    member.Source,
                    "false",
                    guard);

                yield return $"        if ({guard})";
                yield return "        {";
                yield return $"            {targetExpression}.{member.TargetMemberName} = {mappedValue};";
                yield return "        }";
            }
            else
            {
                yield return $"        {targetExpression}.{member.TargetMemberName} = {mappedValue};";
            }
        }

        yield return "    }";
        yield return "    else";
        yield return "    {";

        var nestedMapping = (ObjectMapping)member.Value;

        if (nestedMapping.SourceType.IsNullableByNullability)
        {
            yield return $"        if ({sourceAccess} != null)";
            yield return "        {";

            foreach (var nestedLine in EmitObjectMutationStatements(nestedMapping, sourceAccess, "__current"))
            {
                yield return $"            {nestedLine}";
            }

            yield return "        }";
        }
        else
        {
            foreach (var nestedLine in EmitObjectMutationStatements(nestedMapping, sourceAccess, "__current"))
            {
                yield return $"        {nestedLine}";
            }
        }

        yield return "    }";
        yield return "}";
    }


    // Коллекции и словари мутируются одинаково: создать при null, иначе очистить и заполнить
    // существующий экземпляр. Различается только эмиттер внутренних statements.
    private static IEnumerable<string> EmitNestedContainerMutation(
        MemberBinding member,
        string sourceExpression,
        string targetExpression)
    {
        var sourceAccess = BuildAccessExpression(sourceExpression, member.Source);
        var mappedValue = EmitValue(member.Value, sourceAccess, EmitContext.MethodBody);

        yield return "{";
        yield return $"    var __current = {targetExpression}.{member.TargetMemberName};";
        yield return "    if (__current == null)";
        yield return "    {";

        if (member.CanWrite)
        {
            if (member.Value.SourceType.CanBeNullRuntime)
            {
                var guard = WrapIntermediateNullChecks(
                    sourceExpression,
                    member.Source,
                    "false",
                    $"{sourceAccess} != null");

                yield return $"        if ({guard})";
                yield return "        {";
                yield return $"            {targetExpression}.{member.TargetMemberName} = {mappedValue};";
                yield return "        }";
            }
            else
            {
                yield return $"        {targetExpression}.{member.TargetMemberName} = {mappedValue};";
            }
        }

        yield return "    }";
        yield return "    else";
        yield return "    {";

        var innerLines = member.Value switch
        {
            CollectionMapping collection => EmitCollectionMutationStatements(collection, sourceAccess, "__current"),
            DictionaryMapping dictionary => EmitDictionaryMutationStatements(dictionary, sourceAccess, "__current"),
            _ => throw new InvalidOperationException(
                $"Unsupported nested mutation for member '{member.TargetMemberName}'.")
        };

        if (member.Value.SourceType.IsNullableByNullability)
        {
            yield return $"        if ({sourceAccess} != null)";
            yield return "        {";

            foreach (var line in innerLines)
            {
                yield return $"            {line}";
            }

            yield return "        }";
        }
        else
        {
            foreach (var line in innerLines)
            {
                yield return $"        {line}";
            }
        }

        yield return "    }";
        yield return "}";
    }

    private static IEnumerable<string> EmitDictionaryMutationStatements(
        DictionaryMapping mapping,
        string sourceExpression,
        string targetExpression)
    {
        if (!mapping.SupportsMutation)
        {
            yield break;
        }

        // Материализация до Clear: сбой на элементе не должен оставить цель частично очищенной.
        yield return $"var __mappedItems = {EmitDictionaryCreation(mapping, sourceExpression, destination: targetExpression)};";
        yield return $"{targetExpression}.Clear();";
        yield return "foreach (var __mappedItem in __mappedItems)";
        yield return "{";
        yield return $"    {targetExpression}.Add(__mappedItem.Key, __mappedItem.Value);";
        yield return "}";
    }

    private static string EmitDictionaryCreation(
        DictionaryMapping mapping,
        string sourceExpression,
        EmitContext context = EmitContext.MethodBody,
        string? destination = null)
    {
        if (!mapping.IsMaterializable)
        {
            throw new MappingGenerationException(
                $"Cannot materialize dictionary '{mapping.TargetType.FullName}'. " +
                "The target dictionary needs a public parameterless constructor and a public Add(key, value) method.",
                FusionMapperInterceptorGenerator.UnsupportedCollectionRule);
        }

        var entryParam = context == EmitContext.PathAware
            ? $"__entry_{mapping.TargetType.SafeIdentifier}"
            : "__item";

        var keyMapping = EmitValue(mapping.KeyMapping, $"{entryParam}.Key", context);
        var valueMapping = EmitValue(mapping.ValueMapping, $"{entryParam}.Value", context);

        var scope = mapping.TargetType.SafeIdentifier;
        var sourceParam = context == EmitContext.PathAware ? $"__dict_{scope}" : "__source";
        var resultLocal = context == EmitContext.PathAware ? $"__dictResult_{scope}" : "__result";

        var capacity = mapping.UseCapacityConstructor ? $"{sourceParam}.Count" : "";
        var extraType = "";
        var extraParam = "";
        var extraArg = "";
        if (destination is not null && mapping.IsStandardDictionary)
        {
            // Validate collisions with the destination's equality rules before clearing it.
            var type = mapping.MaterializedType.Runtime;
            extraType = $", {mapping.TargetType.Runtime}";
            extraParam = ", __destination";
            extraArg = $", {destination}";
            capacity = $"{(capacity.Length == 0 ? "0" : capacity)}, (__destination as {type})?.Comparer";
        }

        return
            $"((global::System.Func<{mapping.SourceType.Runtime}{extraType}, {mapping.TargetType.Runtime}>)(static ({sourceParam}{extraParam}) => {{ " +
            $"var {resultLocal} = new {mapping.MaterializedType.Runtime}({capacity}); " +
            $"foreach (var {entryParam} in {sourceParam}) {{ " +
            $"try {{ {resultLocal}.Add({keyMapping}, {valueMapping}); }} " +
            $"catch (global::System.Exception __ex) {{ throw Generated.DictionaryElementError({entryParam}.Key, __ex); }} " +
            $"}} " +
            $"return {resultLocal}; " +
            $"}}))({sourceExpression}{extraArg})";
    }

    private static IEnumerable<string> EmitCollectionMutationStatements(
        CollectionMapping mapping,
        string sourceExpression,
        string targetExpression)
    {
        if (mapping.Plan.Mutation == CollectionMutationKind.None)
        {
            yield break;
        }

        if (IsIdentityCollectionMapping(mapping) && mapping.TargetType.IsReference)
        {
            var element = mapping.ElementTypeName.Runtime;
            if (mapping.Plan.IsGenericList)
            {
                yield return $"Generated.ReplaceList({sourceExpression}, {targetExpression});";
                yield break;
            }

            yield return $"var __sourceItems = {sourceExpression};";
            yield return $"if (!global::System.Object.ReferenceEquals({targetExpression}, __sourceItems))";
            yield return "{";
            // A view or iterator can depend on the very list we are about to clear.
            yield return $"    global::System.Collections.Generic.IEnumerable<{mapping.ElementTypeName.Signature}> __snapshot = __sourceItems;";
            yield return $"    if (__snapshot.GetType() != typeof(global::System.Collections.Generic.List<{element}>) && __snapshot is not {element}[])";
            yield return "        __snapshot = global::System.Linq.Enumerable.ToList(__snapshot);";
            yield return $"    {targetExpression}.Clear();";

            if (mapping.Plan.Mutation == CollectionMutationKind.ClearAddRange)
            {
                yield return $"    {targetExpression}.AddRange(__snapshot);";
            }
            else
            {
                yield return "    foreach (var __item in __snapshot)";
                yield return "    {";
                yield return $"        {targetExpression}.Add(__item);";
                yield return "    }";
            }

            yield return "}";
            yield break;
        }

        var itemMapping = EmitValue(
            mapping.ElementMapping,
            "__item",
            EmitContext.MethodBody);

        // Материализация до Clear: сбой на элементе не должен оставить цель частично очищенной.
        if (itemMapping == "__item")
        {
            yield return
                $"var __mappedItems = global::System.Linq.Enumerable.ToList<{mapping.ElementTypeName.Runtime}>({sourceExpression});";
        }
        else
        {
            yield return
                $"var __mappedItems = Generated.MapList({sourceExpression}, " +
                $"new global::System.Func<{mapping.ElementMapping.SourceType.Runtime}, {mapping.ElementTypeName.Runtime}>" +
                $"(static __item => {itemMapping}));";
        }

        yield return $"{targetExpression}.Clear();";

        if (mapping.Plan.Mutation == CollectionMutationKind.ClearAddRange)
        {
            yield return $"{targetExpression}.AddRange(__mappedItems);";
        }
        else
        {
            yield return "foreach (var __mappedItem in __mappedItems)";
            yield return "{";
            yield return $"    {targetExpression}.Add(__mappedItem);";
            yield return "}";
        }
    }

    // ------------------------------------------------------------------
    // Expression lambda: ProjectionTo
    // ------------------------------------------------------------------
    internal static string EmitExpressionLambda(Mapping mapping, bool inline = false)
    {
        var body = EmitCore(mapping, "source", EmitContext.ExpressionTree);

        if (!inline && mapping is ObjectMapping { Constructor.IsPositionalRecord: true } record &&
            !record.CreationMembers.Any() && !mapping.SourceType.IsNullableByNullability)
        {
            // C# only populates NewExpression.Members for anonymous types. EF needs
            // the same association to translate predicates on positional records.
            var target = mapping.TargetType.Signature;
            var members = record.Constructor.Arguments.Select(p =>
                $"RecordMember(static ({target} value) => value.@{p.ParameterName})");
            return $"BindRecord<{mapping.SourceType.Signature}, {target}>(static source => {body}, {string.Join(", ", members)})";
        }

        if (mapping.SourceType.IsNullableByNullability && !IsNullableValueToNonNullableValue(mapping))
        {
            body = $"source == null ? {DefaultLiteral(mapping.TargetType)} : {body}";
        }

        return $"static source => {body}";
    }

    // ------------------------------------------------------------------
    // Core emitter
    // ------------------------------------------------------------------
    private static string EmitCore(
        Mapping mapping,
        string sourceExpression,
        EmitContext context)
    {
        return mapping switch
        {
            AssignMapping assignMapping =>
                EmitAssign(assignMapping, sourceExpression),

            UserConversionMapping userConversion =>
                context == EmitContext.ExpressionTree
                    ? throw new MappingGenerationException(
                        $"User-defined conversion '{userConversion.MethodFullName}' cannot be translated to SQL. " +
                        "Project() supports convention-based mappings only.",
                        FusionMapperInterceptorGenerator.IncompatibleMappingRule)
                    : $"{userConversion.MethodFullName}({sourceExpression})",

            ObjectMapping objectMapping =>
                context == EmitContext.PathAware
                    ? EmitObjectPathAware(objectMapping, sourceExpression)
                    : EmitObject(objectMapping, sourceExpression, context),

            CollectionMapping collectionMapping =>
                EmitCollection(collectionMapping, sourceExpression, context),

            DictionaryMapping dictionaryMapping =>
                context == EmitContext.ExpressionTree
                    ? throw new MappingGenerationException(
                        $"Dictionary mapping to '{dictionaryMapping.TargetType.FullName}' cannot be translated to SQL. " +
                        "Project() supports convention-based mappings only.",
                        FusionMapperInterceptorGenerator.IncompatibleMappingRule)
                    : EmitDictionaryCreation(dictionaryMapping, sourceExpression, context),

            AggregateMapping aggregateMapping =>
                EmitAggregate(aggregateMapping, sourceExpression, context),

            _ => throw new InvalidOperationException(
                $"Unsupported mapping type '{mapping.GetType().Name}'.")
        };
    }


    private static string EmitAssign(AssignMapping mapping, string sourceExpression)
    {
        return mapping.Kind switch
        {
            AssignmentKind.SameType => sourceExpression,

            AssignmentKind.ImplicitConversion => sourceExpression,

            AssignmentKind.ExplicitCast =>
                $"({mapping.TargetType.Runtime}){sourceExpression}",

            AssignmentKind.EnumToString =>
                mapping.SourceType.IsNullableValue
                    ? $"{sourceExpression}.Value.ToString()"
                    : $"{sourceExpression}.ToString()",

            AssignmentKind.StringToEnum =>
                mapping.TargetType.IsNullableValue
                    ? $"({mapping.TargetType.Runtime})Generated.ParseEnum<{mapping.TargetType.NullableUnderlyingRuntime}>({sourceExpression})"
                    : $"Generated.ParseEnum<{mapping.TargetType.Runtime}>({sourceExpression})",

            _ => throw new InvalidOperationException(
                $"Unsupported assignment kind '{mapping.Kind}'.")
        };
    }

    // ------------------------------------------------------------------
    // Object mapping
    // ------------------------------------------------------------------
    private static string EmitObject(
        ObjectMapping mapping,
        string sourceExpression,
        EmitContext context)
    {
        var arguments = mapping.Constructor.Arguments
            .Select(parameter => EmitConstructorArgument(parameter, sourceExpression, context));

        var bindings = mapping.CreationMembers
            .Select(member =>
                $"{member.TargetMemberName} = {EmitMemberBinding(member, sourceExpression, context)}");

        var argumentList = string.Join(", ", arguments);

        var initializer = bindings.Any()
            ? $" {{ {string.Join(", ", bindings)} }}"
            : string.Empty;

        return $"new {mapping.TargetType.Runtime}({argumentList}){initializer}";
    }

    // TryMap-граф: значения членов и аргументов конструктора выносятся в локальные переменные,
    // каждая со своим try/catch. Это даёт точный путь даже для init/required-членов и аргументов
    // конструктора (их нельзя обернуть по отдельности внутри инициализатора). Статическая лямбда
    // не захватывает переменные, поэтому делегат кешируется компилятором и аллокаций нет.
    private static string EmitObjectPathAware(ObjectMapping mapping, string sourceExpression)
    {
        var scope = mapping.TargetType.SafeIdentifier;
        var sourceParam = $"__src_{scope}";
        var sb = new StringBuilder();

        // Runtime-имена (без nullable-аннотаций): null-проверку источника делает EmitValue снаружи,
        // поэтому внутри IIFE параметр non-nullable и разыменование не даёт CS8602.
        sb.Append($"((global::System.Func<{mapping.SourceType.Runtime}, {mapping.TargetType.Runtime}>)(static ({sourceParam}) => {{ ");

        var arguments = new List<string>(mapping.Constructor.Arguments.Length);
        var index = 0;

        foreach (var parameter in mapping.Constructor.Arguments)
        {
            if (!parameter.IsMapped)
            {
                arguments.Add(DefaultLiteral(parameter.ParameterType));
                continue;
            }

            if (parameter.Source is null || parameter.Value is null)
            {
                throw new InvalidOperationException(
                    "Non-default constructor argument must have both source path and value mapping.");
            }

            var local = $"__v_{scope}_{index++}";

            AppendHoistedValue(
                sb,
                sourceParam,
                parameter.Source.Value,
                parameter.Value,
                parameter.ParameterType,
                parameter.ParameterName,
                local,
                requiresNullGuard: false);

            arguments.Add(local);
        }

        var bindings = new List<string>(mapping.CreationMembers.Length);

        foreach (var member in mapping.CreationMembers)
        {
            var local = $"__v_{scope}_{index++}";

            AppendHoistedValue(
                sb,
                sourceParam,
                member.Source,
                member.Value,
                member.Value.TargetType,
                member.TargetMemberName,
                local,
                member.RequiresNullGuard);

            bindings.Add($"{member.TargetMemberName} = {local}");
        }

        sb.Append($"return new {mapping.TargetType.Runtime}({string.Join(", ", arguments)})");

        if (bindings.Count > 0)
        {
            sb.Append($" {{ {string.Join(", ", bindings)} }}");
        }

        sb.Append($"; }}))({sourceExpression})");

        return sb.ToString();
    }

    private static void AppendHoistedValue(
        StringBuilder sb,
        string sourceParam,
        SourcePath path,
        Mapping value,
        TypeModel localType,
        string pathSegment,
        string localName,
        bool requiresNullGuard)
    {
        var wrapped = EmitPathValue(sourceParam, path, value, localType, EmitContext.PathAware);

        if (requiresNullGuard)
        {
            wrapped =
                $"({wrapped} ?? throw new global::System.InvalidOperationException(" +
                $"\"Cannot map null to non-nullable member '{pathSegment}'.\"))";
        }

        sb.Append($"{localType.Signature} {localName}; ");
        sb.Append($"try {{ {localName} = {wrapped}; }} ");
        sb.Append($"catch (global::System.Exception __ex) {{ throw global::FusionMapper.MappingException.AnnotatePath(\"{pathSegment}\", __ex); }} ");
    }


    private static string EmitConstructorArgument(
        ConstructorArgument parameter,
        string rootExpression,
        EmitContext context)
    {
        if (!parameter.IsMapped)
        {
            return DefaultLiteral(parameter.ParameterType);
        }

        if (parameter.Source is null || parameter.Value is null)
        {
            throw new InvalidOperationException(
                "Non-default constructor argument must have both source path and value mapping.");
        }

        return EmitPathValue(rootExpression, parameter.Source.Value, parameter.Value, parameter.ParameterType, context);
    }

    private static string EmitMemberBinding(
        MemberBinding binding,
        string rootExpression,
        EmitContext context)
    {
        var wrapped = EmitPathValue(rootExpression, binding.Source, binding.Value, binding.Value.TargetType, context);

        if (binding.RequiresNullGuard && context == EmitContext.MethodBody)
        {
            return
                $"({wrapped} ?? throw new global::System.InvalidOperationException(" +
                $"\"Cannot map null to non-nullable member '{binding.TargetMemberName}'.\"))";
        }

        return wrapped;
    }

    private static string EmitPathValue(
        string root, SourcePath path, Mapping mapping, TypeModel target, EmitContext context)
    {
        if (context == EmitContext.ExpressionTree)
        {
            var mapped = EmitValue(mapping, BuildAccessExpression(root, path), context);
            return WrapIntermediateNullChecks(root, path, target, mapped);
        }

        return EmitSegment(root, 0);

        string EmitSegment(string access, int start)
        {
            for (var i = start; i < path.Segments.Length; i++)
            {
                var segment = path.Segments[i];
                access += "." + segment.MemberName;
                if (i == path.Segments.Length - 1 || !segment.Type.IsNullableByNullability)
                {
                    continue;
                }

                // A switch arm scopes the temporary to this binding, even in an initializer.
                var local = "__path" + i.ToString(System.Globalization.CultureInfo.InvariantCulture);
                while (root.IndexOf(local, StringComparison.Ordinal) >= 0)
                {
                    local += "_";
                }
                var body = EmitSegment(local, i + 1);
                return $"({access} switch {{ null => {DefaultLiteral(target)}, var {local} => {body} }})";
            }

            return EmitValue(mapping, access, context);
        }
    }

    private static string EmitValue(
        Mapping mapping,
        string sourceExpression,
        EmitContext context)
    {
        var core = EmitCore(mapping, sourceExpression, context);

        if (!mapping.SourceType.IsNullableByNullability ||
            IsNullableValueToNonNullableValue(mapping))
        {
            return core;
        }

        if (mapping is AssignMapping
            {
                Kind: AssignmentKind.SameType or AssignmentKind.ImplicitConversion
            } &&
            mapping.TargetType.IsNullableByNullability)
        {
            return core;
        }

        return $"({sourceExpression} == null ? {DefaultLiteral(mapping.TargetType)} : {core})";
    }

    // ------------------------------------------------------------------
    // Collection mapping
    // ------------------------------------------------------------------
    private static string EmitCollection(
        CollectionMapping mapping,
        string sourceExpression,
        EmitContext context)
    {
        var kind = context == EmitContext.ExpressionTree
            ? mapping.Plan.ExpressionTreeCreation
            : mapping.Plan.MethodBodyCreation;

        // TryMap-граф: элементы должны нести путь [i]. Однотипные элементы не могут упасть
        // поэлементно, для них сохраняются bulk-стратегии без изменений.
        if (context == EmitContext.PathAware && !IsIdentityCollectionMapping(mapping))
        {
            return EmitCollectionPathAware(mapping, sourceExpression, kind);
        }

        // Sized-источник с преобразованием элементов: специализированный цикл в IIFE —
        // без делегата на элемент и без универсальных MapCollection/MapList.
        if (context == EmitContext.MethodBody &&
            kind is CollectionCreationKind.ArrayMapLoop or CollectionCreationKind.InlineCollectionMapLoop)
        {
            return EmitInlineCollectionLoop(mapping, sourceExpression, context);
        }

        var itemsExpression = EmitProjectedItems(mapping, sourceExpression, context);

        return kind switch
        {
            CollectionCreationKind.Array =>
                $"global::System.Linq.Enumerable.ToArray<{mapping.ElementTypeName.Runtime}>({itemsExpression})",

            CollectionCreationKind.List =>
                $"global::System.Linq.Enumerable.ToList<{mapping.ElementTypeName.Runtime}>({itemsExpression})",

            CollectionCreationKind.CollectionExpression =>
                $"[.. {itemsExpression}]",

            CollectionCreationKind.CopyToArray =>
                $"Generated.CopyCollection({sourceExpression})",

            CollectionCreationKind.CollectionMapLoop =>
                EmitCollectionMapLoop(mapping, sourceExpression, context),

            CollectionCreationKind.ListMapLoop =>
                EmitListMapLoop(mapping, sourceExpression, context),

            CollectionCreationKind.EnumerableConstructor =>
                $"new {mapping.TargetType.Runtime}({itemsExpression})",

            CollectionCreationKind.AddRangeClosure =>
                EmitAddRangeClosure(mapping, sourceExpression, context),

            CollectionCreationKind.AddLoopClosure =>
                EmitAddLoopClosure(mapping, sourceExpression, context),

            CollectionCreationKind.Unsupported =>
                throw new MappingGenerationException(
                    $"Cannot materialize collection '{mapping.TargetType.FullName}'.",
                    FusionMapperInterceptorGenerator.UnsupportedCollectionRule),

            _ => throw new InvalidOperationException()
        };
    }

    private static string EmitCollectionPathAware(
        CollectionMapping mapping,
        string sourceExpression,
        CollectionCreationKind kind)
    {
        switch (kind)
        {
            // Точноразмерный цикл сохраняет оптимальную аллокацию, добавляется только try/catch.
            case CollectionCreationKind.ArrayMapLoop:
                return EmitArrayMapLoop(mapping, sourceExpression, EmitContext.PathAware);

            case CollectionCreationKind.CollectionMapLoop:
                return EmitCollectionMapLoop(mapping, sourceExpression, EmitContext.PathAware);

            case CollectionCreationKind.InlineCollectionMapLoop:
                return mapping.InlineDestination == CollectionInlineDestination.List
                    ? EmitListMapLoop(mapping, sourceExpression, EmitContext.PathAware)
                    : EmitCollectionMapLoop(mapping, sourceExpression, EmitContext.PathAware);

            case CollectionCreationKind.ListMapLoop:
                return EmitListMapLoop(mapping, sourceExpression, EmitContext.PathAware);

            case CollectionCreationKind.Unsupported:
                throw new MappingGenerationException(
                    $"Cannot materialize collection '{mapping.TargetType.FullName}'.",
                    FusionMapperInterceptorGenerator.UnsupportedCollectionRule);

            default:
                {
                    // Остальные стратегии (collection expression, ctor, AddRange, Add) не умеют
                    // оборачивать элементы: материализуем через MapList (оборачивает всегда),
                    // затем собираем цель той же стратегией.
                    var scope = mapping.TargetType.SafeIdentifier;
                    var sourceParam = $"__source_{scope}";
                    var itemsLocal = $"__items_{scope}";

                    // Имена локалов скоупятся по типу цели: вложенные лямбды не должны затенять
                    // имена внешних (CS0136), например коллекция коллекций с Add-материализацией.
                    var resultLocal = $"__result_{scope}";
                    var mappedLocal = $"__mapped_{scope}";

                    var construction = kind switch
                    {
                        CollectionCreationKind.EnumerableConstructor =>
                            $"return new {mapping.TargetType.Runtime}({itemsLocal});",

                        CollectionCreationKind.AddRangeClosure =>
                            $"var {resultLocal} = new {mapping.TargetType.Runtime}(); " +
                            $"{resultLocal}.AddRange({itemsLocal}); return {resultLocal};",

                        CollectionCreationKind.AddLoopClosure =>
                            $"var {resultLocal} = new {mapping.TargetType.Runtime}(); " +
                            $"foreach (var {mappedLocal} in {itemsLocal}) {{ {resultLocal}.Add({mappedLocal}); }} return {resultLocal};",

                        _ => $"return [.. {itemsLocal}];"
                    };

                    return
                        $"((global::System.Func<{mapping.SourceType.Runtime}, {mapping.TargetType.Runtime}>)(static ({sourceParam}) => {{ " +
                        $"var {itemsLocal} = {EmitListMapLoop(mapping, sourceParam, EmitContext.PathAware)}; " +
                        $"{construction} " +
                        $"}}))({sourceExpression})";
                }
        }
    }

    private static string EmitProjectedItems(
    CollectionMapping mapping,
    string sourceExpression,
    EmitContext context)
    {
        var itemMapping = EmitValue(
            mapping.ElementMapping,
            "__item",
            context);

        return itemMapping == "__item"
            ? sourceExpression
            : $"global::System.Linq.Enumerable.Select({sourceExpression}, static __item => {itemMapping})";
    }

    // Массивы с несовпадающими типами элементов: точноразмерный целевой массив
    // и цикл прямо в IIFE — без Select-итератора и делегатного вызова на элемент.
    private static string EmitArrayMapLoop(
    CollectionMapping mapping,
    string sourceExpression,
    EmitContext context)
    {
        var pathAware = context == EmitContext.PathAware;

        // Имена скоупятся по типу цели: массив массивов даёт вложенные лямбды, а затенение
        // имён внешней лямбды запрещено (CS0136).
        var scope = mapping.TargetType.SafeIdentifier;
        var itemParam = $"__item_{mapping.ElementTypeName.SafeIdentifier}";
        var itemMapping = EmitValue(mapping.ElementMapping, itemParam, context);

        var collectionParam = $"__collection_{scope}";
        var destinationLocal = $"__destination_{scope}";
        var indexLocal = $"__i_{scope}";

        var assignment = pathAware
            ? $"try {{ {destinationLocal}[{indexLocal}] = {itemMapping}; }} " +
              $"catch (global::System.Exception __ex) {{ throw Generated.ElementError({indexLocal}, __ex); }}"
            : $"{destinationLocal}[{indexLocal}] = {itemMapping};";

        return
            $"((global::System.Func<{mapping.SourceType.Runtime}, {mapping.TargetType.Runtime}>)(static ({collectionParam}) => {{ " +
            $"var {destinationLocal} = {ArrayCreationWithLength(mapping.TargetType, $"{collectionParam}.Length")}; " +
            $"for (var {indexLocal} = 0; {indexLocal} < {collectionParam}.Length; {indexLocal}++) {{ " +
            $"var {itemParam} = {collectionParam}[{indexLocal}]; " +
            $"{assignment} " +
            $"}} " +
            $"return {destinationLocal}; " +
            $"}}))({sourceExpression})";
    }

    // Размер должен попасть в первую пару скобок типа цели: для jagged-массивов
    // new X[][n] невалиден, корректно new X[n][].
    private static string ArrayCreationWithLength(TypeModel targetType, string lengthExpression)
    {
        return ArrayCreationWithLength(targetType.Runtime, lengthExpression);
    }

    private static string ArrayCreationWithLength(string runtime, string lengthExpression)
    {
        var firstBracket = runtime.IndexOf('[');

        return firstBracket < 0
            ? $"new {runtime}[{lengthExpression}]"
            : $"new {runtime[..firstBracket]}[{lengthExpression}]{runtime[(firstBracket + 2)..]}";
    }

    private static string EmitCollectionMapLoop(
    CollectionMapping mapping,
    string sourceExpression,
    EmitContext context)
    {
        var pathAware = context == EmitContext.PathAware;
        var itemParam = pathAware ? $"__item_{mapping.ElementTypeName.SafeIdentifier}" : "__item";
        var itemMapping = EmitValue(mapping.ElementMapping, itemParam, context);

        // Явно типизированный делегат сохраняет контекст целевого типа для лямбды:
        // неявные элементные конверсии (int -> long и т.п.), которые раньше обеспечивало
        // присваивание в collection expression, иначе теряются и лямбда выводится
        // с типом источника.
        var helper = pathAware ? "MapCollectionWithPaths" : "MapCollection";

        return
            $"Generated.{helper}({sourceExpression}, " +
            $"new global::System.Func<{mapping.ElementMapping.SourceType.Runtime}, {mapping.ElementTypeName.Runtime}>" +
            $"(static {itemParam} => {itemMapping}))";
    }

    // Sized-источник с преобразованием элементов: специализированный цикл прямо в IIFE —
    // без делегата на элемент и без вызова универсальных MapCollection/MapList. Цель:
    // точноразмерный T[] (массивы, read-only интерфейсы) или List<T> с предвыделением.
    // IIFE-обёртка измеренно не хуже отдельного статического хелпера: JIT девиртуализует
    // Invoke кешированной статической лямбды. Имена локалов скоупятся по типу цели/элемента,
    // как в EmitArrayMapLoop (вложенные лямбды, CS0136).
    private static string EmitInlineCollectionLoop(
    CollectionMapping mapping,
    string sourceExpression,
    EmitContext context)
    {
        var scope = mapping.TargetType.SafeIdentifier;
        var elementRuntime = mapping.ElementTypeName.Runtime;
        var itemParam = $"__item_{mapping.ElementTypeName.SafeIdentifier}";
        var itemMapping = EmitValue(mapping.ElementMapping, itemParam, context);

        var collectionParam = $"__collection_{scope}";
        var destinationLocal = $"__destination_{scope}";
        var indexLocal = $"__i_{scope}";

        var isList = mapping.InlineDestination == CollectionInlineDestination.List;
        var destinationRuntime = isList
            ? $"global::System.Collections.Generic.List<{elementRuntime}>"
            : elementRuntime + "[]";

        // Размер — прямо source.Count/source.Length в условии цикла: JIT узнаёт паттерн
        // и элиминирует bounds-checks индексатора; hoisting в локал ломает паттерн (замерено).
        var sizeAccess = mapping.SourceShape == CollectionSourceShape.Array
            ? $"{collectionParam}.Length"
            : $"{collectionParam}.Count";

        var creation = isList
            ? $"new global::System.Collections.Generic.List<{elementRuntime}>({sizeAccess})"
            : ArrayCreationWithLength(elementRuntime + "[]", sizeAccess);

        var store = isList
            ? $"{destinationLocal}.Add({itemMapping});"
            : $"{destinationLocal}[{indexLocal}] = {itemMapping};";

        string body;
        if (mapping.SourceShape is CollectionSourceShape.Array or CollectionSourceShape.Indexed)
        {
            body =
                $"var {destinationLocal} = {creation}; " +
                $"for (var {indexLocal} = 0; {indexLocal} < {sizeAccess}; {indexLocal}++) {{ " +
                $"var {itemParam} = {collectionParam}[{indexLocal}]; " +
                $"{store} " +
                $"}} " +
                $"return {destinationLocal};";
        }
        else
        {
            body =
                $"var {destinationLocal} = {creation}; " +
                $"var {indexLocal} = 0; " +
                $"foreach (var {itemParam} in {collectionParam}) {{ " +
                $"{store} " +
                $"{indexLocal}++; " +
                $"}} " +
                $"return {destinationLocal};";
        }

        return
            $"((global::System.Func<{mapping.SourceType.Runtime}, {destinationRuntime}>)" +
            $"(static ({collectionParam}) => {{ {body} }}))({sourceExpression})";
    }

    // Явно типизированный делегат — как в EmitCollectionMapLoop: сохраняет контекст
    // целевого типа для неявных элементных конверсий внутри лямбды.
    // MapList оборачивает каждый элемент в [i] на всех путях, включая unknown-size.
    private static string EmitListMapLoop(
        CollectionMapping mapping,
        string sourceExpression,
        EmitContext context)
    {
        var itemParam = context == EmitContext.PathAware
            ? $"__item_{mapping.ElementTypeName.SafeIdentifier}"
            : "__item";
        var itemMapping = EmitValue(mapping.ElementMapping, itemParam, context);

        return
            $"Generated.MapList({sourceExpression}, " +
            $"new global::System.Func<{mapping.ElementMapping.SourceType.Runtime}, {mapping.ElementTypeName.Runtime}>" +
            $"(static {itemParam} => {itemMapping}))";
    }

    private static string EmitAddRangeClosure(
    CollectionMapping mapping,
    string sourceExpression,
    EmitContext context)
    {
        var itemsExpression = EmitProjectedItems(mapping, "__source", context);

        return
            $"((global::System.Func<{mapping.SourceType.Runtime}, {mapping.TargetType.Runtime}>)" +
            $"(static (__source) => {{ " +
            $"var __mappedItems = global::System.Linq.Enumerable.ToList<{mapping.ElementTypeName.Runtime}>({itemsExpression}); " +
            $"var __result = new {mapping.TargetType.Runtime}(); " +
            $"__result.AddRange(__mappedItems); " +
            $"return __result; " +
            $"}}))({sourceExpression})";
    }


    private static string EmitAddLoopClosure(
    CollectionMapping mapping,
    string sourceExpression,
    EmitContext context)
    {
        var itemMapping = EmitValue(
            mapping.ElementMapping,
            "__item",
            context);

        var addStatement = itemMapping == "__item"
            ? "__result.Add(__item);"
            : $"__result.Add({itemMapping});";

        return
            $"((global::System.Func<{mapping.SourceType.Runtime}, {mapping.TargetType.Runtime}>)" +
            $"(static (__source) => {{ " +
            $"var __result = new {mapping.TargetType.Runtime}(); " +
            $"foreach (var __item in __source) {{ {addStatement} }} " +
            $"return __result; " +
            $"}}))({sourceExpression})";
    }


    private static string EmitAggregate(
        AggregateMapping mapping,
        string sourceExpression,
        EmitContext context)
    {
        var sequence = sourceExpression;

        if (mapping.Kind is AggregateKind.First
                or AggregateKind.Last
                or AggregateKind.FirstOrDefault
                or AggregateKind.LastOrDefault &&
            mapping.Predicate is { } predicate1)
        {
            sequence = EmitWhere(sequence, predicate1);
        }

        if (mapping.Kind is not (AggregateKind.Any or AggregateKind.All) &&
            mapping.Projection is { } projection)
        {
            sequence = EmitSelect(sequence, projection, context);
        }

        var result = mapping.Kind switch
        {
            AggregateKind.Count when mapping.UseCountProperty &&
                                     mapping.Projection is null &&
                                     mapping.Predicate is null =>
                $"{sequence}.Count",

            AggregateKind.Count =>
                $"global::System.Linq.Enumerable.Count({sequence})",

            AggregateKind.Any when mapping.Predicate is { } predicate2 =>
                $"global::System.Linq.Enumerable.Any({sequence}, static __item => {EmitPredicateBody(predicate2)})",

            AggregateKind.Any =>
                $"global::System.Linq.Enumerable.Any({sequence})",

            AggregateKind.All when mapping.Predicate is { } predicate3 =>
                $"global::System.Linq.Enumerable.All({sequence}, static __item => {EmitPredicateBody(predicate3)})",

            AggregateKind.All =>
                $"global::System.Linq.Enumerable.All({sequence}, static __item => __item)",

            AggregateKind.Sum =>
                $"global::System.Linq.Enumerable.Sum({sequence})",

            AggregateKind.Average =>
                $"global::System.Linq.Enumerable.Average({sequence})",

            AggregateKind.Max =>
                $"global::System.Linq.Enumerable.Max({sequence})",

            AggregateKind.Min =>
                $"global::System.Linq.Enumerable.Min({sequence})",

            AggregateKind.First =>
                $"global::System.Linq.Enumerable.First({sequence})",

            AggregateKind.Last =>
                $"global::System.Linq.Enumerable.Last({sequence})",

            AggregateKind.FirstOrDefault =>
                $"global::System.Linq.Enumerable.FirstOrDefault({sequence})",

            AggregateKind.LastOrDefault =>
                $"global::System.Linq.Enumerable.LastOrDefault({sequence})",

            _ => throw new InvalidOperationException(
                $"Unsupported aggregate kind '{mapping.Kind}'.")
        };

        if (mapping.RequiresNullForgiving)
        {
            // The target member is a non-nullable reference, so an empty collection
            // must fail the mapping instead of silently assigning null.
            // In expression trees a throw cannot be used (EF cannot translate it),
            // so keep the previous null-forgiving behavior there.
            result = context == EmitContext.MethodBody
                ? $"({result} ?? throw new global::System.InvalidOperationException(\"Collection aggregate produced null for a non-nullable target member.\"))"
                : $"({result})!";
        }

        if (mapping.ResultMapping is null)
        {
            return result;
        }

        return EmitCore(mapping.ResultMapping, result, context);
    }

    private static string EmitPredicateBody(AggregatePredicate predicate)
    {
        var body = BuildAccessExpression("__item", predicate.Path);

        return WrapIntermediateNullChecks(
            "__item",
            predicate.Path,
            "false",
            body);
    }

    private static string EmitWhere(string sequence, AggregatePredicate predicate)
    {
        var body = EmitPredicateBody(predicate);

        return $"global::System.Linq.Enumerable.Where({sequence}, static __item => {body})";
    }

    private static string EmitSelect(
    string sequence,
    AggregateProjection projection,
    EmitContext context)
    {
        var body = projection.Path is { } path
            ? EmitPathValue("__item", path, projection.Mapping, projection.Mapping.TargetType, context)
            : EmitValue(projection.Mapping, "__item", context);

        if (body == "__item")
        {
            return sequence;
        }

        return $"global::System.Linq.Enumerable.Select({sequence}, static __item => {body})";
    }

    private static bool IsIdentityCollectionMapping(CollectionMapping mapping)
    {
        return mapping.ElementMapping is AssignMapping
        {
            Kind: AssignmentKind.SameType
        };
    }

    // ------------------------------------------------------------------
    // Source path helpers
    // ------------------------------------------------------------------
    private static string BuildAccessExpression(string rootExpression, SourcePath path, bool nullConditional = false)
    {
        var sb = new StringBuilder(rootExpression);

        var checkOwner = false;
        foreach (var segment in path.Segments)
        {
            sb.Append(checkOwner ? "?." : ".").Append(segment.MemberName);
            checkOwner = nullConditional && segment.Type.IsNullableByNullability;
        }

        return sb.ToString();
    }

    private static string BuildPrefix(
        string rootExpression,
        SourcePath path,
        int index)
    {
        var sb = new StringBuilder(rootExpression);

        for (var i = 0; i <= index; i++)
        {
            sb.Append('.').Append(path.Segments[i].MemberName);
        }

        return sb.ToString();
    }

    private static string WrapIntermediateNullChecks(
        string rootExpression,
        SourcePath path,
        TypeModel targetType,
        string mappedExpression)
    {
        return WrapIntermediateNullChecks(
            rootExpression,
            path,
            DefaultLiteral(targetType),
            mappedExpression);
    }

    private static string WrapIntermediateNullChecks(
    string rootExpression,
    SourcePath path,
    string defaultLiteral,
    string mappedExpression)
    {
        var result = mappedExpression;
        var segments = path.Segments;

        for (var i = segments.Length - 2; i >= 0; i--)
        {
            var segment = segments[i];

            if (!segment.Type.IsNullableByNullability)
            {
                continue;
            }

            var prefix = BuildPrefix(rootExpression, path, i);

            result = $"({prefix} == null ? {defaultLiteral} : {result})";
        }

        return result;
    }

    // ------------------------------------------------------------------
    // Nullability / type helpers
    // ------------------------------------------------------------------
    private static string DefaultLiteral(TypeModel target)
    {
        if (target.IsNullableValue)
        {
            if (target.NullableUnderlyingRuntime is null)
            {
                return $"default({target.Signature})";
            }

            return $"new global::System.Nullable<{target.NullableUnderlyingRuntime}>()";
        }

        // Generated files are compiled with "#nullable enable", so a bare "default" for a
        // reference type (including an oblivious one from a Nullable-disabled consumer)
        // is typed as maybe-null and triggers CS8603/CS8604/CS8620 downstream.
        return target.IsReference ? "default!" : "default";
    }


    private static bool IsNullableValueToNonNullableValue(Mapping mapping)
    {
        return mapping.SourceType.IsNullableValue
            && mapping.TargetType.IsValueType
            && !mapping.TargetType.IsNullableValue;
    }
}
