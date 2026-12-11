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

    private const string HelpLinkBase = "https://github.com/gandjustas/FusionMapper/blob/main/docs/diagnostics.md#";

    public static readonly DiagnosticDescriptor IncompatibleMappingRule = new(
        id: "FMAP001",
        title: "Cannot generate mapping",
        messageFormat: "Cannot generate mapping from '{0}' to '{1}': {2}",
        category: "FusionMapper",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        helpLinkUri: HelpLinkBase + "fmap001");

    public static readonly DiagnosticDescriptor UnsupportedInExpressionTree = new(
        id: "FMAP002",
        title: "Unsupported mapping inside expression tree",
        messageFormat: "Unsupported {0} inside expression tree",
        category: "FusionMapper",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        helpLinkUri: HelpLinkBase + "fmap002");

    public static readonly DiagnosticDescriptor AnonymousSourceRule = new(
        id: "FMAP003",
        title: "Cannot generate mapper for anonymous source",
        messageFormat: "Cannot generate an mapper because the source type is anonymous",
        category: "FusionMapper",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: HelpLinkBase + "fmap003");

    private static readonly DiagnosticDescriptor AccessorFieldNotResolvedRule = new(
        id: "FMAP004",
        title: "FusionMapper cannot resolve backing field",
        messageFormat: "Cannot resolve backing field for '{0}'. Using fallback field name '{1}'.",
        category: "FusionMapper",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: HelpLinkBase + "fmap004");

    public static readonly DiagnosticDescriptor UnmappedTargetMembersRule = new(
        id: "FMAP005",
        title: "Target members have no matching source members",
        messageFormat:
            "The following members of '{0}' have no matching source members and will keep their default values: {1}. " +
            "Rename the members, mark them with [FusionMapperIgnore], " +
            "or set <FusionMapperSuppressUnmappedWarnings>true</FusionMapperSuppressUnmappedWarnings> to suppress.",
        category: "FusionMapper",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: HelpLinkBase + "fmap005");

    public static readonly DiagnosticDescriptor NoMatchingMembersRule = new(
        id: "FMAP006",
        title: "No source members match the target",
        messageFormat: "Cannot generate mapping from '{0}' to '{1}': {2}",
        category: "FusionMapper",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        helpLinkUri: HelpLinkBase + "fmap006");

    public static readonly DiagnosticDescriptor RecursiveMappingRule = new(
        id: "FMAP007",
        title: "Recursive mapping",
        messageFormat: "Cannot generate mapping from '{0}' to '{1}': {2}",
        category: "FusionMapper",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        helpLinkUri: HelpLinkBase + "fmap007");

    public static readonly DiagnosticDescriptor UnsupportedCollectionRule = new(
        id: "FMAP008",
        title: "Cannot materialize target collection",
        messageFormat: "Cannot generate mapping from '{0}' to '{1}': {2}",
        category: "FusionMapper",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        helpLinkUri: HelpLinkBase + "fmap008");

    public static readonly DiagnosticDescriptor NoSuitableConstructorRule = new(
        id: "FMAP009",
        title: "No suitable constructor or required members are not mapped",
        messageFormat: "Cannot generate mapping from '{0}' to '{1}': {2}",
        category: "FusionMapper",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        helpLinkUri: HelpLinkBase + "fmap009");

    public static readonly DiagnosticDescriptor UnsupportedExistingTargetRule = new(
        id: "FMAP010",
        title: "Mapping into an existing instance is not supported",
        messageFormat: "Cannot generate mapping from '{0}' to '{1}': {2}",
        category: "FusionMapper",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        helpLinkUri: HelpLinkBase + "fmap010");

    public static readonly DiagnosticDescriptor UnresolvedExplicitSourcePathRule = new(
        id: "FMAP011",
        title: "Explicit source path cannot be resolved",
        messageFormat: "Cannot generate mapping from '{0}' to '{1}': {2}",
        category: "FusionMapper",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        helpLinkUri: HelpLinkBase + "fmap011");

    public static readonly DiagnosticDescriptor InvalidConversionSignatureRule = new(
        id: "FMAP012",
        title: "Conversion method is ignored",
        messageFormat: "Conversion method '{0}' is ignored: {1}",
        category: "FusionMapper",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: HelpLinkBase + "fmap012");

    public static readonly DiagnosticDescriptor DuplicateConversionRule = new(
        id: "FMAP013",
        title: "Duplicate user-defined conversions",
        messageFormat: "Duplicate [FusionMapperConversion] for '{0}' -> '{1}': '{2}' is used (lexicographically first full name)",
        category: "FusionMapper",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: HelpLinkBase + "fmap013");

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

        var unmappedTreatedAsError = context.AnalyzerConfigOptionsProvider
            .Select(static (options, _) =>
                options.GlobalOptions.TryGetValue("build_property.FusionMapperTreatUnmappedAsError", out var value)
                && value.Equals("true", StringComparison.OrdinalIgnoreCase))
            .WithTrackingName(TrackingNames.UnmappedTreatedAsError);

        context.RegisterImplementationSourceOutput(
            anonymousLocations.Combine(interceptionEnabled).Combine(unmappedWarningsSuppressed).Combine(unmappedTreatedAsError)
                .Combine(context.CompilationProvider),
            static (spc, input) =>
        {
            var ((((diagnostic, interceptorsActive), suppressed), treatUnmappedAsError), compilation) = input;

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

            // Strict mode: FMAP005 валит сборку. Suppression имеет приоритет (ранний return выше).
            if (treatUnmappedAsError && diagnostic.Descriptor.Id == UnmappedTargetMembersRuleId)
            {
                effectiveSeverity = DiagnosticSeverity.Error;
            }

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
                ? Diagnostic.Create(diagnostic.Descriptor, diagnostic.Location?.ToLocation(compilation), severity,
                    additionalLocations: null, properties: properties, messageArgs)
                : Diagnostic.Create(diagnostic.Descriptor, diagnostic.Location?.ToLocation(compilation),
                    additionalLocations: null, properties: properties, messageArgs);

            spc.ReportDiagnostic(reported);
        });

        var emitMappingReport = context.AnalyzerConfigOptionsProvider
            .Select(static (options, _) =>
                options.GlobalOptions.TryGetValue("build_property.FusionMapperEmitMappingReport", out var value)
                && value.Equals("true", StringComparison.OrdinalIgnoreCase))
            .WithTrackingName(TrackingNames.EmitMappingReport);

        var mappingReportFormat = context.AnalyzerConfigOptionsProvider
            .Select(static (options, _) =>
                options.GlobalOptions.TryGetValue("build_property.FusionMapperMappingReportFormat", out var value)
                    ? value.ToLowerInvariant() switch
                    {
                        "json" => MappingReportFormat.Json,
                        "markdown" => MappingReportFormat.Markdown,
                        _ => MappingReportFormat.Comment
                    }
                    : MappingReportFormat.Comment)
            .WithTrackingName(TrackingNames.MappingReportFormat);

        var mapped = candidates
            .Where(static c => c.Source is { IsAnonymous: false } && c.Target is { IsAnonymous: false } && c.MappingCode.HasValue)
            .Select(static (c, _) => new Mapped(c.Kind, c.Source!, c.Target!, c.MappingCode!.Value, c.Members))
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

        // Opt-in манифест для CI-аудита: какие пары сгенерированы, per-member таблица
        // и какие члены остались unmapped. Формат: comment (default), json, markdown.
        context.RegisterImplementationSourceOutput(
            mapped.Combine(anonymousLocations.Collect()).Combine(emitMappingReport).Combine(mappingReportFormat),
            static (spc, input) =>
            {
                var (((pairs, diagnostics), enabled), format) = input;
                if (!enabled || pairs.Length == 0) return;

                var (hintName, text) = SourceEmitter.EmitMappingReport(pairs, diagnostics, format);
                spc.AddSource(hintName, SourceText.From(text, Encoding.UTF8));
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

        // Opt-in eager-валидация runtime-fallback пар на старте: вместо падения на первом
        // вызове в рантайме ModuleInitializer собирает все несгенерированные пары сразу
        // и агрегирует ошибки. Имеет смысл только когда интерцепторы выключены (иначе
        // несгенерированные пары — ошибки сборки).
        var validateAtStartup = context.AnalyzerConfigOptionsProvider
            .Select(static (options, _) =>
                options.GlobalOptions.TryGetValue("build_property.FusionMapperValidateAtStartup", out var value)
                && value.Equals("true", StringComparison.OrdinalIgnoreCase))
            .WithTrackingName(TrackingNames.ValidateAtStartup);

        var failedPairs = candidates
            .Where(static c => c.Failed is not null)
            .Select(static (c, _) => c.Failed!.Value)
            .Collect()
            .WithTrackingName(TrackingNames.FailedPairs);

        context.RegisterImplementationSourceOutput(
            failedPairs.Combine(validateAtStartup).Combine(interceptionEnabled).Combine(csharpSufficient),
            static (spc, input) =>
            {
                var (((pairs, enabled), interceptorsActive), csharpSufficient) = input;
                if (!enabled || interceptorsActive || !csharpSufficient || pairs.Length == 0) return;

                var source = SourceEmitter.EmitStartupValidation([.. pairs.Distinct()]);
                spc.AddSource("FusionMapper.Validation.g.cs", SourceText.From(source, Encoding.UTF8));
            });

        // FMAP012/FMAP013: валидность [FusionMapperConversion]-методов проверяется независимо
        // от call sites — пользователь получает feedback, даже если пара нигде не маппится.
        var conversionMethods = context.SyntaxProvider
            .CreateSyntaxProvider(
                static (node, _) => node is MethodDeclarationSyntax { AttributeLists.Count: > 0 },
                static (ctx, ct) => TransformConversion(ctx, ct))
            .Where(static c => c is not null)
            .Select(static (c, _) => c!.Value)
            .WithTrackingName(TrackingNames.ConversionMethods);

        context.RegisterImplementationSourceOutput(
            conversionMethods.Collect().Combine(context.CompilationProvider),
            static (spc, input) => ReportConversionDiagnostics(spc, input.Item1, input.Item2));
    }

    private static void ReportConversionDiagnostics(
        SourceProductionContext spc,
        ImmutableArray<ConversionMethod> methods,
        Compilation compilation)
    {
        foreach (var method in methods)
        {
            if (method.InvalidReason is { } reason)
            {
                spc.ReportDiagnostic(Diagnostic.Create(
                    InvalidConversionSignatureRule, method.Location?.ToLocation(compilation), method.MethodFullName, reason));
            }
        }

        foreach (var group in methods
            .Where(static m => m.InvalidReason is null)
            .GroupBy(static m => (m.SourceType, m.TargetType)))
        {
            // Части partial-метода — один метод: GetDeclaredSymbol возвращает один символ
            // для обеих частей, и без дедупа метод считался бы дубликатом самого себя.
            var duplicates = group
                .GroupBy(static m => m.MethodFullName, StringComparer.Ordinal)
                .Select(static g => g.First())
                .ToArray();
            if (duplicates.Length < 2)
            {
                continue;
            }

            // Победитель определяется так же, как в ScanUserConversions:
            // лексикографически первое полное имя (ordinal).
            var winner = duplicates.OrderBy(static m => m.MethodFullName, StringComparer.Ordinal).First();

            foreach (var method in duplicates)
            {
                spc.ReportDiagnostic(Diagnostic.Create(
                    DuplicateConversionRule, method.Location?.ToLocation(compilation),
                    group.Key.SourceType, group.Key.TargetType, winner.MethodFullName));
            }
        }
    }

    private static bool CanBuildMapping(MappingBuilder builder, ITypeSymbol source, ITypeSymbol target)
    {
        try
        {
            builder.Build(source, target);
            return true;
        }
        catch (MappingGenerationException)
        {
            return false;
        }
    }

    private static ConversionMethod? TransformConversion(GeneratorSyntaxContext ctx, CancellationToken ct)
    {
        if (ctx.Node is not MethodDeclarationSyntax declaration)
        {
            return null;
        }

        if (ctx.SemanticModel.GetDeclaredSymbol(declaration, ct) is not IMethodSymbol method)
        {
            return null;
        }

        if (!method.GetAttributes().Any(static a =>
                a.AttributeClass?.ToDisplayString() == "FusionMapper.FusionMapperConversionAttribute"))
        {
            return null;
        }

        var location = EquatableLocation.FromLocation(declaration.Identifier.GetLocation());
        var fullName = MappingBuilder.GetMethodFullName(method);

        if (ConversionSignature.Validate(method) is { } reason)
        {
            return new ConversionMethod(fullName, "", "", reason, location);
        }

        return new ConversionMethod(
            fullName,
            method.Parameters[0].Type.ToDisplayString(CodeFixDisplayFormat.Type),
            method.ReturnType.ToDisplayString(CodeFixDisplayFormat.Type),
            null,
            location);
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
                ImmutableArray.Create(new GeneratorDiagnostic(AnonymousSourceRule, location)),
                ImmutableArray<MappedMember>.Empty,
                null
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
        FailedPair? failed = null;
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

            failed = new FailedPair(kind, TypeModel.Create(sourceType), TypeModel.Create(targetType));
        }

        if (mapping is ObjectMapping { UnmappedMemberNames.Length: > 0 } objectMapping)
        {
            // Подсказываем ближайшего source-кандидата: чаще всего это опечатка или другой регистр,
            // и тогда [FusionMapperProperty] решает проблему без переименования.
            var sourceMembers = builder.GetReadableMembersWithType(sourceType);
            var sourceNames = sourceMembers.Select(static m => m.Name).ToArray();
            var targetNamedType = targetType as INamedTypeSymbol;

            var described = new List<string>();
            var suggestions = new List<string>();
            foreach (var name in objectMapping.UnmappedMemberNames)
            {
                var closest = MemberNameSimilarity.RankClosest(name, sourceNames, 1).FirstOrDefault();
                if (closest is not { Length: > 0 } ||
                    MemberNameSimilarity.Distance(name, closest) > Math.Max(2, name.Length / 3))
                {
                    described.Add(name);
                    continue;
                }

                described.Add($"{name} (closest: {closest})");

                // Фикс не должен превращать FMAP005 в FMAP001: подсказка попадает в свойства
                // только если тип кандидата действительно маппится в тип члена.
                if (targetNamedType is not null &&
                    builder.GetTargetMemberType(targetNamedType, name) is { } targetMemberType &&
                    CanBuildMapping(builder, sourceMembers.First(m => m.Name == closest).Type, targetMemberType))
                {
                    suggestions.Add($"{name}:{closest}");
                }
            }

            // Сообщение ограничиваем: на большом DTO список иначе нечитаем. В свойствах остаётся
            // полный перечень, поэтому фикс покрывает все члены, а не только показанные.
            var shown = described.Take(MaxListedUnmappedMembers).ToList();
            var listed = objectMapping.UnmappedMemberNames.Length > MaxListedUnmappedMembers
                ? string.Join(", ", shown) + $", … and {objectMapping.UnmappedMemberNames.Length - MaxListedUnmappedMembers} more"
                : string.Join(", ", shown);

            var properties = new List<DiagnosticProperty>
            {
                new(DiagnosticProperties.TargetType, targetType.ToDisplayString(CodeFixDisplayFormat.Type)),
                new(DiagnosticProperties.UnmappedMembers, string.Join(",", objectMapping.UnmappedMemberNames))
            };

            if (suggestions.Count > 0)
            {
                properties.Add(new(DiagnosticProperties.UnmappedMemberSuggestions, string.Join(",", suggestions)));
            }

            diagnostics.Add(new GeneratorDiagnostic(
                UnmappedTargetMembersRule,
                location,
                targetType.ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat),
                listed)
                .WithProperties([.. properties]));
        }

        var interceptLocation = isInsideExpresionTree
            ? null
            : ctx.SemanticModel.GetInterceptableLocation(invocation, ct);
        return new RawCandidate(
            kind, isInsideExpresionTree,
            mapping?.SourceType, mapping?.TargetType,
            interceptLocation,
            code, diagnostics.ToImmutableArray(),
            DescribeMembers(kind, mapping),
            failed
            );

    }

    // Per-member таблица для mapping report. SourceTo/TryMap/проекция описываются creation-семантикой
    // (аргументы конструктора + creation-члены); SourceToExisting — mutation-семантикой assigner'а:
    // Members с MutationKind != Skip, без аргументов конструктора (они не выполняются).
    private static EquatableArray<MappedMember> DescribeMembers(CallKind kind, Mapping? mapping)
    {
        if (mapping is not ObjectMapping objectMapping)
        {
            return ImmutableArray<MappedMember>.Empty;
        }

        var members = new List<MappedMember>();

        if (kind == CallKind.SourceToExisting)
        {
            foreach (var binding in objectMapping.Members)
            {
                if (binding.MutationKind == MemberMutationKind.Skip)
                {
                    continue;
                }

                members.Add(new MappedMember(
                    binding.TargetMemberName, FormatPath(binding.Source), DescribeVia(binding.Value)));
            }

            return members.ToImmutableArray();
        }

        foreach (var argument in objectMapping.Constructor.Arguments)
        {
            if (argument is { IsMapped: true, Source: { } source })
            {
                members.Add(new MappedMember(
                    $".ctor({argument.ParameterName})", FormatPath(source), DescribeVia(argument.Value)));
            }
        }

        foreach (var binding in objectMapping.CreationMembers)
        {
            members.Add(new MappedMember(
                binding.TargetMemberName, FormatPath(binding.Source), DescribeVia(binding.Value)));
        }

        return members.ToImmutableArray();
    }

    private static string FormatPath(SourcePath path) =>
        string.Join(".", path.Segments.Select(static segment => segment.MemberName));

    private static string? DescribeVia(Mapping? mapping) => mapping switch
    {
        UserConversionMapping conversion => conversion.MethodFullName,
        CollectionMapping => "collection",
        DictionaryMapping => "dictionary",
        AggregateMapping aggregate => aggregate.Kind.ToString(),
        AssignMapping { Kind: not AssignmentKind.SameType } assign => assign.Kind.ToString(),
        _ => null
    };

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