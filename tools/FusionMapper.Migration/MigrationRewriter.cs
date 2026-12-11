using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace FusionMapper.Migration;

public sealed record TextEdit(int Start, int Length, string Text);

public sealed class RewriteResult
{
    public List<string> ChangedFiles { get; } = [];
    public List<string> ProjectsNeedingPackage { get; } = [];
    public List<string> Warnings { get; } = [];
    public int CallsRewritten;
    public int ProfilesRemoved;
}

public static class MigrationRewriter
{
    public static async Task<RewriteResult> ApplyAsync(
        Solution solution,
        List<MapPair> modulePairs,
        List<AttributePlan> attributes,
        List<GeneratedConversion> conversions,
        string moduleDir,
        bool apply,
        MigrationConfig config)
    {
        var result = new RewriteResult();
        var projectionKeys = await CollectProjectionKeysAsync(solution, moduleDir);
        bool NotProjection(string s, string t) => !projectionKeys.Contains((s, t));
        bool PairAccessible(MapPair p) => IsAccessibleForGenerated(p.SourceSymbol) && IsAccessibleForGenerated(p.TargetSymbol);
        var usableConversions = conversions.Where(c => c.Usable && NotProjection(c.Pair.SourceType, c.Pair.TargetType) && PairAccessible(c.Pair)).ToList();
        var convKeys = new HashSet<(string, string)>(usableConversions.Select(c => (c.Pair.SourceType, c.Pair.TargetType)));
        var autoPairs = modulePairs.Where(p => (p.ManualReason is null || convKeys.Contains((p.SourceType, p.TargetType))) && NotProjection(p.SourceType, p.TargetType) && PairAccessible(p)).ToList();
        var autoLookup = autoPairs.GroupBy(p => (p.SourceType, p.TargetType)).ToDictionary(g => g.Key, g => g.First());
        var convByKey = usableConversions.ToDictionary(c => (c.Pair.SourceType, c.Pair.TargetType), c => c);
        bool IsMigrated(MapPair p) => (p.ManualReason is null || convKeys.Contains((p.SourceType, p.TargetType))) && NotProjection(p.SourceType, p.TargetType) && PairAccessible(p);

        var fileEdits = new Dictionary<string, List<TextEdit>>(StringComparer.OrdinalIgnoreCase);
        var fileTrees = new Dictionary<string, SyntaxTree>(StringComparer.OrdinalIgnoreCase);
        var usingAdded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var changedProjects = new HashSet<Project>();
        var projectsWithCalls = new HashSet<Project>();

        void AddEdit(string filePath, SyntaxTree tree, TextEdit edit)
        {
            if (!fileEdits.TryGetValue(filePath, out var list))
                fileEdits[filePath] = list = [];
            list.Add(edit);
            fileTrees[filePath] = tree;
        }

        void AddRemoval(string filePath, SyntaxTree tree, int start, int end)
        {
            var text = tree.GetText();
            var firstLine = text.Lines.GetLineFromPosition(start);
            var lastLine = text.Lines.GetLineFromPosition(Math.Max(start, end - 1));
            var before = text.ToString(Microsoft.CodeAnalysis.Text.TextSpan.FromBounds(firstLine.Start, start));
            var after = text.ToString(Microsoft.CodeAnalysis.Text.TextSpan.FromBounds(end, lastLine.End));
            if (before.All(char.IsWhiteSpace) && after.All(char.IsWhiteSpace))
                AddEdit(filePath, tree, new TextEdit(firstLine.Start, lastLine.EndIncludingLineBreak - firstLine.Start, ""));
            else
                AddEdit(filePath, tree, new TextEdit(start, end - start, ""));
        }

        void EnsureUsing(string filePath, SyntaxTree tree, SyntaxNode root)
        {
            if (usingAdded.Contains(filePath))
                return;
            var usings = root.DescendantNodes().OfType<UsingDirectiveSyntax>().ToList();
            if (usings.Any(u => u.Name!.ToString() == "FusionMapper"))
            { usingAdded.Add(filePath); return; }
            if (usings.Count > 0)
                AddEdit(filePath, tree, new TextEdit(usings[^1].Span.End, 0, "\r\nusing FusionMapper;"));
            else
                AddEdit(filePath, tree, new TextEdit(root.SpanStart, 0, "using FusionMapper;\r\n\r\n"));
            usingAdded.Add(filePath);
        }

        foreach (var project in solution.Projects)
        {
            if (project.FilePath is null || !IsUnder(project.FilePath, moduleDir))
                continue;
            var compilation = await project.GetCompilationAsync();
            if (compilation is null)
                continue;
            var api = AutoMapperApi.Resolve(compilation);
            if (api is null)
                continue;

            foreach (var tree in compilation.SyntaxTrees)
            {
                if (tree.FilePath is null
                    || !IsUnder(tree.FilePath, Path.GetDirectoryName(project.FilePath)!)
                    || PathUtil.IsBuildArtifact(tree.FilePath))
                    continue;
                var root = await tree.GetRootAsync();
                var model = compilation.GetSemanticModel(tree);
                var rewritten = new List<(int Start, int End)>();
                var removed = new List<(int Start, int End)>();
                var fileHasRewrites = false;

                foreach (var inv in root.DescendantNodes().OfType<InvocationExpressionSyntax>().ToList())
                {
                    var sym = model.GetSymbolInfo(inv).Symbol as IMethodSymbol;
                    if (sym is null || sym.Name != "Map" || !api.IsMapperType(sym.ContainingType))
                        continue;
                    var line = inv.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
                    if (inv.Parent is ConditionalAccessExpressionSyntax)
                    {
                        result.Warnings.Add($"{tree.FilePath}:{line}: conditional access on IMapper left as-is");
                        continue;
                    }
                    if (IsInExpressionTree(inv, model))
                    {
                        result.Warnings.Add($"{tree.FilePath}:{line}: mapping inside expression tree (EF projection) left as-is");
                        continue;
                    }
                    var replacement = TryBuildReplacement(inv, model, autoLookup, convKeys, convByKey, result, tree.FilePath, line);
                    if (replacement is null)
                        continue;
                    if (replacement.Value.StatementLevel && inv.Parent is ExpressionStatementSyntax parentStmt)
                        AddEdit(tree.FilePath, tree, new TextEdit(parentStmt.SpanStart, parentStmt.Span.Length, replacement.Value.Text));
                    else
                        AddEdit(tree.FilePath, tree, new TextEdit(inv.SpanStart, inv.Span.Length, replacement.Value.Text));
                    rewritten.Add((inv.SpanStart, inv.Span.End));
                    result.CallsRewritten++;
                    fileHasRewrites = true;
                    changedProjects.Add(project);
                    projectsWithCalls.Add(project);
                }

                var pairsByProfile = modulePairs.Where(p => p.ProfileSyntax is not null && p.ProfileSyntax.SyntaxTree == tree)
                    .GroupBy(p => p.ProfileSyntax!.SpanStart);
                foreach (var g in pairsByProfile)
                {
                    var list = g.ToList();
                    var profile = list[0].ProfileSyntax!;
                    var allPairsOfClass = modulePairs.Where(p => p.ProfileSyntax == profile).ToList();
                    if (allPairsOfClass.Count == 0 || !allPairsOfClass.All(IsMigrated))
                        continue;

                    var hasOtherMembers = profile.Members.Any(m => m is not ConstructorDeclarationSyntax);
                    if (!hasOtherMembers)
                    {
                        AddRemoval(tree.FilePath, tree, profile.SpanStart, profile.Span.End);
                        removed.Add((profile.SpanStart, profile.Span.End));
                        result.ProfilesRemoved++;
                    }
                    else
                    {
                        foreach (var p in list)
                        {
                            var stmt = p.CreateMapSyntax!.Ancestors().OfType<ExpressionStatementSyntax>().FirstOrDefault();
                            if (stmt is null)
                                continue;
                            AddRemoval(tree.FilePath, tree, stmt.SpanStart, stmt.Span.End);
                            removed.Add((stmt.SpanStart, stmt.Span.End));
                        }
                        result.ProfilesRemoved++;
                    }
                    changedProjects.Add(project);
                }

                RemovePlumbing(root, model, api, tree, rewritten, removed, result, AddEdit, AddRemoval);

                var excludedSet = new SpanSet(rewritten.Concat(removed));
                var stillUsed = root.DescendantNodes().OfType<SimpleNameSyntax>().Any(n =>
                {
                    if (excludedSet.Contains(n.SpanStart))
                        return false;
                    var s = model.GetSymbolInfo(n).Symbol;
                    var ns = (s as INamespaceOrTypeSymbol)?.ContainingNamespace
                             ?? (s as IMethodSymbol)?.ContainingType?.ContainingNamespace;
                    return ns is not null && ns.ToDisplayString().StartsWith("AutoMapper", StringComparison.Ordinal);
                });
                if (!stillUsed)
                {
                    foreach (var u in root.DescendantNodes().OfType<UsingDirectiveSyntax>()
                                 .Where(u => u.Name!.ToString().StartsWith("AutoMapper", StringComparison.Ordinal)).ToList())
                    {
                        AddRemoval(tree.FilePath, tree, u.SpanStart, u.Span.End);
                        removed.Add((u.SpanStart, u.Span.End));
                    }
                }

                if (fileHasRewrites)
                    EnsureUsing(tree.FilePath, tree, root);
            }
        }

        foreach (var plan in attributes)
        {
            var member = plan.TargetSymbol.GetMembers().FirstOrDefault(m =>
                (m is IPropertySymbol or IFieldSymbol) && string.Equals(m.Name, plan.MemberName, StringComparison.OrdinalIgnoreCase));
            if (member is null)
            {
                result.Warnings.Add($"attribute target member not found: {plan.TargetType}.{plan.MemberName}");
                continue;
            }
            foreach (var reference in member.DeclaringSyntaxReferences)
            {
                var syntax = reference.GetSyntax();
                var tree = syntax.SyntaxTree;
                SyntaxNode? decl = syntax switch
                {
                    PropertyDeclarationSyntax p => p,
                    VariableDeclaratorSyntax v => v.Parent as VariableDeclarationSyntax,
                    _ => null,
                };
                if (decl is null)
                {
                    result.Warnings.Add($"unsupported attribute target syntax: {plan.TargetType}.{plan.MemberName} ({syntax.Kind()})");
                    continue;
                }
                if (decl is VariableDeclarationSyntax vd && vd.Variables.Count > 1)
                {
                    result.Warnings.Add($"multi-variable field, attribute skipped: {plan.TargetType}.{plan.MemberName}");
                    continue;
                }
                var attrText = plan.Kind == "Ignore" ? "[FusionMapperIgnore]" : $"[FusionMapperProperty(\"{plan.Path}\")]";
                var indent = GetIndent(tree.GetText(), decl.SpanStart);
                AddEdit(tree.FilePath, tree, new TextEdit(decl.SpanStart, 0, attrText + "\r\n" + indent));
                EnsureUsing(tree.FilePath, tree, tree.GetRoot());
                var proj = solution.Projects.FirstOrDefault(p => p.FilePath is not null
                    && tree.FilePath.StartsWith(Path.GetDirectoryName(p.FilePath)!, StringComparison.OrdinalIgnoreCase));
                if (proj is not null)
                    changedProjects.Add(proj);
            }
        }

        foreach (var (filePath, edits) in fileEdits)
        {
            var tree = fileTrees[filePath];
            var text = tree.GetText().ToString();
            var ordered = edits.OrderByDescending(e => e.Start).ToList();
            var changed = false;
            foreach (var e in ordered)
            {
                if (e.Start < 0 || e.Start + e.Length > text.Length)
                {
                    result.Warnings.Add($"edit out of range in {filePath}");
                    continue;
                }
                text = text.Remove(e.Start, e.Length).Insert(e.Start, e.Text);
                changed = true;
            }
            if (!changed)
                continue;
            result.ChangedFiles.Add(filePath);
            if (apply)
            {
                var encoding = tree.GetText().Encoding ?? new System.Text.UTF8Encoding(false);
                await File.WriteAllTextAsync(filePath, text, encoding);
            }
        }

        if (usableConversions.Count > 0)
        {
            foreach (var proj in projectsWithCalls.ToList())
            {
                if (proj.FilePath is null || !IsUnder(proj.FilePath, moduleDir))
                    continue;
                var projComp = await proj.GetCompilationAsync();
                var accessible = projComp is null
                    ? usableConversions
                    : usableConversions.Where(c =>
                        TypeVisible(projComp, c.Pair.SourceSymbol)
                        && TypeVisible(projComp, c.Pair.TargetSymbol)).ToList();
                if (accessible.Count == 0)
                    continue;
                var extraUsings = new HashSet<string>(StringComparer.Ordinal);
                foreach (var conv in accessible)
                {
                    var profileTree = conv.Pair.ProfileSyntax?.SyntaxTree;
                    if (profileTree is null)
                        continue;
                    foreach (var u in profileTree.GetRoot().DescendantNodes().OfType<UsingDirectiveSyntax>())
                    {
                        var text = u.ToString().Trim();
                        if (text.Contains("AutoMapper", StringComparison.OrdinalIgnoreCase) || text.StartsWith("using FusionMapper", StringComparison.Ordinal))
                            continue;
                        extraUsings.Add(text.EndsWith(';') ? text : text + ";");
                    }
                }
                var projConversionText = ConversionGenerator.BuildFile(accessible, extraUsings, config);
                var convPath = Path.Combine(Path.GetDirectoryName(proj.FilePath)!, config.ConversionFileName);
                result.ChangedFiles.Add(convPath);
                if (apply)
                    await File.WriteAllTextAsync(convPath, projConversionText, new System.Text.UTF8Encoding(true));
            }
        }

        foreach (var proj in changedProjects)
        {
            var comp = await proj.GetCompilationAsync();
            if (comp?.GetTypeByMetadataName("FusionMapper.FusionMapperIgnoreAttribute") is null)
                result.ProjectsNeedingPackage.Add(proj.FilePath ?? proj.Name);
        }

        return result;
    }

