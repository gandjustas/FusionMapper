using Microsoft.CodeAnalysis;
using Microsoft.Extensions.Configuration;
using Spectre.Console;
using Spectre.Console.Cli;
using System.Text.Json;

namespace FusionMapper.Migration;

public static class Program
{
    public static int Main(string[] args)
    {
        var app = new CommandApp();
        app.Configure(config =>
        {
            config.SetApplicationName("fusion-migrate");
            config.AddCommand<AnalyzeCommand>("analyze")
                .WithDescription("Index AutoMapper mapping pairs and report migration feasibility.");
            config.AddCommand<PlanCommand>("plan")
                .WithDescription("Plan attribute placement and auto/manual decisions per scope.");
            config.AddCommand<MigrateCommand>("migrate")
                .WithDescription("Rewrite mapping calls to FusionMapper (dry-run unless --apply).");
        });
        return app.Run(args);
    }

    public static MigrationConfig LoadConfig(string? configPath)
    {
        var builder = new ConfigurationBuilder();
        if (configPath is not null && File.Exists(configPath))
            builder.AddJsonFile(configPath, optional: false);
        var config = new MigrationConfig();
        builder.Build().Bind(config);
        config.Validate();
        return config;
    }

    public static async Task<(MigrationConfig Config, string OutDir, Solution Solution)> LoadAsync(
        string? solution, string? configPath, string? output, Action<string>? log, CancellationToken cancellationToken)
    {
        var config = LoadConfig(configPath);
        var outDir = output ?? config.Output;
        Directory.CreateDirectory(outDir);
        var sol = await WorkspaceFactory.LoadAsync(solution ?? config.Solution, log, cancellationToken);
        return (config, outDir, sol);
    }

    public static void Log(string msg) => AnsiConsole.MarkupLine($"[grey]{Markup.Escape(msg)}[/]");

    public static async Task VerifyBuildAsync(string solutionPath, CancellationToken cancellationToken)
    {
        AnsiConsole.MarkupLine("[yellow]Verifying build...[/]");
        var psi = new System.Diagnostics.ProcessStartInfo("dotnet", $"build \"{solutionPath}\" --nologo -v q")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using var proc = System.Diagnostics.Process.Start(psi)!;
        var stdout = await proc.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderr = await proc.StandardError.ReadToEndAsync(cancellationToken);
        await proc.WaitForExitAsync(cancellationToken);
        var fmap = (stdout + stderr).Split('\n').Where(l => l.Contains("FMAP")).Select(l => l.Trim()).ToList();
        foreach (var l in fmap.Take(50))
            AnsiConsole.MarkupLine($"[grey]{Markup.Escape(l)}[/]");
        AnsiConsole.MarkupLine(proc.ExitCode == 0
            ? $"[green]Verify build OK[/] ({fmap.Count} FMAP diagnostics)"
            : $"[red]Verify build FAILED (exit {proc.ExitCode}, {fmap.Count} FMAP diagnostics)[/]");
    }
}

internal sealed class AnalyzeCommand : AsyncCommand<AnalyzeCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "[solution]")]
        public string? Solution { get; init; }

        [CommandOption("-c|--config")]
        public string? Config { get; init; }

        [CommandOption("-o|--output")]
        public string? Output { get; init; }
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var (config, outDir, solution) = await Program.LoadAsync(settings.Solution, settings.Config, settings.Output, Program.Log, cancellationToken);
        var pairs = await PairExtractor.ExtractAsync(solution, config);

        var versions = new List<string>();
        foreach (var p in solution.Projects)
        {
            var c = await p.GetCompilationAsync(cancellationToken);
            var api = c is null ? null : AutoMapperApi.Resolve(c);
            if (api is not null && !versions.Contains(api.Version.ToString()))
                versions.Add(api.Version.ToString());
        }

        AnsiConsole.MarkupLine($"[green]Pairs:[/] {pairs.Count}  [green]AutoMapper versions:[/] {string.Join(", ", versions)}");
        AnsiConsole.MarkupLine($"[green]Simple:[/] {pairs.Count(p => p.IsSimple)}  [green]Whitelist:[/] {pairs.Count(p => p.Whitelist)}  [green]NullSkip:[/] {pairs.Count(p => p.NullSkipAll)}  [green]Manual-configs:[/] {pairs.Count(p => p.Configs.Any(c => c.Kind == ConfigKind.Manual))}");

        var table = new Table().AddColumns("Flag", "Count");
        foreach (var g in pairs.SelectMany(p => p.Flags).GroupBy(f => f.Split(':')[0]).OrderByDescending(g => g.Count()))
            table.AddRow(g.Key, g.Count().ToString());
        AnsiConsole.Write(table);

        var reportPath = Path.Combine(outDir, "pairs.json");
        await File.WriteAllTextAsync(reportPath, JsonSerializer.Serialize(pairs, new JsonSerializerOptions { WriteIndented = true }), cancellationToken);
        AnsiConsole.MarkupLine($"[grey]Report:[/] {reportPath}");
        return 0;
    }
}

