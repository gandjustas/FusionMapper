namespace FusionMapper;

public sealed class MappingException : Exception
{
    /// <summary>
    /// Path of a failure that is not attributable to a specific member or element.
    /// </summary>
    public const string RootPath = "(root)";

    public MappingException()
    {
    }

    public MappingException(string message)
        : base(message)
    {
    }

    public MappingException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public string PropertyPath { get; init; } = RootPath;

    /// <summary>
    /// Marks an exception that only carries a property path for an inner failure.
    /// <see cref="MappingError.FromException"/> unwraps these to report the original cause.
    /// </summary>
    public bool IsPathAnnotation { get; init; }

    /// <summary>
    /// Composes a property path segment with the path of an inner failure. Shared by the generated
    /// mappers and the runtime expression fallback so both produce identical paths.
    /// </summary>
    /// <remarks>
    /// An inner path starting with '[' (a collection index or a dictionary key) is appended without
    /// a separator: <c>Lines</c> + <c>[3]</c> → <c>Lines[3]</c>. Other inner paths are dot-joined.
    /// </remarks>
    public static MappingException AnnotatePath(string path, Exception cause)
    {
        var composed = path;

        if (cause is MappingException { PropertyPath: var innerPath } &&
            innerPath != RootPath &&
            innerPath.Length > 0)
        {
            composed = innerPath[0] == '['
                ? path + innerPath
                : path + "." + innerPath;
        }

        return new MappingException($"Mapping failed at {composed}.", cause)
        {
            PropertyPath = composed,
            IsPathAnnotation = true
        };
    }
}