    private static (string Text, bool StatementLevel)? TryBuildReplacement(
        InvocationExpressionSyntax inv,
        SemanticModel model,
        Dictionary<(string, string), MapPair> autoLookup,
        HashSet<(string, string)> convKeys,
        Dictionary<(string, string), GeneratedConversion> convByKey,
        RewriteResult result,
        string filePath,
        int line)
    {
        var resolved = ResolveCallTypes(inv, model);
        if (resolved is null)
        {
            result.Warnings.Add($"{filePath}:{line}: unsupported Map overload left as-is");
            return null;
        }
        var (source, target, targetText, toExisting) = resolved.Value;
        var args = inv.ArgumentList.Arguments;
        var key = (TypeNames.Of(source), TypeNames.Of(target));
        if (!autoLookup.ContainsKey(key))
        {
            if (!toExisting)
            {
                var srcElem = GetCollectionElementType(source);
                var dstElem = GetCollectionElementType(target);
                if (srcElem is not null && dstElem is not null
                    && autoLookup.ContainsKey((TypeNames.Of(srcElem), TypeNames.Of(dstElem))))
                {
                    var colSrcExpr = args[0].Expression;
                    var colSrcText = colSrcExpr.ToString();
                    if (NeedsParens(colSrcExpr))
                        colSrcText = "(" + colSrcText + ")";
                    return ($"{colSrcText}.Map().To<{targetText}>()", false);
                }
            }
            result.Warnings.Add($"{filePath}:{line}: call {key.Item1} -> {key.Item2} has no auto pair, left as-is");
            return null;
        }
        if (toExisting && convKeys.Contains(key))
        {
            if (inv.Parent is ExpressionStatementSyntax && convByKey.TryGetValue(key, out var conv))
            {
                var members = System.Text.RegularExpressions.Regex.Matches(conv.MethodText, @"dest\.(\w+) = ")
                    .Select(m => m.Groups[1].Value).Distinct().ToList();
                var srcExprText = args[0].Expression.ToString();
                var destExprText = args[1].Expression.ToString();
                var targetTypeName = TypeNames.Of(target);
                var sb = new System.Text.StringBuilder();
                sb.Append("{ var __src = ").Append(srcExprText).Append("; if (__src != null) { var __mapped = __src.Map().To<").Append(targetTypeName).Append(">(); ");
                foreach (var m in members)
                    sb.Append(destExprText).Append('.').Append(m).Append(" = __mapped.").Append(m).Append("; ");
                sb.Append("} }");
                return (sb.ToString(), true);
            }
            result.Warnings.Add($"{filePath}:{line}: map-to-existing for conversion pair {key.Item1} -> {key.Item2} left as-is (manual)");
            return null;
        }

        var srcExpr = args[0].Expression;
        var srcText = srcExpr.ToString();
        if (NeedsParens(srcExpr))
            srcText = "(" + srcText + ")";

        return toExisting
            ? ($"{srcText}.Map().To({args[1].Expression})", false)
            : ($"{srcText}.Map().To<{targetText}>()", false);
    }

