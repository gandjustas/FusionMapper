using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;
using FusionMapper;

namespace FusionMapper.Testing;

/// <summary>
/// Reflection-based mapping coverage check for the runtime fallback path (.NET 8 or
/// interceptors disabled), where pairs the generator could not produce are built at runtime.
/// Name-based approximation of the generator conventions: exact, case-insensitive,
/// leading-underscore, flattened paths and collection aggregates (ItemsCount, ItemsValueSum,
/// ItemsNameFirstOrDefault); <c>[FusionMapperIgnore]</c> and <c>[FusionMapperProperty]</c>
/// are honored. Type compatibility is not checked here — the compile-time diagnostics
/// (FMAP001) and the runtime mapper own that.
/// </summary>
public static class MappingCoverage
{
    public static IReadOnlyList<string> GetUnmappedMembers<TSource, TTarget>() =>
        GetUnmappedMembers(typeof(TSource), typeof(TTarget));

    public static IReadOnlyList<string> GetUnmappedMembers(Type source, Type target)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);

        var unmapped = new List<string>();

        foreach (var member in GetWritableTargetMembers(target))
        {
            if (member.GetCustomAttribute<FusionMapperIgnoreAttribute>() is not null)
            {
                continue;
            }

            // Runtime honors the attribute only for a non-empty path (MappingBuilder.GetMemberSourceAccess);
            // an empty path falls back to name matching there, so it must here too.
            if (member.GetCustomAttribute<FusionMapperPropertyAttribute>() is { SourcePath.Length: > 0 } explicitPath)
            {
                if (!ResolvesExplicitPath(source, explicitPath.SourcePath))
                {
                    unmapped.Add(member.Name);
                }

                continue;
            }

            if (!HasNameMatch(source, member.Name))
            {
                unmapped.Add(member.Name);
            }
        }

        return unmapped;
    }

    public static void AssertAllMembersMapped<TSource, TTarget>()
    {
        var unmapped = GetUnmappedMembers<TSource, TTarget>();
        if (unmapped.Count > 0)
        {
            throw new MappingCoverageException(typeof(TSource), typeof(TTarget), unmapped);
        }
    }

    // Dedup via seen.Add is a side effect inside an iterator; Where would defer it.
    private static IEnumerable<MemberInfo> GetWritableTargetMembers(Type target)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);

        for (var current = target; current is not null && current != typeof(object); current = current.BaseType)
        {
            var properties = current
                .GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .Where(static p => p.SetMethod is { IsPublic: true } &&
                    p.GetCustomAttribute<CompilerGeneratedAttribute>() is null);

            foreach (var property in properties)
            {
                if (seen.Add(property.Name))
                {
                    yield return property;
                }
            }

            var fields = current
                .GetFields(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .Where(static f => !f.IsInitOnly && !f.IsLiteral &&
                    f.GetCustomAttribute<CompilerGeneratedAttribute>() is null);

            foreach (var field in fields)
            {
                if (seen.Add(field.Name))
                {
                    yield return field;
                }
            }
        }
    }

    private static List<MemberInfo> GetReadableSourceMembers(Type source)
    {
        var members = new List<MemberInfo>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        for (var current = source; current is not null && current != typeof(object); current = current.BaseType)
        {
            var properties = current
                .GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .Where(static p => p.GetMethod is { IsPublic: true });

            foreach (var property in properties)
            {
                if (seen.Add(property.Name))
                {
                    members.Add(property);
                }
            }

            var fields = current
                .GetFields(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .Where(static f => !f.IsLiteral);

            foreach (var field in fields)
            {
                if (seen.Add(field.Name))
                {
                    members.Add(field);
                }
            }
        }

        return members;
    }
    // Рекурсия завершается сама: каждый уровень flattening потребляет хотя бы один символ
    // имени цели (как и в генераторе), поэтому cycle-guard по типам не нужен.
    private static bool HasNameMatch(Type source, string targetName)
    {
        var cleanName = targetName.TrimStart('_');
        if (cleanName.Length == 0)
        {
            return false;
        }

        var members = GetReadableSourceMembers(source);

        if (members.Any(m => m.Name == cleanName || m.Name == targetName) ||
            members.Any(m => string.Equals(m.Name, cleanName, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        foreach (var member in members.OrderByDescending(static m => m.Name.Length))
        {
            if (cleanName.Length <= member.Name.Length ||
                !cleanName.StartsWith(member.Name, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var rest = cleanName[member.Name.Length..];
            var memberType = GetMemberType(member);

            // Collection-aggregate convention (generator step 2 / runtime GetSourceMemberCollection):
            // ItemsCount, ItemsValueSum, ItemsNameFirstOrDefault, CustomerAddressesFirstOrDefaultCity.
            // Рекурсия по flattening ниже сама доносит агрегаты через вложенные префиксы.
            if (TryGetCollectionElementType(memberType, out var elementType) &&
                MatchesAggregate(elementType, rest))
            {
                return true;
            }

            if (HasNameMatch(memberType, rest))
            {
                return true;
            }
        }

        return false;
    }

    // Зеркало CollectionOperations из src/FusionMapper/MappingBuilder.cs и AggregateSuffixes
    // генератора: имя цели = <коллекция>[<член элемента>]<операция>[<хвост селектора>].
    private static readonly string[] CollectionOperations =
    [
        "FirstOrDefault", "LastOrDefault", "First", "Last", "Count",
        "Average", "Sum", "Max", "Min", "Any", "All"
    ];

    private static bool MatchesAggregate(Type elementType, string suffix)
    {
        foreach (var op in CollectionOperations)
        {
            // ItemsCount
            if (string.Equals(suffix, op, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            // ItemsValueSum / ItemsNameFirstOrDefault
            if (suffix.Length > op.Length &&
                suffix.EndsWith(op, StringComparison.OrdinalIgnoreCase) &&
                HasNameMatch(elementType, suffix[..^op.Length]))
            {
                return true;
            }

            // ItemsFirstOrDefaultCity
            if (suffix.Length > op.Length &&
                suffix.StartsWith(op, StringComparison.OrdinalIgnoreCase) &&
                HasNameMatch(elementType, suffix[op.Length..]))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryGetCollectionElementType(Type type, [NotNullWhen(true)] out Type? elementType)
    {
        elementType = null;

        // string — IEnumerable<char>, но коллекцией для маппинга не считается (как в генераторе).
        if (type == typeof(string))
        {
            return false;
        }

        if (type.IsArray)
        {
            elementType = type.GetElementType();
            return elementType is not null;
        }

        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IEnumerable<>))
        {
            elementType = type.GetGenericArguments()[0];
            return true;
        }

        foreach (var iface in type.GetInterfaces())
        {
            if (iface.IsGenericType && iface.GetGenericTypeDefinition() == typeof(IEnumerable<>))
            {
                elementType = iface.GetGenericArguments()[0];
                return true;
            }
        }

        return false;
    }

    private static bool ResolvesExplicitPath(Type source, string path)
    {
        var current = source;

        foreach (var rawSegment in path.Split('.'))
        {
            var segment = rawSegment.Trim();
            if (segment.Length == 0)
            {
                return false;
            }

            var cleanSegment = segment.TrimStart('_');
            var members = GetReadableSourceMembers(current);

            var match = members.FirstOrDefault(m => m.Name == segment)
                ?? members.FirstOrDefault(m => string.Equals(m.Name, segment, StringComparison.OrdinalIgnoreCase))
                ?? members.FirstOrDefault(m => m.Name == cleanSegment)
                ?? members.FirstOrDefault(m => string.Equals(m.Name, cleanSegment, StringComparison.OrdinalIgnoreCase));

            if (match is null)
            {
                return false;
            }

            current = GetMemberType(match);
        }

        return true;
    }

    private static Type GetMemberType(MemberInfo member) => member switch
    {
        PropertyInfo property => property.PropertyType,
        FieldInfo field => field.FieldType,
        _ => throw new ArgumentException($"Unsupported member kind: {member.MemberType}", nameof(member))
    };
}