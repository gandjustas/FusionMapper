using System.Collections.Immutable;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using Microsoft.CodeAnalysis.Text;

namespace FusionMapper.SourceGenerator;

[Generator(LanguageNames.CSharp)]
public sealed class FusionMapperInterceptorGenerator : IIncrementalGenerator
{

    static readonly ConditionalWeakTable<Compilation, MappingBuilder> cache = new();

    public const string FusionSourceType = "FusionSource";
    public const string FusionTrySourceType = "FusionTrySource";
    public const string FusionProjectionType = "FusionProjection";
    public static readonly DiagnosticDescriptor IncompatibleMappingRule = new(
        id: "FMAP001",
        title: "Cannot generate mapping",
        messageFormat: "Cannot generate mapping from '{0}' to '{1}': {2}",
        category: "FusionMapper",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor UnsupportedInExpressionTree = new(
        id: "FMAP002",
        title: "Unsupported mapping inside expression tree",
        messageFormat: "Unsupported {0} inside expression tree",
        category: "FusionMapper",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor AnonymousSourceRule = new(
        id: "FMAP003",
        title: "Cannot generate mapper for anonymous source",
        messageFormat: "Cannot generate an mapper because the source type is anonymous",
        category: "FusionMapper",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor AccessorFieldNotResolvedRule = new(
        id: "FMAP004",
        title: "FusionMapper cannot resolve backing field",
        messageFormat: "Cannot resolve backing field for '{0}'. Using fallback field name '{1}'.",
        category: "FusionMapper",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor UnmappedTargetMembersRule = new(
        id: "FMAP005",
        title: "Target members have no matching source members",
        messageFormat:
            "The following members of '{0}' have no matching source members and will keep their default values: {1}. " +
            "Rename the members, mark them with [FusionMapperIgnore], " +
            "or set <FusionMapperSuppressUnmappedWarnings>true</FusionMapperSuppressUnmappedWarnings> to suppress.",
        category: "FusionMapper",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor NoMatchingMembersRule = new(
        id: "FMAP006",
        title: "No source members match the target",
        messageFormat: "Cannot generate mapping from '{0}' to '{1}': {2}",
        category: "FusionMapper",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor RecursiveMappingRule = new(
        id: "FMAP007",
        title: "Recursive mapping",
        messageFormat: "Cannot generate mapping from '{0}' to '{1}': {2}",
        category: "FusionMapper",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor UnsupportedCollectionRule = new(
        id: "FMAP008",
        title: "Cannot materialize target collection",
        messageFormat: "Cannot generate mapping from '{0}' to '{1}': {2}",
        category: "FusionMapper",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor NoSuitableConstructorRule = new(
        id: "FMAP009",
        title: "No suitable constructor or required members are not mapped",
        messageFormat: "Cannot generate mapping from '{0}' to '{1}': {2}",
        category: "FusionMapper",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor UnsupportedExistingTargetRule = new(
        id: "FMAP010",
        title: "Mapping into an existing instance is not supported",
        messageFormat: "Cannot generate mapping from '{0}' to '{1}': {2}",
        category: "FusionMapper",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor UnresolvedExplicitSourcePathRule = new(
        id: "FMAP011",
        title: "Explicit source path cannot be resolved",
        messageFormat: "Cannot generate mapping from '{0}' to '{1}': {2}",
        category: "FusionMapper",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    private const int MaxListedUnmappedMembers = 10;

    private const string IncompatibleMappingRuleId = "FMAP001";
    private const string UnsupportedInExpressionTreeRuleId = "FMAP002";
    private const string UnmappedTargetMembersRuleId = "FMAP005";


    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var candidates = context.SyntaxProvider
            .CreateSyntaxProvider(IsCandidate, Transform)
            .Where(static c => c.HasValue)
            .Select(static (c, _) => c!.Value)
            .WithTrackingName(TrackingNames.RawCandidates);

        // Report all diagnostics
        var anonymousLocations = candidates
            .SelectMany(static (c, _) => c.Diagnostics.AsImmutableArray());

        var csharpSufficient = context.CompilationProvider
            .Select((x, _) => x is CSharpCompilation { LanguageVersion: LanguageVersion.Default or >= LanguageVersion.CSharp12 })
            .WithTrackingName(TrackingNames.CSharpVersion);

        IncrementalValueProvider<int> targetFrameworkProvider = context.AnalyzerConfigOptionsProvider
            .Select((options, _) =>
            {
                // The TFM may have no dot separator ("net472", "net8") or no numeric
                // major part at all ("netstandard2.0"), so parse defensively.
                if (options.GlobalOptions.TryGetValue("build_property.TargetFramework", out var tfm))
                {
                    var versionPart = tfm.StartsWith("net", StringComparison.Ordinal) ? tfm[3..] : tfm;
                    var majorSeparator = versionPart.IndexOf('.');
                    var majorPart = majorSeparator >= 0 ? versionPart[..majorSeparator] : versionPart;

                    if (int.TryParse(majorPart, NumberStyles.Integer, CultureInfo.InvariantCulture, out var version))
                    {
                        return version;
                    }
                }

                return 8;
            })
            .WithTrackingName(TrackingNames.DotnetVersion);

        var interceptionEnabledSetting = context.AnalyzerConfigOptionsProvider
            .Select((x, _) =>
                x.GlobalOptions.TryGetValue("build_property.EnableFusionMapperInterceptor", out var enableSwitch)
                && !enableSwitch.Equals("false", StringComparison.Ordinal))
            .WithTrackingName(TrackingNames.InterceptorsIsEnabled);

        var interceptionEnabled = interceptionEnabledSetting
                .Combine(csharpSufficient)
                .Combine(targetFrameworkProvider)
                .Select((t, _) => t.Left.Left && t.Left.Right && t.Right >= 9);

        var unmappedWarningsSuppressed = context.AnalyzerConfigOptionsProvider
            .Select(static (options, _) =>
                options.GlobalOptions.TryGetValue("build_property.FusionMapperSuppressUnmappedWarnings", out var value)
                && value.Equals("true", StringComparison.OrdinalIgnoreCase))
            .WithTrackingName(TrackingNames.UnmappedWarningsSuppressed);

        context.RegisterImplementationSourceOutput(anonymousLocations.Combine(interceptionEnabled).Combine(unmappedWarningsSuppressed), static (spc, input) =>
        {
            var ((diagnostic, interceptorsActive), suppressed) = input;

            if (suppressed && diagnostic.Descriptor.Id == UnmappedTargetMembersRuleId)
            {
                return;
            }

            var effectiveSeverity = interceptorsActive ||
                diagnostic.Descriptor.Id is not (
                    IncompatibleMappingRuleId or
                    UnsupportedInExpressionTreeRuleId or
                    "FMAP006" or "FMAP007" or "FMAP008" or "FMAP009" or "FMAP010" or "FMAP011")
                    ? default(DiagnosticSeverity?)
                    : DiagnosticSeverity.Warning;

            var messageArgs = diagnostic.MessageArgs.AsImmutableArray().OfType<object>().ToArray();

            ImmutableDictionary<string, string?>? properties = null;
            var reportedProperties = diagnostic.Properties.AsImmutableArray();
            if (!reportedProperties.IsDefaultOrEmpty && reportedProperties.Length > 0)
            {
                var builder = ImmutableDictionary.CreateBuilder<string, string?>(StringComparer.Ordinal);
                foreach (var property in reportedProperties)
                {
                    builder[property.Key] = property.Value;
                }

                properties = builder.ToImmutable();
            }

            var reported = effectiveSeverity is { } severity
                ? Diagnostic.Create(diagnostic.Descriptor, diagnostic.Location, severity,
                    additionalLocations: null, properties: properties, messageArgs)
                : Diagnostic.Create(diagnostic.Descriptor, diagnostic.Location,
                    additionalLocations: null, properties: properties, messageArgs);

            spc.ReportDiagnostic(reported);
        });

        var emitMappingReport = context.AnalyzerConfigOptionsProvider
            .Select(static (options, _) =>
                options.GlobalOptions.TryGetValue("build_property.FusionMapperEmitMappingReport", out var value)
                && value.Equals("true", StringComparison.OrdinalIgnoreCase))
            .WithTrackingName(TrackingNames.EmitMappingReport);

        var mapped = candidates
            .Where(static c => c.Source is { IsAnonymous: false } && c.Target is { IsAnonymous: false } && c.MappingCode.HasValue)
            .Select(static (c, _) => new Mapped(c.Kind, c.Source!, c.Target!, c.MappingCode!.Value))
            .Collect()
            .WithTrackingName(TrackingNames.Mapped);

        context.RegisterImplementationSourceOutput(mapped.Combine(csharpSufficient), static (spc, input) =>
        {
            var (candidates, csharpSufficient) = input;
            if (!csharpSufficient) return;
            if (candidates.Length == 0) return;

            var source = SourceEmitter.EmitMappers([.. candidates.Distinct()]);
            spc.AddSource("FusionMapper.g.cs", SourceText.From(source, Encoding.UTF8));

        });

        // Opt-in манифест для CI-аудита: какие пары сгенерированы и какие члены остались unmapped.
        // Комментарий-only файл — без API surface и без runtime-стоимости.
        context.RegisterImplementationSourceOutput(
            mapped.Combine(anonymousLocations.Collect()).Combine(emitMappingReport),
            static (spc, input) =>
            {
                var ((pairs, diagnostics), enabled) = input;
                if (!enabled || pairs.Length == 0) return;

                spc.AddSource(
                    "FusionMapper.MappingReport.g.cs",
                    SourceText.From(SourceEmitter.EmitMappingReport(pairs, diagnostics), Encoding.UTF8));
            });

        var initialized = candidates
            .Where(static c => c.Source is { IsAnonymous: false } && c.Target is { IsAnonymous: false } && c.MappingCode.HasValue)
            .Select(static (c, _) => new Initialized(c.Kind, c.Source!, c.Target!, c.IsInsideExpressionTree))
            .Collect()
            .WithTrackingName(TrackingNames.Initialized);

        context.RegisterImplementationSourceOutput(initialized.Combine(csharpSufficient).Combine(targetFrameworkProvider), static (spc, input) =>
        {
            var ((candidates, csharpSufficient), dotnetVersion) = input;
            if (!csharpSufficient) return;
            if (candidates.Length == 0) return;

            var initalizerSource = SourceEmitter.EmitInitializer(candidates, dotnetVersion);
            spc.AddSource("FusionMapper.Initializer.g.cs", SourceText.From(initalizerSource, Encoding.UTF8));

        });

        var interceptable = candidates
            .Where(static c => c.Source is { IsAnonymous: false } && c.Target is { IsAnonymous: false } && c.Interceptable is not null && !c.IsInsideExpressionTree)
            .Select(static (c, _) => new Interceptable(c.Kind, c.Source!, c.Target!, c.Interceptable!))
            .Collect()
            .WithTrackingName(TrackingNames.Intercepted);


        var accessorFields =
            context.CompilationProvider
            .Select(static (compilation, ct) => FusionAccessorMetadata.Resolve(compilation))
            .WithTrackingName(TrackingNames.AccessorFields);


        context.RegisterImplementationSourceOutput(interceptable.Combine(interceptionEnabled).Combine(accessorFields),
        static (spc, input) =>
        {
            var ((candidates, enabled), fields) = input;
            if (!enabled) return;
            if (candidates.Length == 0) return;

            if (!fields.SourceValueFieldResolved)
            {
                spc.ReportDiagnostic(Diagnostic.Create(
                    AccessorFieldNotResolvedRule,
                    Location.None,
                    "FusionMapper.FusionSource<T>",
                    fields.SourceValueField));
            }

            if (!fields.ProjectionValueFieldResolved)
            {
                spc.ReportDiagnostic(Diagnostic.Create(
                    AccessorFieldNotResolvedRule,
                    Location.None,
                    "FusionMapper.FusionProjection<T>",
                    fields.ProjectionValueField));
            }

            if (!fields.TrySourceValueFieldResolved)
            {
                spc.ReportDiagnostic(Diagnostic.Create(
                    AccessorFieldNotResolvedRule,
                    Location.None,
                    "FusionMapper.FusionTrySource<T>",
                    fields.TrySourceValueField));
            }

            var interceptorStore = SourceEmitter.EmitInterceptors(candidates, fields);
            spc.AddSource("FusionMapper.Interceptors.g.cs", SourceText.From(interceptorStore, Encoding.UTF8));
        });
    }

    private static bool IsCandidate(SyntaxNode node, CancellationToken ct) =>
        node is InvocationExpressionSyntax
        {
            ArgumentList.Arguments.Count: <= 1,
            Expression: MemberAccessExpressionSyntax
            {                
                Name.Identifier.Value: "To",
            }
        };

    private static RawCandidate? Transform(GeneratorSyntaxContext ctx, CancellationToken ct)
    {
        if (ctx.Node is not InvocationExpressionSyntax
            {
                Expression: MemberAccessExpressionSyntax
                {
                    Name.Identifier.ValueText: "To"
                }
            } invocation)
        {
            return null;
        }

        if (invocation.ArgumentList.Arguments.Count > 1)
        {
            return null;
        }

        if (ctx.SemanticModel.GetSymbolInfo(invocation, ct).Symbol is not IMethodSymbol method)
        {
            return null;
        }

        if (method.Name != "To")
        {
            return null;
        }

        if (method.TypeArguments.Length != 1)
        {
            return null;
        }

        if (method.ContainingType is not INamedTypeSymbol containingType)
        {
            return null;
        }

        if (containingType.TypeArguments.Length != 1)
        {
            return null;
        }

        if (containingType.Name is not (
            FusionSourceType or
            FusionTrySourceType or
            FusionProjectionType))
        {
            return null;
        }

        if (!IsFusionMapperNamespace(containingType.ContainingNamespace))
        {
            return null;
        }

        CallKind kind;
        if (containingType.Name == FusionSourceType)
        {
            if (method.Parameters.Length == 0)
            {
                kind = CallKind.SourceTo;
            }
            else if (method.Parameters.Length == 1)
            {
                kind = CallKind.SourceToExisting;
            }
            else
            {
                return null;
            }
        }
        else if (containingType.Name == FusionTrySourceType)
        {
            if (method.Parameters.Length != 0)
            {
                return null;
            }

            kind = CallKind.TrySourceTo;
        }
        else if (containingType.Name == FusionProjectionType)
        {
            kind = CallKind.ProjectionTo;
        }
        else
        {
            return null;
        }


        var sourceType = containingType.TypeArguments[0];
        var targetType = method.TypeArguments[0];

        if (IsUnsupported(sourceType) || IsUnsupported(targetType))
            return null;

        var location = ctx.Node.GetLocation();
        var isInsideExpresionTree = IsInsideExpressionTree(ctx.SemanticModel, invocation, ct);
        if (sourceType.IsAnonymousType || targetType.IsAnonymousType)
        {
            return new RawCandidate(
                kind, isInsideExpresionTree,
                null, null, null, null,
                ImmutableArray.Create(new GeneratorDiagnostic(AnonymousSourceRule, location))
            );
        }

        List<GeneratorDiagnostic> diagnostics = [];
        if (isInsideExpresionTree)
        {
            if (kind == CallKind.SourceToExisting)
            {
                diagnostics.Add(new(
                    UnsupportedInExpressionTree,
                    location,
                    $"Map<{sourceType.ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat)}>().To<{targetType.ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat)}>(existing)"));
            }
            else if (kind == CallKind.TrySourceTo)
            {
                diagnostics.Add(new(
                    UnsupportedInExpressionTree,
                    location,
                    $"TryMap().To<{targetType.ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat)}>()"));
            }
            else
            {
                kind = CallKind.ProjectionTo;
            }
        }



        var builder = cache.GetValue(ctx.SemanticModel.Compilation, key => new MappingBuilder(key));
        Mapping? mapping = null;
        EquatableArray<string>? code = null;
        try
        {
            mapping = builder.Build(sourceType, targetType);
            code = MappingEmitter.Emit(kind, mapping).ToImmutableArray();
        }
        catch (MappingGenerationException ex)
        {
            var properties = new List<DiagnosticProperty>(ex.Properties)
            {
                new(DiagnosticProperties.SourceType, sourceType.ToDisplayString(CodeFixDisplayFormat.Type)),
                new(DiagnosticProperties.TargetType, targetType.ToDisplayString(CodeFixDisplayFormat.Type))
            };

            diagnostics.Add(new GeneratorDiagnostic(
                ex.Descriptor,
                location,
                sourceType.ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat),
                targetType.ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat),
                ex.Message).WithProperties([.. properties]));
        }

        if (mapping is ObjectMapping { UnmappedMemberNames.Length: > 0 } objectMapping)
        {
            // Подсказываем ближайшего source-кандидата: чаще всего это опечатка или другой регистр,
            // и тогда [FusionMapperProperty] решает проблему без переименования.
            var sourceNames = builder.GetReadableMemberNames(sourceType);
            var described = objectMapping.UnmappedMemberNames.Select(name =>
            {
                var closest = MemberNameSimilarity.RankClosest(name, sourceNames, 1).FirstOrDefault();
                return closest is { Length: > 0 } &&
                    MemberNameSimilarity.Distance(name, closest) <= Math.Max(2, name.Length / 3)
                    ? $"{name} (closest: {closest})"
                    : name;
            });

            // Сообщение ограничиваем: на большом DTO список иначе нечитаем. В свойствах остаётся
            // полный перечень, поэтому фикс покрывает все члены, а не только показанные.
            var shown = described.Take(MaxListedUnmappedMembers).ToList();
            var listed = objectMapping.UnmappedMemberNames.Length > MaxListedUnmappedMembers
                ? string.Join(", ", shown) + $", … and {objectMapping.UnmappedMemberNames.Length - MaxListedUnmappedMembers} more"
                : string.Join(", ", shown);

            diagnostics.Add(new GeneratorDiagnostic(
                UnmappedTargetMembersRule,
                location,
                targetType.ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat),
                listed)
                .WithProperties(
                    new(DiagnosticProperties.TargetType, targetType.ToDisplayString(CodeFixDisplayFormat.Type)),
                    new(DiagnosticProperties.UnmappedMembers, string.Join(",", objectMapping.UnmappedMemberNames))));
        }

        var interceptLocation = isInsideExpresionTree
            ? null
            : ctx.SemanticModel.GetInterceptableLocation(invocation, ct);
        return new RawCandidate(
            kind, isInsideExpresionTree,
            mapping?.SourceType, mapping?.TargetType,
            interceptLocation,
            code, diagnostics.ToImmutableArray()
            );

    }

    private static bool IsFusionMapperNamespace(INamespaceSymbol? ns)
    {
        return ns is
        {
            Name: "FusionMapper",
            ContainingNamespace.IsGlobalNamespace: true
        };
    }


    private static bool IsUnsupported(ITypeSymbol type)
    {
        if (type.TypeKind is TypeKind.Error or TypeKind.Dynamic or TypeKind.Pointer or TypeKind.FunctionPointer or TypeKind.TypeParameter)
            return true;

        if (type.IsRefLikeType)
            return true;

        if (type.IsTupleType)
            return true;

        if (type.SpecialType == SpecialType.System_Void)
            return true;


        return false;
    }

    private static bool IsInsideExpressionTree(
        SemanticModel model,
        SyntaxNode node,
        CancellationToken ct)
    {
        var maybeInside = false;

        for (var current = node.Parent; current is not null; current = current.Parent)
        {
            if (current is AnonymousFunctionExpressionSyntax or QueryExpressionSyntax)
            {
                maybeInside = true;
                break;
            }

            if (current is MemberDeclarationSyntax or AccessorDeclarationSyntax or AttributeSyntax)
            {
                return false;
            }
        }

        if (!maybeInside)
        {
            return false;
        }

        var insideQueryBodyClause = false;

        for (var current = node.Parent; current is not null; current = current.Parent)
        {
            if (current is QueryBodySyntax)
            {
                insideQueryBodyClause = true;
            }

            if (current is AnonymousFunctionExpressionSyntax lambda)
            {
                var convertedType = model.GetTypeInfo(lambda, ct).ConvertedType;

                if (IsExpressionOfT(convertedType))
                {
                    return true;
                }
            }

            if (current is QueryExpressionSyntax query && insideQueryBodyClause)
            {
                var typeInfo = model.GetTypeInfo(query, ct);

                if (IsQueryable(typeInfo.Type) || IsQueryable(typeInfo.ConvertedType))
                {
                    return true;
                }
            }

            if (current is MemberDeclarationSyntax or AccessorDeclarationSyntax or AttributeSyntax)
            {
                break;
            }
        }

        return false;
    }

    private static bool IsExpressionOfT(ITypeSymbol? type) =>
        type is INamedTypeSymbol
        {
            IsGenericType: true,
            ConstructedFrom: { } cf
        } && cf.ToDisplayString() == "System.Linq.Expressions.Expression<TDelegate>";


    private static bool IsQueryable(ITypeSymbol? type) =>
        type is INamedTypeSymbol t
        && (IsGenericQueryable(t)
            || t.AllInterfaces.Any(IsGenericQueryable));

    private static bool IsGenericQueryable(INamedTypeSymbol type) =>
        type is
        {
            IsGenericType: true,
            ConstructedFrom: { } cf
        } && cf.ToDisplayString() == "System.Linq.IQueryable<T>";

}