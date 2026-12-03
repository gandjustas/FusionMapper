using Spectre.Console.Cli;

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
}

internal sealed class AnalyzeCommand : Command<AnalyzeCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "[solution]")]
        public string? Solution { get; init; }
    }

    public override int Execute(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        Spectre.Console.AnsiConsole.MarkupLine($"[green]fusion-migrate[/] analyze: {settings.Solution ?? "(auto)"}");
        return 0;
    }
}
