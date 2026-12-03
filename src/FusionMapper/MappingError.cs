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
        if (exception is MappingException mappingException)
        {
            return new MappingError("mapping.rejected", mappingException.PropertyPath, exception);
        }

        return new MappingError("mapping.failed", "(root)", exception);
    }
}
