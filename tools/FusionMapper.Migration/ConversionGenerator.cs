using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace FusionMapper.Migration;

public sealed class GeneratedConversion
{
    public required MapPair Pair { get; init; }
    public required string MethodName { get; init; }
    public string MethodText { get; set; } = "";
    public List<string> Problems { get; } = [];
    public bool Usable => Problems.Count == 0 && MethodText.Length > 0;
}

public static class ConversionGenerator
{
    private static readonly HashSet<string> ConvertibleReasons = new()
    {
        "whitelist-match", "manual-configs", "inherited-member", "attr-conflict", "attr-conflict-global",
    };

    public static bool IsConvertible(MapPair pair) =>
        pair.ManualReason is not null
        && ConvertibleReasons.Contains(pair.ManualReason.Split(':')[0])
        && pair.Flags.Count == 0
        && !pair.NullSkipAll;

    public static List<GeneratedConversion> Generate(List<MapPair> modulePairs, Dictionary<string, Compilation> compilations)
    {
        var result = new List<GeneratedConversion>();
        foreach (var group in modulePairs.Where(IsConvertible).GroupBy(p => (p.SourceType, p.TargetType)))
        {
            var pair = group.First();
            if (!compilations.TryGetValue(pair.ProjectName, out var compilation))
                continue;
            var conv = GenerateOne(pair, compilation);
            if (conv is not null)
                result.Add(conv);
        }
        return result;
    }

    private static GeneratedConversion? GenerateOne(MapPair pair, Compilation compilation)
    {
        if (pair.SourceSymbol is null || pair.TargetSymbol is null)
            return null;
        var source = pair.SourceSymbol;
        var target = pair.TargetSymbol;

        var methodName = "Map__" + Sanitize(pair.SourceType) + "__To__" + Sanitize(pair.TargetType);
        var conv = new GeneratedConversion { Pair = pair, MethodName = methodName };

        if (target.TypeKind == TypeKind.Class)
        {
            var ctor = target.Constructors.FirstOrDefault(c => c.Parameters.Length == 0 && !c.IsStatic
                && c.DeclaredAccessibility is Accessibility.Public or Accessibility.Internal);
            if (ctor is null)
            {
                conv.Problems.Add("no-parameterless-ctor");
                return conv;
            }
        }

        var body = new List<string>();
        var configured = new HashSet<string>(pair.Configs.Select(c => c.MemberName), StringComparer.OrdinalIgnoreCase);
        var profileModel = pair.ProfileSyntax is not null ? compilation.GetSemanticModel(pair.ProfileSyntax.SyntaxTree) : null;

        foreach (var cfg in pair.Configs)
        {
            var member = FindMember(target, cfg.MemberName);
            if (member is null)
            { conv.Problems.Add($"target-member-missing:{cfg.MemberName}"); continue; }
            var memberType = (member as IPropertySymbol)?.Type ?? (member as IFieldSymbol)?.Type;
            if (memberType is null)
                continue;

            switch (cfg.Kind)
            {
                case ConfigKind.Ignore:
                    break;
                case ConfigKind.Identity:
                case ConfigKind.ExplicitPath:
                    var path = cfg.Kind == ConfigKind.Identity ? cfg.MemberName : cfg.Path!;
                    var access = BuildAccess(source, "src", path, conv);
                    if (access is null)
                        break;
                    var (accessText, accessType) = access.Value;
                    body.Add($"dest.{cfg.MemberName} = {ConvertValue(accessText, accessType, memberType, compilation)};");
                    break;
                case ConfigKind.Manual:
                    var transpiled = TranspileManual(cfg, source, target, memberType, compilation, profileModel, conv);
                    if (transpiled is not null)
                        body.Add(transpiled);
                    break;
            }
        }

        if (!pair.Whitelist)
        {
            foreach (var member in ConventionMatcher.GetWritableMembers(target))
            {
                if (configured.Contains(member.Name))
                    continue;
                var memberType = (member as IPropertySymbol)?.Type ?? (member as IFieldSymbol)?.Type;
                if (memberType is null)
                    continue;
                var match = FindConventionSource(source, member.Name);
                if (match is null)
                    continue;
                var (path, _) = match.Value;
                var access = BuildAccess(source, "src", path, conv);
                if (access is null)
                    continue;
                var (accessText, accessType) = access.Value;
                body.Add($"dest.{member.Name} = {ConvertValue(accessText, accessType, memberType, compilation)};");
            }
        }

        var lines = new List<string>
        {
            "[global::FusionMapper.FusionMapperConversion]",
            $"public static {pair.TargetType} {methodName}({pair.SourceType} src)",
            "{",
            "    if (src == null) return default!;",
            $"    var dest = new {pair.TargetType}();",
        };
        lines.AddRange(body.Select(l => "    " + l));
        lines.Add("    return dest;");
        lines.Add("}");
        conv.MethodText = string.Join("\r\n", lines);
        return conv;
    }

