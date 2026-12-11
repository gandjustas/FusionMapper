namespace FusionMapper.Testing;

/// <summary>
/// Thrown by <see cref="MappingCoverage.AssertAllMembersMapped{TSource,TTarget}"/> when target
/// members have no matching source member.
/// </summary>
public sealed class MappingCoverageException : Exception
{
    public MappingCoverageException()
    {
    }

    public MappingCoverageException(string message)
        : base(message)
    {
    }

    public MappingCoverageException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public MappingCoverageException(Type source, Type target, IReadOnlyList<string> unmappedMembers)
        : base($"Mapping '{source.FullName}' -> '{target.FullName}' leaves target members unmapped: {string.Join(", ", unmappedMembers)}.")
    {
        SourceType = source;
        TargetType = target;
        UnmappedMembers = unmappedMembers;
    }

    public Type? SourceType { get; }

    public Type? TargetType { get; }

    public IReadOnlyList<string> UnmappedMembers { get; } = [];
}