    private static (ITypeSymbol Source, ITypeSymbol Target, string? TargetText, bool ToExisting)? ResolveCallTypes(
        InvocationExpressionSyntax inv, SemanticModel model)
    {
        var args = inv.ArgumentList.Arguments;
        SeparatedSyntaxList<TypeSyntax> typeArgs = default;
        if (inv.Expression is MemberAccessExpressionSyntax { Name: GenericNameSyntax gn })
            typeArgs = gn.TypeArgumentList.Arguments;

        ITypeSymbol? source = null, target = null;
        string? targetText = null;
        bool toExisting = false;

        if (typeArgs.Count == 1 && args.Count == 1)
        {
            target = model.GetTypeInfo(typeArgs[0]).Type;
            source = model.GetTypeInfo(args[0].Expression).Type;
            targetText = typeArgs[0].ToString();
        }
        else if (typeArgs.Count == 2 && args.Count == 1)
        {
            source = model.GetTypeInfo(typeArgs[0]).Type;
            target = model.GetTypeInfo(typeArgs[1]).Type;
            targetText = typeArgs[1].ToString();
        }
        else if (typeArgs.Count == 0 && args.Count == 2)
        {
            if (args[1].Expression is AnonymousFunctionExpressionSyntax)
                return null;
            source = model.GetTypeInfo(args[0].Expression).Type;
            target = model.GetTypeInfo(args[1].Expression).Type;
            toExisting = true;
        }
        else if (typeArgs.Count == 2 && args.Count == 2)
        {
            if (args[1].Expression is AnonymousFunctionExpressionSyntax)
                return null;
            source = model.GetTypeInfo(typeArgs[0]).Type;
            target = model.GetTypeInfo(typeArgs[1]).Type;
            toExisting = true;
        }
        else
        {
            return null;
        }

        if (source is null || target is null)
            return null;
        return (source, target, targetText, toExisting);
    }