internal sealed class PlanCommand : AsyncCommand<PlanCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "[solution]")]
        public string? Solution { get; init; }

        [CommandOption("-c|--config")]
        public string? Config { get; init; }

        [CommandOption("-o|--output")]
        public string? Output { get; init; }
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var (config, outDir, solution) = await Program.LoadAsync(settings.Solution, settings.Config, settings.Output, null, cancellationToken);
        var pairs = await PairExtractor.ExtractAsync(solution, config);
        var attributes = Planner.Plan(pairs, pairs);
        AnsiConsole.MarkupLine($"[green]Pairs:[/] {pairs.Count}  [green]Auto:[/] {pairs.Count(p => p.ManualReason is null)}  [green]Attributes:[/] {attributes.Count}");
        var table = new Table().AddColumns("Manual reason", "Count");
        foreach (var g in pairs.Where(p => p.ManualReason is not null).GroupBy(p => p.ManualReason!.Split(':')[0]).OrderByDescending(g => g.Count()))
            table.AddRow(g.Key, g.Count().ToString());
        AnsiConsole.Write(table);
        await File.WriteAllTextAsync(Path.Combine(outDir, "plan.json"), JsonSerializer.Serialize(new { pairs, attributes }, new JsonSerializerOptions { WriteIndented = true }), cancellationToken);
        return 0;
    }
}

internal sealed class MigrateCommand : AsyncCommand<MigrateCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "[scope]")]
        public string? Scope { get; init; }

        [CommandOption("-s|--solution")]
        public string? Solution { get; init; }

        [CommandOption("-c|--config")]
        public string? Config { get; init; }

        [CommandOption("-o|--output")]
        public string? Output { get; init; }

        [CommandOption("--apply")]
        public bool Apply { get; init; }

        [CommandOption("--diff")]
        public bool Diff { get; init; }

        [CommandOption("--verify")]
        public bool Verify { get; init; }
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var (config, outDir, solution) = await Program.LoadAsync(settings.Solution, settings.Config, settings.Output, Program.Log, cancellationToken);

        var scope = Path.GetFullPath(settings.Scope ?? config.Scope ?? Path.GetDirectoryName(solution.FilePath!)!);
        var allPairs = await PairExtractor.ExtractAsync(solution, config);
        var modulePairs = allPairs.Where(p => PathUtil.IsUnder(p.FilePath, scope)).ToList();
        AnsiConsole.MarkupLine($"[green]Scope pairs:[/] {modulePairs.Count} (global {allPairs.Count})");

        var attributes = Planner.Plan(allPairs, modulePairs);
        var compilations = new Dictionary<string, Compilation>();
        foreach (var project in solution.Projects)
        {
            if (project.FilePath is null || !PathUtil.IsUnder(project.FilePath, scope))
                continue;
            var comp = await project.GetCompilationAsync(cancellationToken);
            if (comp is not null)
                compilations[project.Name] = comp;
        }
        var conversions = ConversionGenerator.Generate(modulePairs, compilations);
        AnsiConsole.MarkupLine($"[green]Auto:[/] {modulePairs.Count(p => p.ManualReason is null)}  [green]Conversions:[/] {conversions.Count(c => c.Usable)}/{conversions.Count}  [green]Attributes:[/] {attributes.Count}");

        var result = await MigrationRewriter.ApplyAsync(solution, modulePairs, attributes, conversions, scope, settings.Apply, config);
        AnsiConsole.MarkupLine($"[green]Calls rewritten:[/] {result.CallsRewritten}  [green]Profiles removed:[/] {result.ProfilesRemoved}  [green]Changed files:[/] {result.ChangedFiles.Count} (apply={settings.Apply})");
        if (result.ProjectsNeedingPackage.Count > 0)
        {
            AnsiConsole.MarkupLine("[yellow]Projects needing FusionMapper package:[/]");
            foreach (var p in result.ProjectsNeedingPackage.Distinct())
                AnsiConsole.MarkupLine($"  {Markup.Escape(p)}");
        }
        foreach (var w in result.Warnings.Take(50))
            AnsiConsole.MarkupLine($"[grey]{Markup.Escape(w)}[/]");

        var scopeName = Path.GetFileName(PathUtil.TrimEndingSeparator(scope));
        if (settings.Diff || !settings.Apply)
        {
            var diffPath = Path.Combine(outDir, $"migrate-{scopeName}.diff");
            var diff = new System.Text.StringBuilder();
            foreach (var change in result.Changes)
                diff.Append(DiffWriter.UnifiedDiff(change.Path, change.Before, change.After));
            await File.WriteAllTextAsync(diffPath, diff.ToString(), cancellationToken);
            AnsiConsole.MarkupLine($"[grey]Diff:[/] {diffPath}");
        }

        if (settings.Verify && settings.Apply)
            await Program.VerifyBuildAsync(solution.FilePath!, cancellationToken);

        var report = new
        {
            scope,
            apply = settings.Apply,
            autoPairs = modulePairs.Where(p => p.ManualReason is null).Select(p => new { p.Key, p.FilePath, p.Line }),
            manualPairs = modulePairs.Where(p => p.ManualReason is not null).Select(p => new { p.Key, p.FilePath, p.Line, p.ManualReason, p.Flags }),
            attributes = attributes.Select(a => new { a.TargetType, a.MemberName, a.Kind, a.Path }),
            conversions = conversions.Select(c => new { c.Pair.Key, c.MethodName, usable = c.Usable, problems = c.Problems }),
            changedFiles = result.ChangedFiles,
            projectsNeedingPackage = result.ProjectsNeedingPackage.Distinct(),
            warnings = result.Warnings,
        };
        var reportPath = Path.Combine(outDir, $"migrate-{Path.GetFileName(PathUtil.TrimEndingSeparator(scope))}.json");
        await File.WriteAllTextAsync(reportPath, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }), cancellationToken);
        AnsiConsole.MarkupLine($"[grey]Report:[/] {reportPath}");
        return 0;
    }
}
