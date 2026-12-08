using FusionMapper.SourceGenerator;
using Microsoft.CodeAnalysis;

namespace FusionMapper.Migration;

/// <summary>
/// Convention matching backed by FusionMapper's own <see cref="MemberResolution"/> core
/// (linked from the SourceGenerator), so the tool predicts exactly what the generator maps.
/// </summary>
internal static class ConventionMatcher
{
    public static System.Collections.Immutable.ImmutableArray<ReadableMember> GetReadableMembers(ITypeSymbol type)
        => MemberResolution.GetReadableMembers(type);

    public static List<ISymbol> GetWritableMembers(ITypeSymbol type)
    {
        var result = new List<ISymbol>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var current in MemberResolution.GetTypeAndBaseTypes(type))
        {
            foreach (var member in current.GetMembers())
            {
                if (member.IsStatic || member.DeclaredAccessibility != Accessibility.Public)
                    continue;
                if (member is IPropertySymbol { SetMethod: not null } prop)
                {
                    if (seen.Add(prop.Name))
                        result.Add(prop);
                }
                else if (member is IFieldSymbol { IsConst: false, IsReadOnly: false } field)
                {
                    if (seen.Add(field.Name))
                        result.Add(field);
                }
            }
        }
        return result;
    }

    public static bool HasConventionMatch(ITypeSymbol sourceType, string targetMemberName)
        => MemberResolution.TryResolveFlattenedPath(sourceType, targetMemberName, out _);

    public static bool ResolvePath(ITypeSymbol type, string path)
    {
        var current = type;
        foreach (var rawSegment in path.Split('.'))
        {
            var segment = rawSegment.Trim();
            if (segment.Length == 0 || current is null)
                return false;
            var clean = segment.TrimStart('_');
            var members = MemberResolution.GetReadableMembers(current);
            var match = members.FirstOrDefault(m => m.Name == segment)
                ?? members.FirstOrDefault(m => string.Equals(m.Name, segment, StringComparison.OrdinalIgnoreCase))
                ?? members.FirstOrDefault(m => m.Name == clean)
                ?? members.FirstOrDefault(m => string.Equals(m.Name, clean, StringComparison.OrdinalIgnoreCase));
            if (match is null)
                return false;
            current = match.Type;
        }
        return current is not null;
    }

    public static bool IsDeclaredOn(ITypeSymbol type, string memberName)
    {
        foreach (var member in type.GetMembers())
        {
            if (member is IPropertySymbol or IFieldSymbol
                && (string.Equals(member.Name, memberName, StringComparison.Ordinal)
                    || string.Equals(member.Name, memberName, StringComparison.OrdinalIgnoreCase)))
                return true;
        }
        return false;
    }
}