    private static async Task<HashSet<(string, string)>> CollectProjectionKeysAsync(Solution solution, string moduleDir)
    {
        var keys = new HashSet<(string, string)>();
        foreach (var project in solution.Projects)
        {
            if (project.FilePath is null || !IsUnder(project.FilePath, moduleDir))
                continue;
            var compilation = await project.GetCompilationAsync();
            if (compilation is null)
                continue;
            var api = AutoMapperApi.Resolve(compilation);
            if (api is null)
                continue;
            foreach (var tree in compilation.SyntaxTrees)
            {
                if (tree.FilePath is null
                    || !IsUnder(tree.FilePath, Path.GetDirectoryName(project.FilePath)!)
                    || PathUtil.IsBuildArtifact(tree.FilePath))
                    continue;
                var root = await tree.GetRootAsync();
                var model = compilation.GetSemanticModel(tree);
                foreach (var inv in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
                {
                    var sym = model.GetSymbolInfo(inv).Symbol as IMethodSymbol;
                    if (sym is null || sym.Name != "Map" || !api.IsMapperType(sym.ContainingType))
                        continue;
                    if (!IsInExpressionTree(inv, model))
                        continue;
                    var resolved = ResolveCallTypes(inv, model);
                    if (resolved is null)
                        continue;
                    var (s, t, _, _) = resolved.Value;
                    keys.Add((TypeNames.Of(s), TypeNames.Of(t)));
                    var se = GetCollectionElementType(s);
                    var te = GetCollectionElementType(t);
                    if (se is not null && te is not null)
                        keys.Add((TypeNames.Of(se), TypeNames.Of(te)));
                }
            }
        }
        return keys;
    }

    private static void RemovePlumbing(
        SyntaxNode root,
        SemanticModel model,
        AutoMapperApi api,
        SyntaxTree tree,
        List<(int Start, int End)> rewritten,
        List<(int Start, int End)> removed,
        RewriteResult result,
        Action<string, SyntaxTree, TextEdit> addEdit,
        Action<string, SyntaxTree, int, int> addRemoval)
    {
        bool InRemoved(int pos) => removed.Any(s => pos >= s.Start && pos < s.End);

        // Resolve every identifier's symbol once per file instead of re-scanning per field/parameter.
        var referencesBySymbol = new Dictionary<ISymbol, List<IdentifierNameSyntax>>(SymbolEqualityComparer.Default);
        foreach (var id in root.DescendantNodes().OfType<IdentifierNameSyntax>())
        {
            var s = model.GetSymbolInfo(id).Symbol;
            if (s is null)
                continue;
            if (!referencesBySymbol.TryGetValue(s, out var list))
                referencesBySymbol[s] = list = [];
            list.Add(id);
        }
        List<IdentifierNameSyntax> Refs(ISymbol sym) =>
            referencesBySymbol.TryGetValue(sym, out var list) ? list.Where(n => !InRemoved(n.SpanStart)).ToList() : [];

        foreach (var fieldDecl in root.DescendantNodes().OfType<FieldDeclarationSyntax>().ToList())
        {
            if (InRemoved(fieldDecl.SpanStart))
                continue;
            var declarators = fieldDecl.Declaration.Variables;
            if (declarators.Count != 1)
                continue;
            var fieldSym = model.GetDeclaredSymbol(declarators[0]) as IFieldSymbol;
            if (fieldSym is null || !api.IsMapperType(fieldSym.Type))
                continue;

            var references = Refs(fieldSym);

            var assignmentStmts = new List<ExpressionStatementSyntax>();
            var remaining = false;
            foreach (var refNode in references)
            {
                if (refNode.Parent is AssignmentExpressionSyntax assignment && assignment.Left == refNode
                    && assignment.Parent is ExpressionStatementSyntax stmt)
                {
                    assignmentStmts.Add(stmt);
                    continue;
                }
                var usageRoot = UsageRoot(refNode);
                if (usageRoot is InvocationExpressionSyntax usageInv && rewritten.Any(r => r.Start == usageInv.SpanStart))
                    continue;
                remaining = true;
                break;
            }
            if (remaining)
                continue;

            addRemoval(tree.FilePath, tree, fieldDecl.SpanStart, fieldDecl.Span.End);
            removed.Add((fieldDecl.SpanStart, fieldDecl.Span.End));
            foreach (var stmt in assignmentStmts)
            {
                addRemoval(tree.FilePath, tree, stmt.SpanStart, stmt.Span.End);
                removed.Add((stmt.SpanStart, stmt.Span.End));
            }

            var containingClass = fieldDecl.Ancestors().OfType<ClassDeclarationSyntax>().FirstOrDefault();
            if (containingClass is null)
                continue;
            foreach (var ctor in containingClass.Members.OfType<ConstructorDeclarationSyntax>())
            {
                var parameters = ctor.ParameterList.Parameters;
                for (var i = 0; i < parameters.Count; i++)
                {
                    var param = parameters[i];
                    var paramSym = model.GetDeclaredSymbol(param);
                    if (paramSym is null || !api.IsMapperType(paramSym.Type))
                        continue;
                    var paramRefs = Refs(paramSym);
                    var allInAssignments = paramRefs.Count > 0 && paramRefs.All(n => assignmentStmts.Any(s => n.SpanStart >= s.SpanStart && n.SpanStart < s.Span.End));
                    if (paramRefs.Count == 0 || allInAssignments)
                    {
                        int start = param.SpanStart, end = param.Span.End;
                        if (i < parameters.Count - 1)
                            end = parameters[i + 1].SpanStart;
                        else if (i > 0)
                            start = parameters[i - 1].Span.End;
                        addEdit(tree.FilePath, tree, new TextEdit(start, end - start, ""));
                        removed.Add((start, end));
                    }
                    else
                    {
                        result.Warnings.Add($"{tree.FilePath}: IMapper parameter '{param.Identifier.Text}' still used, kept");
                    }
                }
            }
        }

        // True when every reference to the symbol is a rewritten Map call (or there are none).
        bool OnlyRewrittenUsages(ISymbol sym)
        {
            foreach (var refNode in Refs(sym))
            {
                var usageRoot = UsageRoot(refNode);
                if (usageRoot is InvocationExpressionSyntax inv && rewritten.Any(r => r.Start == inv.SpanStart))
                    continue;
                return false;
            }
            return true;
        }

        void RemoveParameter(ParameterSyntax param, SeparatedSyntaxList<ParameterSyntax> parameters, int i)
        {
            int start = param.SpanStart, end = param.Span.End;
            if (i < parameters.Count - 1)
                end = parameters[i + 1].SpanStart;
            else if (i > 0)
                start = parameters[i - 1].Span.End;
            addEdit(tree.FilePath, tree, new TextEdit(start, end - start, ""));
            removed.Add((start, end));
        }

        // Primary-constructor parameters (C# 12) of IMapper type used directly, without a field.
        foreach (var classDecl in root.DescendantNodes().OfType<ClassDeclarationSyntax>().ToList())
        {
            if (classDecl.ParameterList is null || InRemoved(classDecl.SpanStart))
                continue;
            var parameters = classDecl.ParameterList.Parameters;
            for (var i = 0; i < parameters.Count; i++)
            {
                var param = parameters[i];
                var paramSym = model.GetDeclaredSymbol(param);
                if (paramSym is null || !api.IsMapperType(paramSym.Type))
                    continue;
                if (OnlyRewrittenUsages(paramSym))
                    RemoveParameter(param, parameters, i);
                else
                    result.Warnings.Add($"{tree.FilePath}: primary-constructor IMapper parameter '{param.Identifier.Text}' still used, kept");
            }
        }

        // Property-injected IMapper.
        foreach (var propDecl in root.DescendantNodes().OfType<PropertyDeclarationSyntax>().ToList())
        {
            if (InRemoved(propDecl.SpanStart))
                continue;
            var propSym = model.GetDeclaredSymbol(propDecl);
            if (propSym is null || !api.IsMapperType(propSym.Type))
                continue;
            if (OnlyRewrittenUsages(propSym))
            {
                addRemoval(tree.FilePath, tree, propDecl.SpanStart, propDecl.Span.End);
                removed.Add((propDecl.SpanStart, propDecl.Span.End));
            }
        }
    }

    private static SyntaxNode UsageRoot(SyntaxNode node)
    {
        var current = node;
        while (true)
        {
            if (current.Parent is MemberAccessExpressionSyntax ma && ma.Expression == current)
                current = ma;
            else if (current.Parent is InvocationExpressionSyntax inv && inv.Expression == current)
                current = inv;
            else if (current.Parent is ConditionalAccessExpressionSyntax ca && ca.Expression == current)
                current = ca;
            else
                return current;
        }
    }

    private static bool NeedsParens(ExpressionSyntax expr) =>
        expr is not (IdentifierNameSyntax or MemberAccessExpressionSyntax or InvocationExpressionSyntax
            or ElementAccessExpressionSyntax or LiteralExpressionSyntax or ThisExpressionSyntax
            or ParenthesizedExpressionSyntax or ObjectCreationExpressionSyntax or ArrayCreationExpressionSyntax
            or ImplicitArrayCreationExpressionSyntax or BaseExpressionSyntax);

    private static ITypeSymbol? GetCollectionElementType(ITypeSymbol type)
    {
        if (type.SpecialType == SpecialType.System_String)
            return null;
        if (type is IArrayTypeSymbol { Rank: 1 } arr)
            return arr.ElementType;
        if (type is INamedTypeSymbol named)
        {
            if (named.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T)
                return named.TypeArguments[0];
            foreach (var iface in named.AllInterfaces)
            {
                if (iface.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T)
                    return iface.TypeArguments[0];
            }
        }
        return null;
    }

    private static bool IsAccessibleForGenerated(ITypeSymbol? type)
    {
        var t = type;
        while (t is not null)
        {
            if (t.DeclaredAccessibility is Accessibility.Private or Accessibility.Protected or Accessibility.ProtectedAndInternal)
                return false;
            t = t.ContainingType;
        }
        return true;
    }

    private static bool TypeVisible(Compilation comp, ITypeSymbol? type)
    {
        var name = MetadataName(type);
        return name is not null && comp.GetTypeByMetadataName(name) is not null;
    }

    // Fully-qualified metadata name (handles generic arity and nested types), unlike the display name.
    private static string? MetadataName(ITypeSymbol? type)
    {
        if (type is not INamedTypeSymbol named)
            return null;
        var parts = new List<string>();
        for (INamedTypeSymbol? cur = named; cur is not null; cur = cur.ContainingType)
            parts.Add(cur.Arity > 0 ? $"{cur.Name}`{cur.Arity}" : cur.Name);
        parts.Reverse();
        var ns = named.ContainingNamespace;
        var prefix = ns is null || ns.IsGlobalNamespace ? "" : ns.ToDisplayString() + ".";
        return prefix + string.Join("+", parts);
    }

    private static bool IsInExpressionTree(SyntaxNode node, SemanticModel model)
    {
        foreach (var lambda in node.Ancestors().OfType<LambdaExpressionSyntax>())
        {
            var converted = model.GetTypeInfo(lambda).ConvertedType as INamedTypeSymbol;
            if (converted is not null && converted.Name == "Expression" && converted.Arity == 1
                && converted.ContainingNamespace.ToDisplayString() == "System.Linq.Expressions")
                return true;
        }
        return false;
    }

    private static string GetIndent(Microsoft.CodeAnalysis.Text.SourceText text, int pos)
    {
        var line = text.Lines.GetLineFromPosition(pos);
        var lineText = text.ToString(line.Span);
        return new string(lineText.TakeWhile(char.IsWhiteSpace).ToArray());
    }

    private static bool IsUnder(string filePath, string dir) => PathUtil.IsUnder(filePath, dir);

    // O(log n) point-in-span-set query via sorted starts + prefix-max ends.
    private sealed class SpanSet
    {
        private readonly (int Start, int End)[] _spans;
        private readonly int[] _prefixMaxEnd;

        public SpanSet(IEnumerable<(int Start, int End)> spans)
        {
            _spans = spans.OrderBy(s => s.Start).ToArray();
            _prefixMaxEnd = new int[_spans.Length];
            var max = int.MinValue;
            for (var i = 0; i < _spans.Length; i++)
            {
                max = Math.Max(max, _spans[i].End);
                _prefixMaxEnd[i] = max;
            }
        }

        public bool Contains(int pos)
        {
            int lo = 0, hi = _spans.Length - 1, idx = -1;
            while (lo <= hi)
            {
                var mid = (lo + hi) / 2;
                if (_spans[mid].Start <= pos)
                { idx = mid; lo = mid + 1; }
                else
                    hi = mid - 1;
            }
            return idx >= 0 && _prefixMaxEnd[idx] > pos;
        }
    }
}
