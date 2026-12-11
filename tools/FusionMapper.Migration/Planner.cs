using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace FusionMapper.Migration;

public sealed class AttributePlan
{
    public required string TargetType { get; init; }
    public required string MemberName { get; init; }
    public required string Kind { get; init; }
    public string? Path { get; init; }
    public required INamedTypeSymbol TargetSymbol { get; init; }
}

public static class Planner
{
    public static List<AttributePlan> Plan(List<MapPair> allPairs, List<MapPair> modulePairs)
    {
        var byTarget = allPairs.ToLookup(p => p.TargetType);
        foreach (var pair in modulePairs)
        {
            if (pair.Flags.Count > 0)
            { pair.ManualReason = "flags:" + string.Join(",", pair.Flags.Select(f => f.Split(':')[0]).Distinct()); continue; }
            if (pair.NullSkipAll)
            { pair.ManualReason = "null-skip-all"; continue; }
            if (pair.Configs.Any(c => c.Kind == ConfigKind.Manual))
            { pair.ManualReason = "manual-configs"; continue; }
            if (pair.SourceSymbol is null || pair.TargetSymbol is null)
            { pair.ManualReason = "unresolved-types"; continue; }

            var configured = new HashSet<string>(pair.Configs.Select(c => c.MemberName), StringComparer.OrdinalIgnoreCase);

            if (pair.Whitelist)
            {
                foreach (var m in ConventionMatcher.GetWritableMembers(pair.TargetSymbol))
                {
                    if (configured.Contains(m.Name))
                        continue;
                    if (ConventionMatcher.HasConventionMatch(pair.SourceSymbol, m.Name))
                    { pair.ManualReason = $"whitelist-match:{m.Name}"; break; }
                }
                if (pair.ManualReason is not null)
                    continue;
            }

            foreach (var cfg in pair.Configs)
            {
                if (cfg.Kind == ConfigKind.Identity)
                    continue;
                if (!ConventionMatcher.IsDeclaredOn(pair.TargetSymbol, cfg.MemberName))
                {
                    if (cfg.Kind == ConfigKind.Ignore && !ConventionMatcher.HasConventionMatch(pair.SourceSymbol, cfg.MemberName))
                        continue;
                    pair.ManualReason = $"inherited-member:{cfg.MemberName}";
                    break;
                }
                if (!CanPlaceAttribute(pair.TargetSymbol, cfg.MemberName))
                { pair.ManualReason = $"record-or-unsupported-member:{cfg.MemberName}"; break; }
                if (cfg.Kind == ConfigKind.Ignore)
                {
                    if (ConventionMatcher.HasConventionMatch(pair.SourceSymbol, cfg.MemberName))
                        pair.AttributesNeeded.Add($"Ignore:{cfg.MemberName}");
                }
                else if (cfg.Kind == ConfigKind.ExplicitPath)
                {
                    pair.AttributesNeeded.Add($"Property:{cfg.MemberName}:{cfg.Path}");
                }
            }
        }

        var candidates = new Dictionary<(string Target, string Member), AttributePlan>();
        var requesters = new Dictionary<(string Target, string Member), List<MapPair>>();
        var blocked = new HashSet<(string, string)>();

        foreach (var pair in modulePairs.Where(p => p.ManualReason is null))
        {
            foreach (var a in pair.AttributesNeeded)
            {
                var parts = a.Split(':', 3);
                var key = (pair.TargetType, parts[1]);
                var kind = parts[0];
                var path = parts.Length > 2 ? parts[2] : null;
                if (blocked.Contains(key))
                { pair.ManualReason = $"attr-conflict:{parts[1]}"; continue; }
                if (candidates.TryGetValue(key, out var existing))
                {
                    if (existing.Kind != kind || existing.Path != path)
                    {
                        blocked.Add(key);
                        candidates.Remove(key);
                        foreach (var p in requesters[key])
                            p.ManualReason = $"attr-conflict:{parts[1]}";
                        pair.ManualReason = $"attr-conflict:{parts[1]}";
                    }
                    else
                    {
                        requesters[key].Add(pair);
                    }
                }
                else
                {
                    candidates[key] = new AttributePlan
                    {
                        TargetType = pair.TargetType,
                        MemberName = parts[1],
                        Kind = kind,
                        Path = path,
                        TargetSymbol = pair.TargetSymbol!,
                    };
                    requesters[key] = [pair];
                }
            }
        }

        foreach (var (key, plan) in candidates.ToList())
        {
            var conflict = false;
            foreach (var other in byTarget[key.Target])
            {
                var cfg = other.Configs.FirstOrDefault(c => string.Equals(c.MemberName, key.Member, StringComparison.OrdinalIgnoreCase));
                if (cfg is not null)
                {
                    if (plan.Kind == "Property" && (cfg.Kind != ConfigKind.ExplicitPath || cfg.Path != plan.Path))
                    { conflict = true; break; }
                    if (plan.Kind == "Ignore" && cfg.Kind != ConfigKind.Ignore)
                    { conflict = true; break; }
                }
                else
                {
                    if (other.SourceSymbol is null)
                    { conflict = true; break; }
                    if (plan.Kind == "Ignore" && ConventionMatcher.HasConventionMatch(other.SourceSymbol, key.Member))
                    { conflict = true; break; }
                    if (plan.Kind == "Property"
                        && (ConventionMatcher.HasConventionMatch(other.SourceSymbol, key.Member)
                            || (plan.Path is not null && ConventionMatcher.ResolvePath(other.SourceSymbol, plan.Path))))
                    { conflict = true; break; }
                }
            }
            if (conflict)
            {
                candidates.Remove(key);
                foreach (var p in requesters[key])
                    p.ManualReason = $"attr-conflict-global:{key.Member}";
            }
        }

        return candidates.Values.ToList();
    }

    private static bool CanPlaceAttribute(INamedTypeSymbol target, string memberName)
    {
        var member = target.GetMembers().FirstOrDefault(m =>
            (m is IPropertySymbol or IFieldSymbol) && string.Equals(m.Name, memberName, StringComparison.OrdinalIgnoreCase));
        if (member is null)
            return false;
        return member.DeclaringSyntaxReferences.Length > 0
            && member.DeclaringSyntaxReferences.All(r => r.GetSyntax() is PropertyDeclarationSyntax or VariableDeclaratorSyntax);
    }
}
