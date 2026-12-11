using Microsoft.Build.Locator;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.MSBuild;

namespace FusionMapper.Migration;

public static class WorkspaceFactory
{
    private static bool _registered;

    public static async Task<Solution> LoadAsync(string? solutionPath, Action<string>? log = null, CancellationToken cancellationToken = default)
    {
        if (!_registered)
        {
            MSBuildLocator.RegisterDefaults();
            _registered = true;
        }

        solutionPath ??= FindSolution(Directory.GetCurrentDirectory());
        if (solutionPath is null || !File.Exists(solutionPath))
            throw new FileNotFoundException($"Solution not found: {solutionPath ?? "(none)"}");

        var workspace = MSBuildWorkspace.Create();
        workspace.RegisterWorkspaceFailedHandler(e =>
        {
            var msg = e.Diagnostic.Message;
            if (msg.Contains("уязвимость", StringComparison.OrdinalIgnoreCase)
                || msg.Contains("vulnerability", StringComparison.OrdinalIgnoreCase)
                || msg.Contains("Razor", StringComparison.OrdinalIgnoreCase))
                return;
            if (e.Diagnostic.Kind == WorkspaceDiagnosticKind.Failure)
                log?.Invoke($"[workspace] {msg}");
        });

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var solution = await workspace.OpenSolutionAsync(solutionPath, cancellationToken: cancellationToken);
        log?.Invoke($"Loaded {solution.Projects.Count()} projects from {solutionPath} in {sw.Elapsed.TotalSeconds:F1}s");
        return solution;
    }

    public static string? FindSolution(string startDir)
    {
        var dir = new DirectoryInfo(startDir);
        while (dir is not null)
        {
            var slnx = dir.GetFiles("*.slnx").FirstOrDefault();
            if (slnx is not null)
                return slnx.FullName;
            var sln = dir.GetFiles("*.sln").FirstOrDefault();
            if (sln is not null)
                return sln.FullName;
            dir = dir.Parent;
        }
        return null;
    }
}
