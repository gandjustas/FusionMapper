namespace FusionMapper;

/// <summary>
/// Specifies an explicit source member path for the target member, overriding name-based conventions.
/// Supports dotted nested paths, e.g. <c>[FusionMapperProperty("Customer.Address.City")]</c>.
/// Also applies to the matching constructor parameter (positional records).
/// </summary>
/// <remarks>
/// If the path cannot be resolved on the source type, or its final type cannot be mapped to the
/// member type, the generator reports FMAP011. Combining with <see cref="FusionMapperIgnoreAttribute"/>
/// suppresses the error and leaves the member unmapped.
/// </remarks>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field, AllowMultiple = false, Inherited = true)]
public sealed class FusionMapperPropertyAttribute : Attribute
{
    public FusionMapperPropertyAttribute(string sourcePath)
    {
        SourcePath = sourcePath;
    }

    public string SourcePath { get; }
}
