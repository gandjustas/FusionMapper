using System.Collections.Immutable;
using Microsoft.CodeAnalysis;

#pragma warning disable MA0048 // Shared matching core: several related types intentionally co-located for linking into the tool.

namespace FusionMapper.SourceGenerator;

// Pure convention-matching core shared by the source generator and the migration tool.
// Linked into both assemblies so name resolution stays identical. No caches, no diagnostics.
internal sealed record ReadableMember(string Name, ITypeSymbol Type);

internal sealed record ResolvedPath(ImmutableArray<ResolvedSegment> Segments, ITypeSymbol FinalType);

internal sealed record ResolvedSegment(string Name, ITypeSymbol Type);

internal static class MemberResolution
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ITypeSymbol, System.Runtime.CompilerServices.StrongBox<ImmutableArray<ReadableMember>>> ReadableCache = new();

    public static ImmutableArray<ReadableMember> GetReadableMembers(ITypeSymbol type)
        => ReadableCache.GetValue(type, static t => new System.Runtime.CompilerServices.StrongBox<ImmutableArray<ReadableMember>>(ComputeReadableMembers(t))).Value;

    private static ImmutableArray<ReadableMember> ComputeReadableMembers(ITypeSymbol type)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = ImmutableArray.CreateBuilder<ReadableMember>();

        foreach (var currentType in GetTypeAndBaseTypes(type))
        {
            foreach (var property in currentType.GetMembers().OfType<IPropertySymbol>())
            {
                if (property.IsStatic || property.Parameters.Length > 0 || property.GetMethod is null)
                    continue;
                if (!IsAccessible(property) || !IsAccessible(property.GetMethod))
                    continue;
                if (!seen.Add(property.Name))
                    continue;
                result.Add(new ReadableMember(property.Name, property.Type));
            }

            foreach (var field in currentType.GetMembers().OfType<IFieldSymbol>())
            {
                if (field.IsStatic || !IsAccessible(field) || !seen.Add(field.Name))
                    continue;
                result.Add(new ReadableMember(field.Name, field.Type));
            }
        }

        return result.ToImmutable();
    }

    // Writable target members with the same accessibility rules the generator uses
    // (excludes indexers, requires an accessible setter; fields must be non-const/non-readonly).
    public static IEnumerable<ISymbol> GetWritableMembers(ITypeSymbol type)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var currentType in GetTypeAndBaseTypes(type))
        {
            foreach (var property in currentType.GetMembers().OfType<IPropertySymbol>())
            {
                if (property.IsStatic || property.Parameters.Length > 0 || property.SetMethod is null)
                    continue;
                if (!IsAccessible(property) || !IsAccessible(property.SetMethod))
                    continue;
                if (seen.Add(property.Name))
                    yield return property;
            }

            foreach (var field in currentType.GetMembers().OfType<IFieldSymbol>())
            {
                if (field.IsStatic || field.IsConst || field.IsReadOnly || !IsAccessible(field))
                    continue;
                if (seen.Add(field.Name))
                    yield return field;
            }
        }
    }

    public static bool TryResolveExactOrCaseInsensitive(ITypeSymbol sourceType, string suffix, out ResolvedPath path)
    {
        path = default!;
        if (string.IsNullOrEmpty(suffix))
            return false;

        var cleanSuffix = suffix.TrimStart('_');
        var members = GetReadableMembers(sourceType);

        var exact = members.FirstOrDefault(m => m.Name == cleanSuffix || m.Name == suffix);
        if (exact is { Name: { }, Type: { } exactType })
        {
            path = new ResolvedPath([new ResolvedSegment(exact.Name, exactType)], exactType);
            return true;
        }

        var caseInsensitive = members.FirstOrDefault(m => string.Equals(m.Name, cleanSuffix, StringComparison.OrdinalIgnoreCase));
        if (caseInsensitive is { Name: { }, Type: { } caseInsensitiveType })
        {
            path = new ResolvedPath([new ResolvedSegment(caseInsensitive.Name, caseInsensitiveType)], caseInsensitiveType);
            return true;
        }

        return false;
    }

    public static bool TryResolveFlattenedPath(ITypeSymbol sourceType, string suffix, out ResolvedPath path)
    {
        path = default!;
        if (string.IsNullOrEmpty(suffix))
            return false;

        var cleanSuffix = suffix.TrimStart('_');
        var members = GetReadableMembers(sourceType);

        var exact = members.FirstOrDefault(m => m.Name == cleanSuffix || m.Name == suffix);
        if (exact is { Name: { }, Type: { } exactType })
        {
            path = new ResolvedPath([new ResolvedSegment(exact.Name, exactType)], exactType);
            return true;
        }

        var caseInsensitive = members.FirstOrDefault(m => string.Equals(m.Name, cleanSuffix, StringComparison.OrdinalIgnoreCase));
        if (caseInsensitive is { Name: { }, Type: { } caseInsensitiveType })
        {
            path = new ResolvedPath([new ResolvedSegment(caseInsensitive.Name, caseInsensitiveType)], caseInsensitiveType);
            return true;
        }

        foreach (var member in members.OrderByDescending(m => m.Name.Length))
        {
            if (!cleanSuffix.StartsWith(member.Name, StringComparison.OrdinalIgnoreCase) || cleanSuffix.Length <= member.Name.Length)
                continue;
            var remainingSuffix = cleanSuffix[member.Name.Length..];
            if (!TryResolveFlattenedPath(member.Type, remainingSuffix, out var nestedPath))
                continue;
            path = new ResolvedPath([new ResolvedSegment(member.Name, member.Type), .. nestedPath.Segments], nestedPath.FinalType);
            return true;
        }

        return false;
    }

    public static IEnumerable<ITypeSymbol> GetTypeAndBaseTypes(ITypeSymbol type)
    {
        for (var current = type; current is not null; current = current.BaseType)
            yield return current;
    }

    public static bool IsAccessible(ISymbol symbol) => symbol.DeclaredAccessibility == Accessibility.Public;
}
