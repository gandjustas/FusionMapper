using System.Collections.Immutable;
using System.Composition;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace FusionMapper.CodeFixes;

/// <summary>
/// FMAP012: чинит самые частые нарушения сигнатуры [FusionMapperConversion]-метода —
/// отсутствие static и недоступную видимость. Остальные нарушения (generic, void, число
/// параметров) меняют семантику метода и автоматически не чинятся.
/// </summary>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(ConversionSignatureFixProvider)), Shared]
public sealed class ConversionSignatureFixProvider : CodeFixProvider
{
    public override ImmutableArray<string> FixableDiagnosticIds => ["FMAP012"];

    public override FixAllProvider GetFixAllProvider() => WellKnownFixAllProviders.BatchFixer;

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var diagnostic = context.Diagnostics[0];

        var root = await context.Document.GetSyntaxRootAsync(context.CancellationToken).ConfigureAwait(false);
        var method = root?.FindNode(diagnostic.Location.SourceSpan).FirstAncestorOrSelf<MethodDeclarationSyntax>();

        if (method is null)
        {
            return;
        }

        var model = await context.Document.GetSemanticModelAsync(context.CancellationToken).ConfigureAwait(false);

        if (model?.GetDeclaredSymbol(method, context.CancellationToken) is not IMethodSymbol symbol)
        {
            return;
        }

        // static несовместим с override/virtual/abstract — такой «фикс» выдал бы некомпилируемый код.
        if (!symbol.IsStatic && !symbol.IsOverride && !symbol.IsVirtual && !symbol.IsAbstract)
        {
            context.RegisterCodeFix(
                CodeAction.Create(
                    $"Make conversion method '{symbol.Name}' static",
                    ct => Task.FromResult(context.Document.WithSyntaxRoot(root!.ReplaceNode(method, MakeStatic(method)))),
                    equivalenceKey: nameof(ConversionSignatureFixProvider) + ".Static"),
                diagnostic);
        }

        if (symbol.DeclaredAccessibility is not (Accessibility.Public or Accessibility.Internal))
        {
            context.RegisterCodeFix(
                CodeAction.Create(
                    $"Make conversion method '{symbol.Name}' internal",
                    ct => Task.FromResult(context.Document.WithSyntaxRoot(root!.ReplaceNode(method, MakeInternal(method)))),
                    equivalenceKey: nameof(ConversionSignatureFixProvider) + ".Internal"),
                diagnostic);
        }
    }

    private static MethodDeclarationSyntax MakeStatic(MethodDeclarationSyntax method) =>
        method.AddModifiers(SyntaxFactory.Token(SyntaxKind.StaticKeyword));

    private static MethodDeclarationSyntax MakeInternal(MethodDeclarationSyntax method)
    {
        // Удаляем ВСЕ модификаторы доступа и вставляем один internal: замена только первого
        // токена давала бы "internal internal" (protected internal) или всё ещё недоступный
        // "internal protected" (private protected).
        var modifiers = method.Modifiers;
        var leadingTrivia = modifiers.Count > 0 ? modifiers[0].LeadingTrivia : default;

        var internalToken = SyntaxFactory.Token(SyntaxKind.InternalKeyword)
            .WithLeadingTrivia(leadingTrivia)
            .WithTrailingTrivia(SyntaxFactory.Space);

        var kept = modifiers.Where(static m => !IsAccessibilityModifier(m)).ToList();
        if (kept.Count > 0 && !IsAccessibilityModifier(modifiers[0]))
        {
            // Первый модификатор остаётся (например, static при неявной private):
            // его leading trivia теперь несёт internal, дублировать её нельзя.
            kept[0] = kept[0].WithLeadingTrivia(SyntaxTriviaList.Empty);
        }

        return method.WithModifiers(SyntaxFactory.TokenList(kept.Prepend(internalToken)));
    }

    private static bool IsAccessibilityModifier(SyntaxToken token) =>
        token.IsKind(SyntaxKind.PrivateKeyword) ||
        token.IsKind(SyntaxKind.ProtectedKeyword) ||
        token.IsKind(SyntaxKind.InternalKeyword) ||
        token.IsKind(SyntaxKind.PublicKeyword);
}