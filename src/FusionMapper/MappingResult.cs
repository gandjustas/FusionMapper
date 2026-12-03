namespace FusionMapper;

public readonly struct MappingResult<T>
{
    private MappingResult(bool isSuccess, T? value, MappingError? error)
    {
        IsSuccess = isSuccess;
        Value = value;
        Error = error;
    }

    public bool IsSuccess { get; }

    public T? Value { get; }

    public MappingError? Error { get; }

    public static MappingResult<T> Success(T? value) => new(true, value, null);

    public static MappingResult<T> Failure(MappingError error) => new(false, default, error);
}
