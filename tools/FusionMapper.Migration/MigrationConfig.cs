namespace FusionMapper.Migration;

/// <summary>
/// Tool configuration. Everything repo-specific lives here (or in a JSON config file),
/// never in the engine code. Bound from JSON via Microsoft.Extensions.Configuration.
/// </summary>
public sealed class MigrationConfig
{
    public string? Solution { get; set; }
    public string? Scope { get; set; }
    public string Output { get; set; } = "out";
    public string GeneratedNamespace { get; set; } = "FusionMapper.Migration.Generated";
    public string GeneratedClassName { get; set; } = "FusionConversions";
    public string ConversionFileName { get; set; } = "FusionConversions.g.cs";
    public string FusionMapperPackageVersion { get; set; } = "1.1.2";
    public bool SuppressUnmappedWarnings { get; set; } = true;
    public List<ExtensionHandler> Extensions { get; set; } = [];
}

/// <summary>
/// Declarative description of a custom AutoMapper extension method's effect, so the
/// engine can expand it without knowing the repository. Matched by fully-qualified
/// method name (containing type + method), resolved against the project's symbols.
/// </summary>
public sealed class ExtensionHandler
{
    public string Method { get; set; } = "";
    public ExtensionEffect Effect { get; set; } = ExtensionEffect.Flag;
    public List<string> Members { get; set; } = [];
}

public enum ExtensionEffect
{
    Flag,
    IgnoreMembers,
    Whitelist,
    NullSkipAll,
    NoOp,
}
