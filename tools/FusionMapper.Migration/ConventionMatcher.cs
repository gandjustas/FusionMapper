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
        => MemberResolution.GetWritableMembers(type).ToList();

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
