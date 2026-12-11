using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace FusionMapper.CodeFixes;

// Диагностика ставится на fluent-вызов, поэтому тип цели и его объявление восстанавливаются
// из синтаксиса места вызова, а не из парсинга текста сообщения.
internal static class MappingCallSite
{
    public static string? Property(Diagnostic diagnostic, string key) =>
        diagnostic.Properties.TryGetValue(key, out var value) ? value : null;

    public static InvocationExpressionSyntax? FindInvocation(SyntaxNode root, Diagnostic diagnostic)
    {
        if (!diagnostic.Location.IsInSource)
        {
            return null;
        }

        var node = root.FindNode(diagnostic.Location.SourceSpan, getInnermostNodeForTie: true);
        return node as InvocationExpressionSyntax ?? node.FirstAncestorOrSelf<InvocationExpressionSyntax>();
    }

    public static INamedTypeSymbol? TargetType(SemanticModel model, InvocationExpressionSyntax invocation)
    {
        return invocation.Expression is MemberAccessExpressionSyntax
        {
            Name: GenericNameSyntax { Identifier.Text: "To", TypeArgumentList.Arguments.Count: 1 } generic
        }
            ? model.GetSymbolInfo(generic.TypeArgumentList.Arguments[0]).Symbol as INamedTypeSymbol
            : null;
    }

    /// <summary>
    /// Объявление типа цели может лежать в другом документе — правим именно его.
    /// </summary>
    public static async Task<(Document Document, SyntaxNode Declaration)?> FindDeclarationAsync(
        Solution solution,
        INamedTypeSymbol type,
        CancellationToken ct)
    {
        foreach (var reference in type.DeclaringSyntaxReferences)
        {
            var syntax = await reference.GetSyntaxAsync(ct).ConfigureAwait(false);
            var document = solution.GetDocument(syntax.SyntaxTree);

            if (document is not null)
            {
                return (document, syntax);
            }
        }

        return null;
    }

    /// <summary>
    /// Член цели: свойство, поле или позиционный параметр record (у record свойство
    /// существует только в семантике, в синтаксисе — параметр).
    /// </summary>
    public static SyntaxNode? FindMember(SyntaxNode declaration, string memberName)
    {
        foreach (var member in declaration.ChildNodes().OfType<MemberDeclarationSyntax>())
        {
            switch (member)
            {
                case PropertyDeclarationSyntax property when property.Identifier.Text == memberName:
                    return property;

                case FieldDeclarationSyntax field when field.Declaration.Variables
                    .Any(v => v.Identifier.Text == memberName):
                    return field;
            }
        }

        if (declaration is RecordDeclarationSyntax { ParameterList: { } parameterList })
        {
            foreach (var parameter in parameterList.Parameters)
            {
                if (parameter.Identifier.Text == memberName)
                {
                    return parameter;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Добавляет атрибут свойству или полю. Позиционные параметры record сюда не попадают:
    /// неразрешённый параметр конструктора даёт FMAP009, а не FMAP005.
    /// </summary>
    public static SyntaxNode AddAttribute(SyntaxNode member, string attributeName, string? argumentExpression = null)
    {
        if (member is not MemberDeclarationSyntax declaration)
        {
            return member;
        }

        var attribute = SyntaxFactory.Attribute(SyntaxFactory.ParseName(attributeName));

        if (argumentExpression is not null)
        {
            attribute = attribute.WithArgumentList(
                SyntaxFactory.AttributeArgumentList(
                    SyntaxFactory.SingletonSeparatedList(
                        SyntaxFactory.AttributeArgument(SyntaxFactory.ParseExpression(argumentExpression)))));
        }

        var list = SyntaxFactory.AttributeList(SyntaxFactory.SingletonSeparatedList(attribute));

        return declaration.AddAttributeLists(list);
    }

    public static SyntaxNode AddUsing(SyntaxNode root, string namespaceName)
    {
        if (root is not CompilationUnitSyntax unit)
        {
            return root;
        }

        // При file-scoped/block namespace using'и могут лежать внутри объявления namespace —
        // проверяем оба места, иначе добавится дубликат.
        var insideNamespace = unit.Members
            .OfType<BaseNamespaceDeclarationSyntax>()
            .Any(ns => ns.Usings.Any(u => u.Name?.ToString() == namespaceName));

        if (insideNamespace || unit.Usings.Any(u => u.Name?.ToString() == namespaceName))
        {
            return root;
        }

        return unit.AddUsings(SyntaxFactory.UsingDirective(SyntaxFactory.ParseName(namespaceName)));
    }
}