    private static (string Text, ITypeSymbol Type)? BuildAccess(ITypeSymbol source, string root, string path, GeneratedConversion conv)
    {
        var current = source;
        var text = root;
        foreach (var segment in path.Split('.'))
        {
            var member = ConventionMatcher.GetReadableMembers(current).FirstOrDefault(m =>
                string.Equals(m.Name, segment, StringComparison.OrdinalIgnoreCase));
            if (member is null)
            {
                conv.Problems.Add($"path-unresolved:{path}");
                return null;
            }
            text += "." + member.Name;
            current = member.Type;
            if (current is null)
                return null;
        }
        return (text, current);
    }

    private static (string Path, ITypeSymbol Type)? FindConventionSource(ITypeSymbol source, string targetMember)
    {
        foreach (var m in ConventionMatcher.GetReadableMembers(source))
        {
            if (string.Equals(m.Name, targetMember, StringComparison.OrdinalIgnoreCase)
                || string.Equals(m.Name.TrimStart('_'), targetMember.TrimStart('_'), StringComparison.OrdinalIgnoreCase))
                return (m.Name, m.Type);
        }
        foreach (var m in ConventionMatcher.GetReadableMembers(source))
        {
            if (targetMember.Length > m.Name.Length && targetMember.StartsWith(m.Name, StringComparison.OrdinalIgnoreCase))
            {
                var nested = FindConventionSource(m.Type, targetMember[m.Name.Length..]);
                if (nested is not null)
                    return (m.Name + "." + nested.Value.Path, nested.Value.Type);
            }
        }
        return null;
    }

    private static string ConvertValue(string accessText, ITypeSymbol accessType, ITypeSymbol memberType, Compilation compilation)
    {
        if (SymbolEqualityComparer.Default.Equals(accessType, memberType))
            return accessText;
        if (SymbolEqualityComparer.Default.Equals(accessType.WithNullableAnnotation(NullableAnnotation.NotAnnotated), memberType.WithNullableAnnotation(NullableAnnotation.NotAnnotated)))
            return accessText;
        var conversion = compilation.ClassifyConversion(accessType, memberType);
        if (conversion.IsImplicit && !conversion.IsBoxing)
            return accessText;

        var srcNullableValueType = accessType.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T;
        var srcEff = srcNullableValueType ? ((INamedTypeSymbol)accessType).TypeArguments[0] : accessType;
        var dstNullableValueType = memberType.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T;
        var dstEff = dstNullableValueType ? ((INamedTypeSymbol)memberType).TypeArguments[0] : memberType;

        if (memberType.SpecialType == SpecialType.System_String && (srcEff.IsValueType || srcEff.TypeKind == TypeKind.Enum))
        {
            if (srcNullableValueType || accessType.NullableAnnotation == NullableAnnotation.Annotated)
                return $"{accessText}?.ToString()";
            return $"{accessText}.ToString()";
        }
        if (accessType.SpecialType == SpecialType.System_String && dstEff.IsValueType && dstEff.TypeKind != TypeKind.Enum)
        {
            var parse = $"global::{dstEff.ToDisplayString(TypeNames.Format)}.Parse({accessText})";
            if (dstNullableValueType)
                return $"{accessText} != null ? {parse} : ({memberType.ToDisplayString(TypeNames.Format)})null";
            return parse;
        }
        return $"{accessText}.Map().To<{memberType.ToDisplayString(TypeNames.Format)}>()";
    }

