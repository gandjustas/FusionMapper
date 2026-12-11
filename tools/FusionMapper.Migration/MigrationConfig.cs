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
    public string FusionMapperPackageVersion { get; set; } = "1.1.3";
    public bool SuppressUnmappedWarnings { get; set; } = true;
    // Opt-in: rewrite convention-based mapping calls inside expression trees (EF projections) to
    // Map().To<T>(). Off by default — projection translation must be validated against the real query provider.
    public bool MigrateProjections { get; set; }
    public List<ExtensionHandler> Extensions { get; set; } = [];

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(GeneratedNamespace))
            throw new InvalidOperationException("Config: GeneratedNamespace must not be empty.");
        if (string.IsNullOrWhiteSpace(GeneratedClassName))
            throw new InvalidOperationException("Config: GeneratedClassName must not be empty.");
        for (var i = 0; i < Extensions.Count; i++)
        {
            var ext = Extensions[i];
            if (string.IsNullOrWhiteSpace(ext.Method))
                throw new InvalidOperationException($"Config: extensions[{i}].Method must not be empty.");
            if (ext.Effect == ExtensionEffect.IgnoreMembers && ext.Members.Count == 0)
                throw new InvalidOperationException($"Config: extensions[{i}] ('{ext.Method}') uses IgnoreMembers but lists no Members.");
        }
    }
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
