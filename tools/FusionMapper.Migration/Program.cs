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
        return config;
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
        var config = Program.LoadConfig(settings.Config);
        var solutionPath = settings.Solution ?? config.Solution;
        var outDir = settings.Output ?? config.Output;
        Directory.CreateDirectory(outDir);

        var solution = await WorkspaceFactory.LoadAsync(solutionPath, msg => AnsiConsole.MarkupLine($"[grey]{Markup.Escape(msg)}[/]"), cancellationToken);
        var pairs = await PairExtractor.ExtractAsync(solution, config);

        var versions = solution.Projects
            .Select(p => p.GetCompilationAsync(cancellationToken).GetAwaiter().GetResult())
            .Where(c => c is not null)
            .Select(c => AutoMapperApi.Resolve(c!))
            .Where(a => a is not null)
            .Select(a => a!.Version.ToString())
            .Distinct()
            .ToList();

        AnsiConsole.MarkupLine($"[green]Pairs:[/] {pairs.Count}  [green]AutoMapper versions:[/] {string.Join(", ", versions)}");
        AnsiConsole.MarkupLine($"[green]Simple:[/] {pairs.Count(p => p.IsSimple)}  [green]Whitelist:[/] {pairs.Count(p => p.Whitelist)}  [green]NullSkip:[/] {pairs.Count(p => p.NullSkipAll)}  [green]Manual-configs:[/] {pairs.Count(p => p.Configs.Any(c => c.Kind == ConfigKind.Manual))}");

        var table = new Table().AddColumns("Flag", "Count");
        foreach (var g in pairs.SelectMany(p => p.Flags).GroupBy(f => f.Split(':')[0]).OrderByDescending(g => g.Count()))
            table.AddRow(g.Key, g.Count().ToString());
        AnsiConsole.Write(table);

        var json = JsonSerializer.Serialize(pairs, new JsonSerializerOptions { WriteIndented = true });
        var reportPath = Path.Combine(outDir, "pairs.json");
        await File.WriteAllTextAsync(reportPath, json, cancellationToken);
        AnsiConsole.MarkupLine($"[grey]Report:[/] {reportPath}");
        return 0;
    }
}
