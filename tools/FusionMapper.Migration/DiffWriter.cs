using DiffPlex;
using DiffPlex.Model;
using System.Text;

namespace FusionMapper.Migration;

// Produces a unified diff for a changed file. DiffPlex computes the line diff (DiffBlocks);
// hunks are formatted with accurate old/new line numbers from the source arrays.
internal static class DiffWriter
{
    public static string UnifiedDiff(string path, string before, string after, int context = 3)
    {
        var oldLines = SplitLines(before);
        var newLines = SplitLines(after);
        var model = new Differ().CreateLineDiffs(before, after, ignoreWhitespace: false);

        var sb = new StringBuilder();
        sb.Append("--- a/").AppendLine(path);
        sb.Append("+++ b/").AppendLine(path);

        var ops = BuildOps(model, oldLines.Length);
        var changeIndices = new List<int>();
        for (var i = 0; i < ops.Count; i++)
            if (ops[i].Kind != ' ')
                changeIndices.Add(i);
        if (changeIndices.Count == 0)
            return sb.ToString();

        foreach (var (start, end) in GroupHunks(changeIndices, ops.Count, context))
        {
            int oldStart = -1, newStart = -1, oldCount = 0, newCount = 0;
            var body = new StringBuilder();
            for (var i = start; i <= end; i++)
            {
                var (kind, oi, ni) = ops[i];
                if (kind == ' ')
                {
                    if (oldStart < 0) { oldStart = oi + 1; newStart = ni + 1; }
                    body.Append(' ').AppendLine(oldLines[oi]);
                    oldCount++; newCount++;
                }
                else if (kind == '-')
                {
                    if (oldStart < 0) { oldStart = oi + 1; newStart = NextNew(ops, i); }
                    body.Append('-').AppendLine(oldLines[oi]);
                    oldCount++;
                }
                else
                {
                    if (oldStart < 0) { oldStart = NextOld(ops, i); newStart = ni + 1; }
                    body.Append('+').AppendLine(newLines[ni]);
                    newCount++;
                }
            }
            sb.Append("@@ -").Append(oldStart).Append(',').Append(oldCount)
              .Append(" +").Append(newStart).Append(',').Append(newCount).AppendLine(" @@");
            sb.Append(body);
        }
        return sb.ToString();
    }

    private static List<(char Kind, int Old, int New)> BuildOps(DiffResult model, int oldTotal)
    {
        var ops = new List<(char, int, int)>();
        int oldPos = 0, newPos = 0;
        foreach (var b in model.DiffBlocks)
        {
            while (oldPos < b.DeleteStartA)
            {
                ops.Add((' ', oldPos, newPos));
                oldPos++; newPos++;
            }
            for (var i = 0; i < b.DeleteCountA; i++)
                ops.Add(('-', b.DeleteStartA + i, -1));
            for (var i = 0; i < b.InsertCountB; i++)
                ops.Add(('+', -1, b.InsertStartB + i));
            oldPos = b.DeleteStartA + b.DeleteCountA;
            newPos = b.InsertStartB + b.InsertCountB;
        }
        while (oldPos < oldTotal)
        {
            ops.Add((' ', oldPos, newPos));
            oldPos++; newPos++;
        }
        return ops;
    }

    private static int NextNew(List<(char Kind, int Old, int New)> ops, int i)
    {
        for (var j = i; j < ops.Count; j++)
            if (ops[j].New >= 0)
                return ops[j].New + 1;
        return 1;
    }

    private static int NextOld(List<(char Kind, int Old, int New)> ops, int i)
    {
        for (var j = i; j < ops.Count; j++)
            if (ops[j].Old >= 0)
                return ops[j].Old + 1;
        return 1;
    }

    private static List<(int Start, int End)> GroupHunks(List<int> changeIndices, int total, int context)
    {
        var hunks = new List<(int, int)>();
        var start = Math.Max(0, changeIndices[0] - context);
        var end = Math.Min(total - 1, changeIndices[0] + context);
        for (var k = 1; k < changeIndices.Count; k++)
        {
            var cs = Math.Max(0, changeIndices[k] - context);
            var ce = Math.Min(total - 1, changeIndices[k] + context);
            if (cs <= end + 1)
                end = Math.Max(end, ce);
            else
            {
                hunks.Add((start, end));
                start = cs;
                end = ce;
            }
        }
        hunks.Add((start, end));
        return hunks;
    }

    private static string[] SplitLines(string text) => text.Replace("\r\n", "\n").Split('\n');
}
