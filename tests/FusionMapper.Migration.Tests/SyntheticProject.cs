using FusionMapper.Migration;
using Microsoft.CodeAnalysis;
using System.Diagnostics;

namespace FusionMapper.Migration.Tests;

// Scaffolds a throwaway project (AutoMapper [+ FusionMapper]) in a temp dir, restores it,
// and exposes the loaded Roslyn Solution for engine tests.
internal sealed class SyntheticProject : IAsyncDisposable
{
    public string Dir { get; }
    public string SolutionPath { get; }

    private SyntheticProject(string dir, string solutionPath)
    {
        Dir = dir;
        SolutionPath = solutionPath;
    }

    public static async Task<SyntheticProject> CreateAsync(
        string sources,
        string autoMapperVersion = "13.0.1",
        bool withFusionMapper = false,
        string tfm = "net8.0")
    {
        var dir = Path.Combine(Path.GetTempPath(), "fm-syn-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);

        var packages = $"    <PackageReference Include=\"AutoMapper\" Version=\"{autoMapperVersion}\" />";
        if (withFusionMapper)
            packages += "\n    <PackageReference Include=\"FusionMapper\" Version=\"1.1.3\" />";

        var csproj = "<Project Sdk=\"Microsoft.NET.Sdk\">\n"
            + "  <PropertyGroup>\n"
            + $"    <TargetFramework>{tfm}</TargetFramework>\n"
            + "    <Nullable>enable</Nullable>\n"
            + "    <ImplicitUsings>enable</ImplicitUsings>\n"
            + "    <NoWarn>$(NoWarn);CS8618;CS0169;CS0649</NoWarn>\n"
            + "  </PropertyGroup>\n"
            + "  <ItemGroup>\n"
            + packages + "\n"
            + "  </ItemGroup>\n"
            + "</Project>\n";
        await File.WriteAllTextAsync(Path.Combine(dir, "Sample.csproj"), csproj);
        await File.WriteAllTextAsync(Path.Combine(dir, "Sample.slnx"), """
            <Solution>
              <Project Path="Sample.csproj" />
            </Solution>
            """);
        await File.WriteAllTextAsync(Path.Combine(dir, "Sources.cs"), sources);

        await RunDotnetAsync("restore", dir);
        return new SyntheticProject(dir, Path.Combine(dir, "Sample.slnx"));
    }

    public Task<Solution> LoadAsync() => WorkspaceFactory.LoadAsync(SolutionPath);

    public async Task<(int ExitCode, string Output)> BuildAsync()
    {
        var psi = new ProcessStartInfo("dotnet", "build --nologo -v q")
        {
            WorkingDirectory = Dir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using var proc = Process.Start(psi)!;
        var stdout = await proc.StandardOutput.ReadToEndAsync();
        var stderr = await proc.StandardError.ReadToEndAsync();
        await proc.WaitForExitAsync();
        return (proc.ExitCode, stdout + stderr);
    }

    private static async Task RunDotnetAsync(string args, string workingDir)
    {
        var psi = new ProcessStartInfo("dotnet", args)
        {
            WorkingDirectory = workingDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using var proc = Process.Start(psi)!;
        var stderr = await proc.StandardError.ReadToEndAsync();
        await proc.WaitForExitAsync();
        if (proc.ExitCode != 0)
            throw new InvalidOperationException($"dotnet {args} failed: {stderr}");
    }

    public ValueTask DisposeAsync()
    {
        try { Directory.Delete(Dir, recursive: true); } catch { /* best effort */ }
        return ValueTask.CompletedTask;
    }
}
