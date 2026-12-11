using Microsoft.CodeAnalysis;

namespace FusionMapper.Migration;

/// <summary>
/// Resolves the AutoMapper fluent API from the assembly a project actually references,
/// so the tool adapts to any AutoMapper version (13+) without hardcoded method names.
/// </summary>
public sealed class AutoMapperApi
{
    private readonly HashSet<IMethodSymbol> _fluentMethods;
    private readonly HashSet<IMethodSymbol> _memberOptionMethods;
    private readonly HashSet<IMethodSymbol> _mapMethods;

    public INamedTypeSymbol Profile { get; }
    public INamedTypeSymbol? Mapper { get; }
    public INamedTypeSymbol? MapperBase { get; }
    public INamedTypeSymbol? MappingExpression { get; }
    public INamedTypeSymbol? MemberConfigurationExpression { get; }
    public AssemblyIdentity AutoMapperAssembly { get; }
    public Version Version { get; }

    private AutoMapperApi(
        INamedTypeSymbol profile,
        INamedTypeSymbol? mapper,
        INamedTypeSymbol? mapperBase,
        INamedTypeSymbol? mappingExpression,
        INamedTypeSymbol? memberConfigurationExpression,
        AssemblyIdentity assembly,
        Version version,
        HashSet<IMethodSymbol> fluentMethods,
        HashSet<IMethodSymbol> memberOptionMethods,
        HashSet<IMethodSymbol> mapMethods)
    {
        Profile = profile;
        Mapper = mapper;
        MapperBase = mapperBase;
        MappingExpression = mappingExpression;
        MemberConfigurationExpression = memberConfigurationExpression;
        AutoMapperAssembly = assembly;
        Version = version;
        _fluentMethods = fluentMethods;
        _memberOptionMethods = memberOptionMethods;
        _mapMethods = mapMethods;
    }

    public static AutoMapperApi? Resolve(Compilation compilation)
    {
        var profile = compilation.GetTypeByMetadataName("AutoMapper.Profile");
        if (profile is null)
            return null;

        var assembly = profile.ContainingAssembly;
        var version = assembly.Identity.Version;

        var mapper = compilation.GetTypeByMetadataName("AutoMapper.IMapper");
        var mapperBase = compilation.GetTypeByMetadataName("AutoMapper.IMapperBase");
        var mappingExpression = compilation.GetTypeByMetadataName("AutoMapper.IMappingExpression`2");
        var memberConfig = compilation.GetTypeByMetadataName("AutoMapper.IMemberConfigurationExpression`3");

        var fluent = new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default);
        if (mappingExpression is not null)
        {
            foreach (var m in mappingExpression.GetMembers().OfType<IMethodSymbol>())
                fluent.Add(m.OriginalDefinition);
        }

