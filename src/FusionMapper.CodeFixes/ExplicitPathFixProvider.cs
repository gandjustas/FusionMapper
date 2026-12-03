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
/// FMAP011: исправляет опечатку в [FusionMapperProperty("...")], подставляя ближайший сегмент
/// из тех, что реально доступны в точке сбоя, либо снимает атрибут.
/// </summary>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(ExplicitPathFixProvider)), Shared]
public sealed class ExplicitPathFixProvider : CodeFixProvider
{
    public override ImmutableArray<string> FixableDiagnosticIds => ["FMAP011"];

    public override FixAllProvider GetFixAllProvider() => WellKnownFixAllProviders.BatchFixer;

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var diagnostic = context.Diagnostics[0];

        var memberName = MappingCallSite.Property(diagnostic, DiagnosticProperties.MemberName);
        var explicitPath = MappingCallSite.Property(diagnostic, DiagnosticProperties.ExplicitPath);

        if (memberName is not { Length: > 0 } || explicitPath is not { Length: > 0 })
        {
            return;
        }

        var found = await IgnoreUnmappedMembersFixProvider
            .ResolveTargetDeclarationAsync(context, diagnostic).ConfigureAwait(false);

        if (found is null)
        {
            return;
        }

        var (document, declaration) = found.Value;
        var member = MappingCallSite.FindMember(declaration, memberName);
        var attribute = FindPropertyAttribute(member);

        if (attribute is null)
        {
            return;
        }

        var failedSegment = MappingCallSite.Property(diagnostic, DiagnosticProperties.FailedSegment);
        var candidates = MappingCallSite.Property(diagnostic, DiagnosticProperties.CandidateSegments);

        if (failedSegment is { Length: > 0 } && candidates is { Length: > 0 })
        {
            var prefix = MappingCallSite.Property(diagnostic, DiagnosticProperties.ResolvedPrefix) ?? string.Empty;

            foreach (var candidate in MemberNameSimilarity.RankClosest(failedSegment, candidates.Split(','), 3))
            {
                var corrected = ComposePath(prefix, explicitPath, candidate);

                context.RegisterCodeFix(
                    CodeAction.Create(
                        $"Use '{candidate}' instead of '{failedSegment}'",
                        ct => ReplacePathAsync(document, attribute, corrected, ct),
                        equivalenceKey: nameof(ExplicitPathFixProvider) + ":" + corrected),
                    diagnostic);
            }
        }

        context.RegisterCodeFix(
            CodeAction.Create(
                "Remove [FusionMapperProperty] and fall back to name conventions",
                ct => RemoveAttributeAsync(document, attribute, ct),
                equivalenceKey: nameof(ExplicitPathFixProvider) + ":remove"),
            diagnostic);
    }

    // Префикс уже разрешился, сегмент на его месте заменяется кандидатом, хвост сохраняется.
    private static string ComposePath(string resolvedPrefix, string originalPath, string candidate)
    {
        var segments = originalPath.Split('.');
        var prefixCount = resolvedPrefix.Length == 0 ? 0 : resolvedPrefix.Split('.').Length;

        var parts = new List<string>();

        for (var i = 0; i < prefixCount && i < segments.Length; i++)
        {
            parts.Add(segments[i]);
        }

        parts.Add(candidate);

        for (var i = prefixCount + 1; i < segments.Length; i++)
        {
            parts.Add(segments[i]);
        }

        return string.Join(".", parts);
    }

    private static AttributeSyntax? FindPropertyAttribute(SyntaxNode? member)
    {
        var lists = member switch
        {
            MemberDeclarationSyntax declaration => declaration.AttributeLists,
            ParameterSyntax parameter => parameter.AttributeLists,
            _ => default
        };

        return lists
            .SelectMany(list => list.Attributes)
            .FirstOrDefault(a =>
            {
                var name = a.Name.ToString();
                return name is "FusionMapperProperty" or "FusionMapper.FusionMapperProperty";
            });
    }

    private static async Task<Document> ReplacePathAsync(
        Document document,
        AttributeSyntax attribute,
        string correctedPath,
        CancellationToken ct)
    {
        var root = await document.GetSyntaxRootAsync(ct).ConfigureAwait(false);

        if (root is null)
        {
            return document;
        }

        var newArgument = SyntaxFactory.AttributeArgument(
            SyntaxFactory.LiteralExpression(
                SyntaxKind.StringLiteralExpression,
                SyntaxFactory.Literal(correctedPath)));

        var newAttribute = attribute.WithArgumentList(
            SyntaxFactory.AttributeArgumentList(SyntaxFactory.SingletonSeparatedList(newArgument)));

        return document.WithSyntaxRoot(root.ReplaceNode(attribute, newAttribute));
    }

    private static async Task<Document> RemoveAttributeAsync(
        Document document,
        AttributeSyntax attribute,
        CancellationToken ct)
    {
        var root = await document.GetSyntaxRootAsync(ct).ConfigureAwait(false);

        if (root is null)
        {
            return document;
        }

        var list = attribute.Parent as AttributeListSyntax;
        var newRoot = list is { Attributes.Count: 1 }
            ? root.RemoveNode(list, SyntaxRemoveOptions.KeepNoTrivia)!
            : root.RemoveNode(attribute, SyntaxRemoveOptions.KeepNoTrivia)!;

        return document.WithSyntaxRoot(newRoot);
    }
}
