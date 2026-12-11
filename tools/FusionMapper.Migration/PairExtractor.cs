using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace FusionMapper.Migration;

public static class PairExtractor
{
    public static async Task<List<MapPair>> ExtractAsync(Solution solution, MigrationConfig config, Func<Project, bool>? projectFilter = null)
    {
        var pairs = new List<MapPair>();
        foreach (var project in solution.Projects)
        {
            if (projectFilter is not null && !projectFilter(project))
                continue;
            var compilation = await project.GetCompilationAsync();
            if (compilation is null)
                continue;
            var api = AutoMapperApi.Resolve(compilation);
            if (api is null)
                continue;

            foreach (var tree in compilation.SyntaxTrees)
            {
                var root = await tree.GetRootAsync();
                var model = compilation.GetSemanticModel(tree);
                foreach (var cls in root.DescendantNodes().OfType<ClassDeclarationSyntax>())
                {
                    var symbol = model.GetDeclaredSymbol(cls) as INamedTypeSymbol;
                    if (symbol is null || !api.DerivesFromProfile(symbol))
                        continue;
                    ExtractFromClass(cls, model, project, api, config, pairs);
                }
            }
        }
        ResolveIncludeBase(pairs);
        return pairs;
    }

    private static void ExtractFromClass(ClassDeclarationSyntax cls, SemanticModel model, Project project, AutoMapperApi api, MigrationConfig config, List<MapPair> pairs)
    {
        foreach (var invocation in cls.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            if (invocation.Expression is not GenericNameSyntax { TypeArgumentList.Arguments.Count: 2 } generic)
                continue;
            var method = model.GetSymbolInfo(invocation).Symbol as IMethodSymbol;
            if (method is null || api.ClassifyFluentCall(method) != FluentCallKind.CreateMap)
                continue;

            var sourceType = model.GetTypeInfo(generic.TypeArgumentList.Arguments[0]).Type as INamedTypeSymbol;
            var targetType = model.GetTypeInfo(generic.TypeArgumentList.Arguments[1]).Type as INamedTypeSymbol;
            var line = invocation.GetLocation().GetLineSpan().StartLinePosition.Line + 1;

            var pair = new MapPair
            {
                SourceType = sourceType is null ? "?" : TypeNames.Of(sourceType),
                TargetType = targetType is null ? "?" : TypeNames.Of(targetType),
                ProjectName = project.Name,
                FilePath = invocation.SyntaxTree.FilePath,
                Line = line,
                ProfileName = cls.Identifier.Text,
                SourceSymbol = sourceType,
                TargetSymbol = targetType,
                ProfileSyntax = cls,
                CreateMapSyntax = invocation,
            };

            if (sourceType is null || targetType is null)
                pair.Flags.Add("unresolved-types");
            if (sourceType is { TypeKind: TypeKind.TypeParameter } || targetType is { TypeKind: TypeKind.TypeParameter })
                pair.Flags.Add("generic-type-parameter");

            var current = TopOfChain(invocation) as InvocationExpressionSyntax;
            while (current is not null)
            {
                if (current != invocation)
                    ParseChainCall(current, pair, model, api, config);
                current = current.Expression is MemberAccessExpressionSyntax ma && ma.Expression is InvocationExpressionSyntax prev
                    ? prev
                    : null;
            }

            pairs.Add(pair);
        }
    }

    public static void ResolveIncludeBase(List<MapPair> pairs)
    {
        for (var pass = 0; pass < 5; pass++)
        {
            var changed = false;
            foreach (var pair in pairs.Where(p => p.IncludeBaseSource is not null && p.Flags.Any(f => f.StartsWith("IncludeBase", StringComparison.Ordinal))))
            {
                var basePair = pairs.FirstOrDefault(p => p.SourceType == pair.IncludeBaseSource && p.TargetType == pair.IncludeBaseTarget);
                if (basePair is null || basePair.Flags.Any(f => f.StartsWith("IncludeBase", StringComparison.Ordinal)))
                    continue;
                var merged = new List<MemberConfig>(basePair.Configs);
                foreach (var cfg in pair.Configs)
                {
                    merged.RemoveAll(c => string.Equals(c.MemberName, cfg.MemberName, StringComparison.OrdinalIgnoreCase));
                    merged.Add(cfg);
                }
                pair.Configs = merged;
                pair.Whitelist |= basePair.Whitelist;
                pair.NullSkipAll |= basePair.NullSkipAll;
                pair.Flags.RemoveAll(f => f.StartsWith("IncludeBase", StringComparison.Ordinal));
                changed = true;
            }
            if (!changed)
                break;
        }
    }

