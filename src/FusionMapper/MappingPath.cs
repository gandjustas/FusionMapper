namespace FusionMapper;

sealed class MappingPath(bool withPaths = false)
{
    private readonly Stack<PathElement> path = [];

    /// <summary>
    /// Атрибутировать сбои полными PropertyPath. Включается только для TryMap: обёртки
    /// TryCatch/Block не транслируются провайдерами LINQ, поэтому projection-дерево и Map
    /// остаются без них.
    /// </summary>
    public bool WithPaths { get; } = withPaths;

    void ThrowIfRecursive(PathElement p)
    {
        if (path.Contains(p))
        {
            throw new MappingException(
                $"Recursive mapping detected between '{p.Source.FullName}' and '{p.Target.FullName}'. " +
                $"Path: {string.Join(" -> ", path.Select(p => p.Source.Name + "->" + p.Target.Name))} -> {p.Source.Name}. " +
                "Recursive and cyclic type graphs are not supported.");
        }
    }

    public Scope Push(Type target, Type source)
    {
        PathElement p = new(target, source);
        ThrowIfRecursive(p);
        path.Push(p);
        return new Scope(this);
    }

    public readonly struct Scope(MappingPath owner) : IDisposable
    {
        public void Dispose()
        {
            owner.path.Pop();
        }
    }

    private readonly record struct PathElement(Type Target, Type Source);
}
