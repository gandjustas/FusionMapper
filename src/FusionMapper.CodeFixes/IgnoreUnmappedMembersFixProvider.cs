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
/// FMAP005: помечает перечисленные члены цели атрибутом [FusionMapperIgnore].
/// Чисто аддитивная правка — поведение маппинга не меняется, члены и так оставались default.
/// </summary>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(IgnoreUnmappedMembersFixProvider)), Shared]
public sealed class IgnoreUnmappedMembersFixProvider : CodeFixProvider
{
    public override ImmutableArray<string> FixableDiagnosticIds => ["FMAP005"];

    public override FixAllProvider GetFixAllProvider() => WellKnownFixAllProviders.BatchFixer;

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var diagnostic = context.Diagnostics[0];

        if (MappingCallSite.Property(diagnostic, DiagnosticProperties.UnmappedMembers) is not { Length: > 0 } names)
        {
            return;
        }

        var members = names.Split(',');
        var found = await ResolveTargetDeclarationAsync(context, diagnostic).ConfigureAwait(false);

        if (found is null)
        {
            return;
        }

        context.RegisterCodeFix(
            CodeAction.Create(
                "Mark unmapped members with [FusionMapperIgnore]",
                ct => ApplyAsync(found.Value.Document, found.Value.Declaration, members, ct),
                equivalenceKey: nameof(IgnoreUnmappedMembersFixProvider)),
            diagnostic);
    }

    internal static async Task<(Document Document, SyntaxNode Declaration)?> ResolveTargetDeclarationAsync(
        CodeFixContext context,
        Diagnostic diagnostic)
    {
        var root = await context.Document.GetSyntaxRootAsync(context.CancellationToken).ConfigureAwait(false);
        var invocation = root is null ? null : MappingCallSite.FindInvocation(root, diagnostic);

        if (invocation is null)
        {
            return null;
        }

        var model = await context.Document.GetSemanticModelAsync(context.CancellationToken).ConfigureAwait(false);
        var target = model is null ? null : MappingCallSite.TargetType(model, invocation);

        if (target is null)
        {
            return null;
        }

        // Тип из метаданных править нельзя — фикс не предлагается.
        return await MappingCallSite.FindDeclarationAsync(
            context.Document.Project.Solution, target, context.CancellationToken).ConfigureAwait(false);
    }

    private static async Task<Document> ApplyAsync(
        Document document,
        SyntaxNode declaration,
        string[] members,
        CancellationToken ct)
    {
        var root = await document.GetSyntaxRootAsync(ct).ConfigureAwait(false);

        if (root is null)
        {
            return document;
        }

        var updated = declaration;

        foreach (var name in members)
        {
            var member = MappingCallSite.FindMember(updated, name);

            if (member is not null)
            {
                updated = updated.ReplaceNode(member, MappingCallSite.AddAttribute(member, "FusionMapperIgnore"));
            }
        }

        var newRoot = MappingCallSite.AddUsing(root.ReplaceNode(declaration, updated), "FusionMapper");

        return document.WithSyntaxRoot(newRoot);
    }
}