    private static SyntaxNode TopOfChain(SyntaxNode node)
    {
        var current = node;
        while (current.Parent is MemberAccessExpressionSyntax ma && ma.Expression == current)
            current = ma;
        while (current.Parent is InvocationExpressionSyntax inv && inv.Expression == current)
        {
            current = inv;
            while (current.Parent is MemberAccessExpressionSyntax ma2 && ma2.Expression == current)
                current = ma2;
        }
        return current;
    }

    private static void ParseChainCall(InvocationExpressionSyntax call, MapPair pair, SemanticModel model, AutoMapperApi api, MigrationConfig config)
    {
        var method = model.GetSymbolInfo(call).Symbol as IMethodSymbol;
        if (method is null)
            return;
        var kind = api.ClassifyFluentCall(method);

        switch (kind)
        {
            case FluentCallKind.ForMember:
            case FluentCallKind.ForPath:
                ParseForMember(call, pair, model, api, kind == FluentCallKind.ForPath);
                break;
            case FluentCallKind.ForAllOtherMembers:
                if (IsLambdaCalling(call, model, api, MemberOptionKind.Ignore))
                    pair.Whitelist = true;
                else
                    pair.Flags.Add($"ForAllOtherMembers:{ArgCode(call)}");
                break;
            case FluentCallKind.ForAllMembers:
                if (IsNullSkipCondition(call, model, api))
                    pair.NullSkipAll = true;
                else
                    pair.Flags.Add($"ForAllMembers:{ArgCode(call)}");
                break;
            case FluentCallKind.ReverseMap:
                pair.Flags.Add("ReverseMap");
                break;
            case FluentCallKind.IgnoreInaccessible:
                break;
            case FluentCallKind.IncludeBase:
                if (call.Expression is MemberAccessExpressionSyntax { Name: GenericNameSyntax { TypeArgumentList.Arguments.Count: 2 } ibGen })
                {
                    var ibSource = model.GetTypeInfo(ibGen.TypeArgumentList.Arguments[0]).Type as INamedTypeSymbol;
                    var ibTarget = model.GetTypeInfo(ibGen.TypeArgumentList.Arguments[1]).Type as INamedTypeSymbol;
                    if (ibSource is not null && ibTarget is not null)
                    {
                        pair.IncludeBaseSource = TypeNames.Of(ibSource);
                        pair.IncludeBaseTarget = TypeNames.Of(ibTarget);
                    }
                }
                pair.Flags.Add($"IncludeBase:{ArgCode(call)}");
                break;
            case FluentCallKind.AfterMap:
            case FluentCallKind.BeforeMap:
            case FluentCallKind.ConstructUsing:
            case FluentCallKind.ConvertUsing:
            case FluentCallKind.Include:
            case FluentCallKind.As:
            case FluentCallKind.MaxDepth:
            case FluentCallKind.PreserveReferences:
            case FluentCallKind.DisableConstructorMapping:
                pair.Flags.Add($"{kind}:{ArgCode(call)}");
                break;
            case FluentCallKind.Extension:
                ApplyExtension(call, pair, method, model, api, config);
                break;
            case FluentCallKind.CreateMap:
                break;
            default:
                pair.Flags.Add($"unknown-call:{method.Name}");
                break;
        }
    }

    private static void ApplyExtension(InvocationExpressionSyntax call, MapPair pair, IMethodSymbol method, SemanticModel model, AutoMapperApi api, MigrationConfig config)
    {
        var fullName = $"{method.ContainingType.ToDisplayString(TypeNames.Format)}.{method.Name}";
        var handler = config.Extensions.FirstOrDefault(h =>
            string.Equals(h.Method, fullName, StringComparison.Ordinal)
            || string.Equals(h.Method, method.Name, StringComparison.Ordinal));

        if (handler is not null)
        {
            switch (handler.Effect)
            {
                case ExtensionEffect.IgnoreMembers:
                    foreach (var m in handler.Members)
                        pair.Configs.Add(new MemberConfig { MemberName = m, Kind = ConfigKind.Ignore });
                    return;
                case ExtensionEffect.Whitelist:
                    pair.Whitelist = true;
                    return;
                case ExtensionEffect.NullSkipAll:
                    pair.NullSkipAll = true;
                    return;
                case ExtensionEffect.NoOp:
                    return;
                default:
                    pair.Flags.Add($"extension:{method.Name}");
                    return;
            }
        }

        // Auto-analysis: inspect the extension body syntactically for ForMember(...Ignore()) / whitelist patterns.
        var analyzed = AnalyzeExtensionBody(method);
        if (analyzed is not null)
        {
            if (analyzed.Value.Whitelist)
                pair.Whitelist = true;
            foreach (var m in analyzed.Value.IgnoredMembers)
                pair.Configs.Add(new MemberConfig { MemberName = m, Kind = ConfigKind.Ignore });
            return;
        }

        pair.Flags.Add($"extension:{method.Name}");
    }