    private static string? TranspileManual(MemberConfig cfg, ITypeSymbol source, ITypeSymbol target, ITypeSymbol memberType, Compilation compilation, SemanticModel? profileModel, GeneratedConversion conv)
    {
        if (cfg.CodeText is null)
        { conv.Problems.Add($"manual-no-code:{cfg.MemberName}"); return null; }

        if (cfg.Reason == "opt-NullSubstitute")
        {
            var optExpr = SyntaxFactory.ParseExpression(cfg.CodeText);
            if (optExpr is SimpleLambdaExpressionSyntax { Body: InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.Text: "NullSubstitute" } } nullInv })
            {
                var substitute = nullInv.ArgumentList.Arguments[0].Expression.ToString();
                var match = FindConventionSource(source, cfg.MemberName);
                if (match is null)
                { conv.Problems.Add($"nullsub-no-source:{cfg.MemberName}"); return null; }
                var access = BuildAccess(source, "src", match.Value.Path, conv);
                if (access is null)
                    return null;
                return $"dest.{cfg.MemberName} = {access.Value.Text} ?? ({substitute});";
            }
            conv.Problems.Add($"nullsub-unparsed:{cfg.MemberName}");
            return null;
        }

        var expr = SyntaxFactory.ParseExpression(cfg.CodeText);
        if (expr is LambdaExpressionSyntax lambda)
        {
            var parameters = lambda is ParenthesizedLambdaExpressionSyntax pl
                ? pl.ParameterList.Parameters.Select(p => p.Identifier.Text).ToList()
                : new List<string> { ((SimpleLambdaExpressionSyntax)lambda).Parameter.Identifier.Text };
            if (lambda.Body is not ExpressionSyntax body)
            {
                conv.Problems.Add($"manual-block:{cfg.MemberName}");
                return null;
            }
            if (body is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax ma }
                && ma.Expression is IdentifierNameSyntax id && parameters.Contains(id.Identifier.Text))
            {
                conv.Problems.Add($"manual-opt-call:{cfg.MemberName}:{ma.Name.Identifier.Text}");
                return null;
            }
            var renamed = RenameParameters(body, parameters, "src", "dest");
            var valueText = renamed.ToString();
            if (renamed is ConditionalExpressionSyntax or BinaryExpressionSyntax)
                valueText = "(" + valueText + ")";
            if (profileModel is not null && cfg.ValueSyntax is LambdaExpressionSyntax originalLambda
                && originalLambda.Body is ExpressionSyntax originalBody)
            {
                var bodyType = profileModel.GetTypeInfo(originalBody).Type;
                if (bodyType is not null)
                    valueText = ConvertValue(valueText, bodyType, memberType, compilation);
            }
            return $"dest.{cfg.MemberName} = {valueText};";
        }
        conv.Problems.Add($"manual-unparsed:{cfg.MemberName}");
        return null;
    }

    private static SyntaxNode RenameParameters(SyntaxNode body, List<string> parameters, string srcName, string destName)
    {
        return body.ReplaceNodes(body.DescendantNodes().OfType<IdentifierNameSyntax>(), (orig, _) =>
        {
            var idx = parameters.IndexOf(orig.Identifier.Text);
            if (idx < 0)
                return orig;
            var newName = idx == 0 ? srcName : destName;
            return SyntaxFactory.IdentifierName(newName).WithTriviaFrom(orig);
        });
    }

    private static ISymbol? FindMember(ITypeSymbol type, string name)
    {
        var current = type;
        while (current is not null)
        {
            var m = current.GetMembers().FirstOrDefault(x =>
                (x is IPropertySymbol or IFieldSymbol) && string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
            if (m is not null)
                return m;
            current = current.BaseType;
        }
        return null;
    }

    private static string Sanitize(string typeName) =>
        new string(typeName.Select(c => char.IsLetterOrDigit(c) ? c : '_').ToArray());

    public static string BuildFile(IEnumerable<GeneratedConversion> conversions, IEnumerable<string> extraUsings, MigrationConfig config)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("// <auto-generated>");
        sb.AppendLine("// FusionMapper conversions generated from AutoMapper profiles during migration.");
        sb.AppendLine("// </auto-generated>");
        sb.AppendLine("#nullable disable");
        sb.AppendLine("using FusionMapper;");
        foreach (var u in extraUsings.OrderBy(x => x, StringComparer.Ordinal))
            sb.AppendLine(u);
        sb.AppendLine();
        sb.AppendLine($"namespace {config.GeneratedNamespace}");
        sb.AppendLine("{");
        sb.AppendLine($"    internal static class {config.GeneratedClassName}");
        sb.AppendLine("    {");
        foreach (var conv in conversions)
        {
            foreach (var line in conv.MethodText.Split("\r\n"))
                sb.AppendLine("        " + line);
            sb.AppendLine();
        }
        sb.AppendLine("    }");
        sb.AppendLine("}");
        return sb.ToString();
    }
}
