using System.Linq.Expressions;

namespace FusionMapper;

// MappingBuilder reuses the same expression node in a null test and its value branch.
// Cache that node in the scope of the guard, preserving short-circuit evaluation.
internal sealed class NullGuardVisitor : ExpressionVisitor
{
    private readonly Dictionary<Expression, ParameterExpression> locals = new(ReferenceEqualityComparer.Instance);

    [return: System.Diagnostics.CodeAnalysis.NotNullIfNotNull(nameof(node))]
    public override Expression? Visit(Expression? node) =>
        node is not null && locals.TryGetValue(node, out var local) ? local : base.Visit(node);

    protected override Expression VisitConditional(ConditionalExpression node)
    {
        if (node.Test is not BinaryExpression
            {
                NodeType: ExpressionType.Equal,
                Right: ConstantExpression { Value: null },
                Left: var source
            } || source is ParameterExpression || locals.ContainsKey(source))
        {
            return base.VisitConditional(node);
        }

        var value = Visit(source);
        var local = Expression.Variable(source.Type, "checkedValue");
        locals.Add(source, local);
        var guarded = base.VisitConditional(node);
        locals.Remove(source);
        return Expression.Block([local], Expression.Assign(local, value), guarded);
    }
}