    private static (List<string> IgnoredMembers, bool Whitelist)? AnalyzeExtensionBody(IMethodSymbol method)
    {
        var original = method.ReducedFrom ?? method;
        foreach (var reference in original.DeclaringSyntaxReferences)
        {
            if (reference.GetSyntax() is not MethodDeclarationSyntax decl || decl.Body is null)
                continue;
            var ignored = new List<string>();
            var whitelist = false;
            foreach (var inv in decl.Body.DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                var name = inv.Expression switch
                {
                    MemberAccessExpressionSyntax ma => ma.Name.Identifier.Text,
                    IdentifierNameSyntax id => id.Identifier.Text,
                    _ => null,
                };
                if (name == "ForAllOtherMembers" && inv.ArgumentList.Arguments.Count == 1
                    && GetLambdaBodyInvocation(inv.ArgumentList.Arguments[0].Expression) is { Expression: MemberAccessExpressionSyntax { Name.Identifier.Text: "Ignore" } })
                    whitelist = true;
                if (name == "ForMember" && inv.ArgumentList.Arguments.Count >= 2)
                {
                    var member = ExtractDestMemberName(inv.ArgumentList.Arguments[0].Expression);
                    var opt = GetLambdaBodyInvocation(inv.ArgumentList.Arguments[1].Expression);
                    if (member is not null && opt is { Expression: MemberAccessExpressionSyntax { Name.Identifier.Text: "Ignore" }, ArgumentList.Arguments.Count: 0 })
                        ignored.Add(member);
                }
            }
            if (ignored.Count > 0 || whitelist)
                return (ignored, whitelist);
        }
        return null;
    }

    private static void ParseForMember(InvocationExpressionSyntax call, MapPair pair, SemanticModel model, AutoMapperApi api, bool forPath)
    {
        var args = call.ArgumentList.Arguments;
        if (args.Count < 2)
        {
            pair.Flags.Add($"ForMember-arity:{call}");
            return;
        }

        var destMember = ExtractDestMemberName(args[0].Expression);
        if (destMember is null)
        {
            pair.Flags.Add($"ForMember-dest-unparsed:{args[0]}");
            return;
        }
        if (forPath && destMember.Contains('.'))
        {
            pair.Flags.Add($"ForPath:{destMember}");
            return;
        }

        var optLambda = args[1].Expression;
        var optCall = GetLambdaBodyInvocation(optLambda);
        var optMethod = optCall is not null ? model.GetSymbolInfo(optCall).Symbol as IMethodSymbol : null;
        var optKind = optMethod is not null ? api.ClassifyMemberOption(optMethod) : MemberOptionKind.OtherApi;

        switch (optKind)
        {
            case MemberOptionKind.Ignore when optCall!.ArgumentList.Arguments.Count == 0:
                pair.Configs.Add(new MemberConfig { MemberName = destMember, Kind = ConfigKind.Ignore });
                break;
            case MemberOptionKind.MapFrom when optCall!.ArgumentList.Arguments.Count == 1:
                var mapFromArg = optCall.ArgumentList.Arguments[0].Expression;
                var path = ExtractSimpleSourcePath(mapFromArg);
                if (path is not null)
                {
                    var segments = path.Split('.');
                    var isIdentity = segments.Length == 1 && segments[0] == destMember;
                    var isFlatteningMatch = string.Concat(segments).Equals(destMember, StringComparison.OrdinalIgnoreCase);
                    pair.Configs.Add(new MemberConfig
                    {
                        MemberName = destMember,
                        Kind = isIdentity || isFlatteningMatch ? ConfigKind.Identity : ConfigKind.ExplicitPath,
                        Path = path,
                    });
                }
                else
                {
                    pair.Configs.Add(new MemberConfig { MemberName = destMember, Kind = ConfigKind.Manual, CodeText = mapFromArg.ToString(), Reason = "MapFrom-complex", ValueSyntax = mapFromArg });
                }
                break;
            default:
                pair.Configs.Add(new MemberConfig { MemberName = destMember, Kind = ConfigKind.Manual, CodeText = optLambda.ToString(), Reason = $"opt-{optMethod?.Name ?? "?"}" });
                break;
        }
    }

