using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace FusionMapper.Migration;

// Accumulates text edits per file and applies them in one descending-position pass.
// Encapsulates the edit state previously held in ApplyAsync closures.
internal sealed class EditBuffer
{
    private readonly Dictionary<string, List<TextEdit>> _edits = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, SyntaxTree> _trees = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _usingAdded = new(StringComparer.OrdinalIgnoreCase);

    public void AddEdit(string filePath, SyntaxTree tree, TextEdit edit)
    {
        if (!_edits.TryGetValue(filePath, out var list))
            _edits[filePath] = list = [];
        list.Add(edit);
        _trees[filePath] = tree;
    }

    public void AddRemoval(string filePath, SyntaxTree tree, int start, int end)
    {
        var text = tree.GetText();
        var firstLine = text.Lines.GetLineFromPosition(start);
        var lastLine = text.Lines.GetLineFromPosition(Math.Max(start, end - 1));
        var before = text.ToString(Microsoft.CodeAnalysis.Text.TextSpan.FromBounds(firstLine.Start, start));
        var after = text.ToString(Microsoft.CodeAnalysis.Text.TextSpan.FromBounds(end, lastLine.End));
        if (before.All(char.IsWhiteSpace) && after.All(char.IsWhiteSpace))
            AddEdit(filePath, tree, new TextEdit(firstLine.Start, lastLine.EndIncludingLineBreak - firstLine.Start, ""));
        else
            AddEdit(filePath, tree, new TextEdit(start, end - start, ""));
    }

    public void EnsureUsing(string filePath, SyntaxTree tree, SyntaxNode root)
    {
        if (_usingAdded.Contains(filePath))
            return;
        var usings = root.DescendantNodes().OfType<UsingDirectiveSyntax>().ToList();
        if (usings.Any(u => u.Name!.ToString() == "FusionMapper"))
        { _usingAdded.Add(filePath); return; }
        if (usings.Count > 0)
            AddEdit(filePath, tree, new TextEdit(usings[^1].Span.End, 0, "\r\nusing FusionMapper;"));
        else
            AddEdit(filePath, tree, new TextEdit(root.SpanStart, 0, "using FusionMapper;\r\n\r\n"));
        _usingAdded.Add(filePath);
    }

    public async Task<List<FileChange>> ApplyEditsAsync(bool apply, RewriteResult result)
    {
        var changes = new List<FileChange>();
        foreach (var (filePath, edits) in _edits)
        {
            var tree = _trees[filePath];
            var before = tree.GetText().ToString();
            var text = before;
            var ordered = edits.OrderByDescending(e => e.Start).ToList();
            var changed = false;
            foreach (var e in ordered)
            {
                if (e.Start < 0 || e.Start + e.Length > text.Length)
                {
                    result.Warnings.Add($"edit out of range in {filePath}");
                    continue;
                }
                text = text.Remove(e.Start, e.Length).Insert(e.Start, e.Text);
                changed = true;
            }
            if (!changed)
                continue;
            result.ChangedFiles.Add(filePath);
            changes.Add(new FileChange(filePath, before, text));
            if (apply)
            {
                var encoding = tree.GetText().Encoding ?? new System.Text.UTF8Encoding(false);
                await File.WriteAllTextAsync(filePath, text, encoding);
            }
        }
        return changes;
    }
}

public sealed record FileChange(string Path, string Before, string After);
