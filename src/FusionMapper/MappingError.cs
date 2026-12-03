namespace FusionMapper;

public sealed class MappingError
{
    public MappingError(string code, string propertyPath, Exception exception)
    {
        Code = code;
        PropertyPath = propertyPath;
        Exception = exception;
    }

    public string Code { get; }

    public string PropertyPath { get; }

    public Exception Exception { get; }

    public static MappingError FromException(Exception exception)
    {
        // The outermost annotation carries the full path; the cause underneath keeps the original
        // exception type, so Code and Exception stay faithful to what actually threw (a null-guard
        // rejection remains mapping.failed / InvalidOperationException at any depth).
        var path = exception is MappingException outermost
            ? outermost.PropertyPath
            : MappingException.RootPath;

        var cause = exception;
        while (cause is MappingException { IsPathAnnotation: true, InnerException: { } inner })
        {
            cause = inner;
        }

        var code = cause is MappingException ? "mapping.rejected" : "mapping.failed";

        return new MappingError(code, path, cause);
    }
}