    private static string? ExtractDestMemberName(ExpressionSyntax? expr)
    {
        var body = expr switch
        {
            SimpleLambdaExpressionSyntax sl => sl.Body,
            ParenthesizedLambdaExpressionSyntax pl => pl.Body,
            _ => null,
        };
        if (body is not MemberAccessExpressionSyntax memberAccess)
            return null;
        var parts = new List<string>();
        var current = memberAccess;
        while (true)
        {
            parts.Insert(0, current.Name.Identifier.Text);
            if (current.Expression is MemberAccessExpressionSyntax inner)
                current = inner;
            else if (current.Expression is IdentifierNameSyntax)
                break;
            else
                return null;
        }
        return string.Join(".", parts);
    }

    private static string? ExtractSimpleSourcePath(ExpressionSyntax expr)
    {
        if (expr is not SimpleLambdaExpressionSyntax lambda || lambda.Body is not ExpressionSyntax body)
            return null;
        var segments = new List<string>();
        var current = body;
        while (current is MemberAccessExpressionSyntax ma)
        {
            if (ma.Name is not IdentifierNameSyntax)
                return null;
            segments.Insert(0, ma.Name.Identifier.Text);
            current = ma.Expression;
        }
        if (current is not IdentifierNameSyntax id || id.Identifier.Text != lambda.Parameter.Identifier.Text || segments.Count == 0)
            return null;
        return string.Join(".", segments);
    }

    private static InvocationExpressionSyntax? GetLambdaBodyInvocation(ExpressionSyntax? expr)
    {
        var body = expr switch
        {
            SimpleLambdaExpressionSyntax sl => sl.Body as ExpressionSyntax,
            ParenthesizedLambdaExpressionSyntax pl => pl.Body as ExpressionSyntax,
            _ => null,
        };
        return body as InvocationExpressionSyntax;
    }

    private static bool IsLambdaCalling(InvocationExpressionSyntax call, SemanticModel model, AutoMapperApi api, MemberOptionKind target)
    {
        if (call.ArgumentList.Arguments.Count != 1)
            return false;
        var inner = GetLambdaBodyInvocation(call.ArgumentList.Arguments[0].Expression);
        if (inner is null)
            return false;
        var m = model.GetSymbolInfo(inner).Symbol as IMethodSymbol;
        return m is not null && api.ClassifyMemberOption(m) == target && inner.ArgumentList.Arguments.Count == 0;
    }

    private static bool IsNullSkipCondition(InvocationExpressionSyntax call, SemanticModel model, AutoMapperApi api)
    {
        if (call.ArgumentList.Arguments.Count != 1)
            return false;
        var inner = GetLambdaBodyInvocation(call.ArgumentList.Arguments[0].Expression);
        if (inner?.Expression is not MemberAccessExpressionSyntax)
            return false;
        var m = model.GetSymbolInfo(inner).Symbol as IMethodSymbol;
        if (m is null || api.ClassifyMemberOption(m) != MemberOptionKind.Condition)
            return false;
        // Condition((src, dest, member) => member != null) — match the member parameter by symbol, not name.
        if (inner.ArgumentList.Arguments.Count != 1
            || inner.ArgumentList.Arguments[0].Expression is not ParenthesizedLambdaExpressionSyntax condLambda)
            return false;
        var parameters = condLambda.ParameterList.Parameters;
        if (parameters.Count < 3 || model.GetDeclaredSymbol(parameters[2]) is not IParameterSymbol memberParam)
            return false;
        if (condLambda.Body is not BinaryExpressionSyntax { RawKind: (int)SyntaxKind.NotEqualsExpression } ne)
            return false;
        bool IsMember(IdentifierNameSyntax id) => SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(id).Symbol, memberParam);
        static bool IsNull(ExpressionSyntax e) => e is LiteralExpressionSyntax { RawKind: (int)SyntaxKind.NullLiteralExpression };
        return (ne.Left is IdentifierNameSyntax l && IsMember(l) && IsNull(ne.Right))
            || (ne.Right is IdentifierNameSyntax r && IsMember(r) && IsNull(ne.Left));
    }

    private static string ArgCode(InvocationExpressionSyntax call)
    {
        var text = call.ArgumentList.ToString();
        return text.Length > 200 ? text[..200] + "..." : text;
    }
}
