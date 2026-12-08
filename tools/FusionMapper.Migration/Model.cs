using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using System.Text.Json.Serialization;

namespace FusionMapper.Migration;

public enum ConfigKind
{
    Identity,
    ExplicitPath,
    Ignore,
    Manual,
}

public sealed class MemberConfig
{
    public required string MemberName { get; init; }
    public required ConfigKind Kind { get; init; }
    public string? Path { get; init; }
    public string? CodeText { get; init; }
    public string? Reason { get; init; }
    [JsonIgnore]
    public SyntaxNode? ValueSyntax { get; set; }
}

public sealed class MapPair
{
    public required string SourceType { get; init; }
    public required string TargetType { get; init; }
    public required string ProjectName { get; init; }
    public required string FilePath { get; init; }
    public required int Line { get; init; }
    public required string ProfileName { get; init; }
    public List<MemberConfig> Configs { get; set; } = [];
    public List<string> Flags { get; set; } = [];
    public bool Whitelist { get; set; }
    public bool NullSkipAll { get; set; }
    public string? ManualReason { get; set; }
    public string? IncludeBaseSource { get; set; }
    public string? IncludeBaseTarget { get; set; }
    public List<string> AttributesNeeded { get; } = [];

    [JsonIgnore]
    public INamedTypeSymbol? SourceSymbol { get; set; }
    [JsonIgnore]
    public INamedTypeSymbol? TargetSymbol { get; set; }
    [JsonIgnore]
    public ClassDeclarationSyntax? ProfileSyntax { get; set; }
    [JsonIgnore]
    public InvocationExpressionSyntax? CreateMapSyntax { get; set; }

    public bool IsSimple => Flags.Count == 0 && Configs.All(c => c.Kind != ConfigKind.Manual);
    public string Key => $"{SourceType} -> {TargetType}";
}

public static class TypeNames
{
    public static readonly SymbolDisplayFormat Format = new(
        typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypesAndNamespaces,
        genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters);

    public static string Of(ITypeSymbol type) => type.ToDisplayString(Format);
}
