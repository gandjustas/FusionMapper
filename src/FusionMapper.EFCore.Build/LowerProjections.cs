using FusionMapper.SourceGenerator;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using System.Runtime.Loader;

namespace FusionMapper.EFCore.Build;

// EF scans the syntax before interceptors run. The design-time workspace and
// final compiler must see identical source text for EF interceptor locations.
internal static class LowerProjections
{
    public static void Main(string[] args)
    {
        // Use the compiler shipped with the active SDK, not a second Roslyn distribution.
        AssemblyLoadContext.Default.Resolving += (context, name) =>
            name.Name is "Microsoft.CodeAnalysis" or "Microsoft.CodeAnalysis.CSharp"
                ? context.LoadFromAssemblyPath(Path.GetFullPath(Path.Combine(args[1], name.Name + ".dll")))
                : null;
        Rewrite(args[0]);
    }

    private static void Rewrite(string dir)
    {
        var options = CSharpParseOptions.Default.WithPreprocessorSymbols(File.ReadAllLines(Path.Combine(dir, "defines")));
        var trees = File.ReadAllLines(Path.Combine(dir, "sources")).Where(File.Exists)
            .Select(path => CSharpSyntaxTree.ParseText(File.ReadAllText(path), options, path)).ToArray();
        var references = File.ReadAllLines(Path.Combine(dir, "references")).Where(File.Exists)
            .Select(path => MetadataReference.CreateFromFile(path));
        var compilation = CSharpCompilation.Create("FusionMapperQueries", trees, references,
            new CSharpCompilationOptions(OutputKind.ConsoleApplication, nullableContextOptions: NullableContextOptions.Enable));
        var builder = new MappingBuilder(compilation);
        var originals = new List<string>();
        var replacements = new List<string>();
        foreach (var tree in trees)
        {
            var root = tree.GetRoot();
            var visitor = new ProjectionVisitor(compilation.GetSemanticModel(tree), builder);
            var rewritten = visitor.Visit(root);
            if (ReferenceEquals(root, rewritten)) continue;

            var path = Path.Combine(dir, $"{originals.Count}_{Path.GetFileName(tree.FilePath)}");
            var text = rewritten.ToFullString();
            if (!File.Exists(path) || File.ReadAllText(path) != text)
            {
                File.WriteAllText(path, text);
            }

            originals.Add(tree.FilePath);
            replacements.Add(path);
        }

        File.WriteAllLines(Path.Combine(dir, "originals"), originals);
        File.WriteAllLines(Path.Combine(dir, "replacements"), replacements);
    }

    private sealed class ProjectionVisitor(SemanticModel model, MappingBuilder builder) : CSharpSyntaxRewriter
    {
        public override SyntaxNode? VisitInvocationExpression(InvocationExpressionSyntax node)
        {
            if (node.Expression is not MemberAccessExpressionSyntax
                {
                    Name: GenericNameSyntax { Identifier.ValueText: "To" },
                    Expression: InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax
                        { Name.Identifier.ValueText: "Project" } project } call
                } ||
                model.GetSymbolInfo(node).Symbol is not IMethodSymbol method ||
                method.ContainingType.OriginalDefinition.ToDisplayString() != "FusionMapper.FusionProjection<TSource>" ||
                model.GetSymbolInfo(call).Symbol is not IMethodSymbol { ReducedFrom: { } extension } ||
                extension.ContainingType.ToDisplayString() != "FusionMapper.FusionMapper")
            {
                return base.VisitInvocationExpression(node);
            }

            var mapping = builder.Build(method.ContainingType.TypeArguments[0], method.TypeArguments[0]);
            // EF's syntax translator rejects lambda modifiers, including nested selectors.
            var lambda = SyntaxFactory.ParseExpression(MappingEmitter.EmitExpressionLambda(mapping, inline: true));
            var modifiers = lambda.DescendantTokens().Where(t => t.IsKind(SyntaxKind.StaticKeyword));
            lambda = lambda.ReplaceTokens(modifiers, static (_, _) => SyntaxFactory.MissingToken(SyntaxKind.StaticKeyword));
            return SyntaxFactory.InvocationExpression(
                project.WithExpression((ExpressionSyntax)Visit(project.Expression)!)
                    .WithName(SyntaxFactory.IdentifierName("Select")),
                SyntaxFactory.ArgumentList(SyntaxFactory.SingletonSeparatedList(
                    SyntaxFactory.Argument(lambda)))).WithTriviaFrom(node);
        }
    }
}
