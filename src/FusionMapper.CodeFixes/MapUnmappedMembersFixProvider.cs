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
/// FMAP005: маппит перечисленные члены цели на подсказанные source-члены через
/// [FusionMapperProperty]. Генератор включает подсказку в свойства диагностики только
/// если типы совместимы, поэтому фикс не превращает FMAP005 в FMAP001.
/// </summary>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(MapUnmappedMembersFixProvider)), Shared]
public sealed class MapUnmappedMembersFixProvider : CodeFixProvider
{
    public override ImmutableArray<string> FixableDiagnosticIds => ["FMAP005"];

    public override FixAllProvider GetFixAllProvider() => WellKnownFixAllProviders.BatchFixer;

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var diagnostic = context.Diagnostics[0];

        if (MappingCallSite.Property(diagnostic, DiagnosticProperties.UnmappedMemberSuggestions) is not { Length: > 0 } suggestions)
        {
            return;
        }

        var pairs = suggestions
            .Split(',')
            .Select(static entry => entry.Split(':'))
            .Where(static parts => parts.Length == 2)
            .Select(static parts => (Member: parts[0], Path: parts[1]))
            .ToArray();

        if (pairs.Length == 0)
        {
            return;
        }

        var found = await IgnoreUnmappedMembersFixProvider.ResolveTargetDeclarationAsync(context, diagnostic).ConfigureAwait(false);

        if (found is null)
        {
            return;
        }

        context.RegisterCodeFix(
            CodeAction.Create(
                "Map unmapped members via [FusionMapperProperty] (suggested paths)",
                ct => ApplyAsync(found.Value.Document, found.Value.Declaration, pairs, ct),
                equivalenceKey: nameof(MapUnmappedMembersFixProvider)),
            diagnostic);
    }

    private static async Task<Document> ApplyAsync(
        Document document,
        SyntaxNode declaration,
        (string Member, string Path)[] pairs,
        CancellationToken ct)
    {
        var root = await document.GetSyntaxRootAsync(ct).ConfigureAwait(false);

        if (root is null)
        {
            return document;
        }

        var updated = declaration;

        foreach (var (memberName, path) in pairs)
        {
            var member = MappingCallSite.FindMember(updated, memberName);

            if (member is not MemberDeclarationSyntax memberDeclaration || HasExplicitPath(memberDeclaration))
            {
                continue;
            }

            updated = updated.ReplaceNode(
                member,
                MappingCallSite.AddAttribute(member, "FusionMapperProperty", $"\"{path}\""));
        }

        var newRoot = MappingCallSite.AddUsing(root.ReplaceNode(declaration, updated), "FusionMapper");

        return document.WithSyntaxRoot(newRoot);
    }

    private static bool HasExplicitPath(MemberDeclarationSyntax member) =>
        member.AttributeLists.Any(static list => list.Attributes.Any(static attribute =>
            attribute.Name.ToString().IndexOf("FusionMapperProperty", StringComparison.Ordinal) >= 0));
}