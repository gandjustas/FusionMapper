namespace FusionMapper;

/// <summary>
/// Marks a static method as a user-defined conversion for the pair (parameter type → return type).
/// The generator calls this method instead of generating a convention-based mapping, both for
/// top-level pairs and for nested members, collection elements and dictionary keys/values.
/// </summary>
/// <remarks>
/// The method must be static, non-generic, declared in a non-generic type, public or internal,
/// and take exactly one parameter. A user conversion takes precedence over all conventions,
/// including same-type assignment, and breaks recursive mapping cycles.
/// Null sources are mapped to default without invoking the conversion (library convention).
/// User conversions cannot be translated to SQL and are rejected inside <c>Project()</c> queries.
/// </remarks>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = false)]
public sealed class FusionMapperConversionAttribute : Attribute
{
}
