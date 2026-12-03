namespace FusionMapper.SourceGenerator;

// Общий ранжировщик кандидатов для сообщений диагностики и для CodeFix'ов исправления пути.
// Файл линкуется в обе сборки, чтобы порядок предложений совпадал.
internal static class MemberNameSimilarity
{
    public static IEnumerable<string> RankClosest(string target, IEnumerable<string> candidates, int take)
    {
        return candidates
            .Select(candidate => (Name: candidate, Distance: Distance(target, candidate)))
            .OrderBy(pair => pair.Distance)
            .ThenBy(pair => pair.Name, StringComparer.Ordinal)
            .Take(take)
            .Select(pair => pair.Name);
    }

    public static int Distance(string left, string right)
    {
        if (left.Length == 0) return right.Length;
        if (right.Length == 0) return left.Length;

        var previous = new int[right.Length + 1];
        var current = new int[right.Length + 1];

        for (var j = 0; j <= right.Length; j++)
        {
            previous[j] = j;
        }

        for (var i = 1; i <= left.Length; i++)
        {
            current[0] = i;

            for (var j = 1; j <= right.Length; j++)
            {
                var substitution = previous[j - 1] + (char.ToLowerInvariant(left[i - 1]) == char.ToLowerInvariant(right[j - 1]) ? 0 : 1);
                current[j] = Math.Min(Math.Min(current[j - 1] + 1, previous[j] + 1), substitution);
            }

            (previous, current) = (current, previous);
        }

        return previous[right.Length];
    }
}