        var memberOptions = new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default);
        if (memberConfig is not null)
        {
            foreach (var m in memberConfig.GetMembers().OfType<IMethodSymbol>())
                memberOptions.Add(m.OriginalDefinition);
        }

        var mapMethods = new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default);
        if (mapperBase is not null)
        {
            foreach (var m in mapperBase.GetMembers("Map").OfType<IMethodSymbol>())
                mapMethods.Add(m.OriginalDefinition);
        }

        return new AutoMapperApi(profile, mapper, mapperBase, mappingExpression, memberConfig,
            assembly.Identity, version, fluent, memberOptions, mapMethods);
    }

    // True when the method is one of IMapperBase's Map overloads (resolved by symbol, not name).
    public bool IsMapMethod(IMethodSymbol method)
        => _mapMethods.Contains(method.OriginalDefinition)
           || (method.ReducedFrom is not null && _mapMethods.Contains(method.ReducedFrom.OriginalDefinition));

    /// <summary>True when the method is declared by the referenced AutoMapper assembly itself.</summary>
    public bool IsAutoMapperMethod(IMethodSymbol method)
    {
        var original = method.OriginalDefinition;
        if (_fluentMethods.Contains(original) || _memberOptionMethods.Contains(original))
            return true;
        var reduced = method.ReducedFrom?.OriginalDefinition;
        if (reduced is not null && (_fluentMethods.Contains(reduced) || _memberOptionMethods.Contains(reduced)))
            return true;
        return original.ContainingAssembly.Identity.Equals(AutoMapperAssembly);
    }

    /// <summary>Classifies a fluent chain call by its resolved symbol, not by source text.</summary>
    public FluentCallKind ClassifyFluentCall(IMethodSymbol method)
    {
        var name = method.Name;
        if (!IsAutoMapperMethod(method))
            return FluentCallKind.Extension;

        return name switch
        {
            "CreateMap" => FluentCallKind.CreateMap,
            "ForMember" => FluentCallKind.ForMember,
            "ForPath" => FluentCallKind.ForPath,
            "ForAllMembers" => FluentCallKind.ForAllMembers,
            "ForAllOtherMembers" => FluentCallKind.ForAllOtherMembers,
            "ReverseMap" => FluentCallKind.ReverseMap,
            "IncludeBase" => FluentCallKind.IncludeBase,
            "Include" => FluentCallKind.Include,
            "AfterMap" => FluentCallKind.AfterMap,
            "BeforeMap" => FluentCallKind.BeforeMap,
            "ConstructUsing" => FluentCallKind.ConstructUsing,
            "ConvertUsing" => FluentCallKind.ConvertUsing,
            "As" => FluentCallKind.As,
            "MaxDepth" => FluentCallKind.MaxDepth,
            "PreserveReferences" => FluentCallKind.PreserveReferences,
            "DisableConstructorMapping" => FluentCallKind.DisableConstructorMapping,
            "IgnoreAllPropertiesWithAnInaccessibleSetter" => FluentCallKind.IgnoreInaccessible,
            _ => FluentCallKind.OtherApi,
        };
    }

    public MemberOptionKind ClassifyMemberOption(IMethodSymbol method)
    {
        if (!IsAutoMapperMethod(method))
            return MemberOptionKind.Extension;

        return method.Name switch
        {
            "Ignore" => MemberOptionKind.Ignore,
            "MapFrom" => MemberOptionKind.MapFrom,
            "Condition" => MemberOptionKind.Condition,
            "PreCondition" => MemberOptionKind.PreCondition,
            "NullSubstitute" => MemberOptionKind.NullSubstitute,
            "ResolveUsing" => MemberOptionKind.ResolveUsing,
            "UseDestinationValue" => MemberOptionKind.UseDestinationValue,
            "AllowNull" => MemberOptionKind.AllowNull,
            "AddTransform" => MemberOptionKind.AddTransform,
            "ExplicitExpansion" => MemberOptionKind.ExplicitExpansion,
            _ => MemberOptionKind.OtherApi,
        };
    }

    public bool IsMapperType(ITypeSymbol? type)
    {
        if (type is null)
            return false;
        if (Mapper is not null && SymbolEqualityComparer.Default.Equals(type, Mapper))
            return true;
        if (MapperBase is not null && SymbolEqualityComparer.Default.Equals(type, MapperBase))
            return true;
        if (MapperBase is not null && type.AllInterfaces.Any(i => SymbolEqualityComparer.Default.Equals(i, MapperBase)))
            return true;
        return false;
    }

    public bool DerivesFromProfile(INamedTypeSymbol type)
    {
        var b = type.BaseType;
        while (b is not null)
        {
            if (SymbolEqualityComparer.Default.Equals(b, Profile))
                return true;
            b = b.BaseType;
        }
        return false;
    }
}

public enum FluentCallKind
{
    CreateMap,
    ForMember,
    ForPath,
    ForAllMembers,
    ForAllOtherMembers,
    ReverseMap,
    IncludeBase,
    Include,
    AfterMap,
    BeforeMap,
    ConstructUsing,
    ConvertUsing,
    As,
    MaxDepth,
    PreserveReferences,
    DisableConstructorMapping,
    IgnoreInaccessible,
    OtherApi,
    Extension,
}

public enum MemberOptionKind
{
    Ignore,
    MapFrom,
    Condition,
    PreCondition,
    NullSubstitute,
    ResolveUsing,
    UseDestinationValue,
    AllowNull,
    AddTransform,
    ExplicitExpansion,
    OtherApi,
    Extension,
}
