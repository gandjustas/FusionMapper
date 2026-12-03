using System.Collections.Immutable;
using System.Composition;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using FusionMapper.SourceGenerator;

namespace FusionMapper.CodeFixes;

/// <summary>
/// FMAP001/FMAP006/FMAP007: создаёт заготовку [FusionMapperConversion] для пары, которую
/// конвенции не берут. Для FMAP007 это настоящий способ разорвать цикл: генератор вызывает
/// метод как есть и не анализирует его тело.
/// </summary>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(UserConversionStubFixProvider)), Shared]
public sealed class UserConversionStubFixProvider : CodeFixProvider
{
    public override ImmutableArray<string> FixableDiagnosticIds => ["FMAP001", "FMAP006", "FMAP007", "FMAP011"];

    public override FixAllProvider GetFixAllProvider() => WellKnownFixAllProviders.BatchFixer;

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var diagnostic = context.Diagnostics[0];

        // FMAP011 с упавшим сегментом — это опечатка пути, её чинит ExplicitPathFixProvider.
        // Здесь нужен только случай «путь разрешился, но тип не маппится».
        if (diagnostic.Id == "FMAP011" &&
            MappingCallSite.Property(diagnostic, DiagnosticProperties.FailedSegment) is { Length: > 0 })
        {
            return;
        }

        var source = MappingCallSite.Property(diagnostic, DiagnosticProperties.SourceType);
        var target = MappingCallSite.Property(diagnostic, DiagnosticProperties.TargetType);

        if (source is not { Length: > 0 } || target is not { Length: > 0 })
        {
            return;
        }

        var root = await context.Document.GetSyntaxRootAsync(context.CancellationToken).ConfigureAwait(false);
        var invocation = root is null ? null : MappingCallSite.FindInvocation(root, diagnostic);
        var model = await context.Document.GetSemanticModelAsync(context.CancellationToken).ConfigureAwait(false);

        if (root is null || invocation is null || model is null)
        {
            return;
        }

        // Имя класса берётся из символа (Int32), а не из display-строки: для примитивов она
        // даёт keyword ("int"), а для массивов — непригодное для идентификатора имя.
        var targetSymbol = MappingCallSite.TargetType(model, invocation);
        var className = SimpleName(targetSymbol, target) + "Conversions";
        var namespaceName = invocation.FirstAncestorOrSelf<BaseNamespaceDeclarationSyntax>()?.Name.ToString();
        var fullName = namespaceName is { Length: > 0 } ? namespaceName + "." + className : className;

        var existing = model.Compilation.GetTypeByMetadataName(fullName);

        if (existing is not null && HasConversionFor(existing, source))
        {
            return;
        }

        context.RegisterCodeFix(
            CodeAction.Create(
                $"Create [FusionMapperConversion] stub in {className}",
                ct => ApplyAsync(context.Document, root, invocation, existing, className, source, target, ct),
                equivalenceKey: nameof(UserConversionStubFixProvider)),
            diagnostic);
    }

    private static string SimpleName(INamedTypeSymbol? symbol, string fallback)
    {
        if (symbol is { Name.Length: > 0 })
        {
            return symbol.Name;
        }

        var segments = fallback.Split('.');
        var name = segments[segments.Length - 1];

        return new string([.. name.Select(c => char.IsLetterOrDigit(c) || c == '_' ? c : '_')]);
    }

    private static bool HasConversionFor(INamedTypeSymbol type, string sourceFullName)
    {
        return type.GetMembers("Map").OfType<IMethodSymbol>().Any(method =>
            method.Parameters.Length == 1 &&
            method.GetAttributes().Any(a =>
                a.AttributeClass?.ToDisplayString() == "FusionMapper.FusionMapperConversionAttribute") &&
            method.Parameters[0].Type.ToDisplayString(CodeFixDisplayFormat.Type) == sourceFullName);
    }

    private static async Task<Document> ApplyAsync(
        Document document,
        SyntaxNode root,
        InvocationExpressionSyntax invocation,
        INamedTypeSymbol? existing,
        string className,
        string source,
        string target,
        CancellationToken ct)
    {
        var methodText =
            $"[global::FusionMapper.FusionMapperConversion]{Environment.NewLine}" +
            $"public static {target} Map({source} source){Environment.NewLine}" +
            "{" + Environment.NewLine +
            "    throw new global::System.NotImplementedException();" + Environment.NewLine +
            "}";

        if (existing is not null)
        {
            var found = await MappingCallSite.FindDeclarationAsync(
                document.Project.Solution, existing, ct).ConfigureAwait(false);

            if (found is null)
            {
                return document;
            }

            var (ownerDocument, declaration) = found.Value;
            var ownerRoot = await ownerDocument.GetSyntaxRootAsync(ct).ConfigureAwait(false);

            if (ownerRoot is null || declaration is not TypeDeclarationSyntax typeDeclaration)
            {
                return document;
            }

            var method = SyntaxFactory.ParseMemberDeclaration(methodText)!;
            var updated = typeDeclaration.AddMembers(method);

            return ownerDocument.WithSyntaxRoot(ownerRoot.ReplaceNode(typeDeclaration, updated));
        }

        var classText =
            $"internal static class {className}{Environment.NewLine}" +
            "{" + Environment.NewLine + methodText + Environment.NewLine + "}";

        var classDeclaration = SyntaxFactory.ParseMemberDeclaration(classText)!
            .WithLeadingTrivia(SyntaxFactory.CarriageReturnLineFeed, SyntaxFactory.CarriageReturnLineFeed);
        var namespaceDeclaration = invocation.FirstAncestorOrSelf<BaseNamespaceDeclarationSyntax>();

        SyntaxNode newRoot;

        if (namespaceDeclaration is not null)
        {
            newRoot = root.ReplaceNode(
                namespaceDeclaration,
                namespaceDeclaration.AddMembers(classDeclaration));
        }
        else if (root is CompilationUnitSyntax unit)
        {
            newRoot = unit.AddMembers(classDeclaration);
        }
        else
        {
            return document;
        }

        return document.WithSyntaxRoot(newRoot);
    }
}
