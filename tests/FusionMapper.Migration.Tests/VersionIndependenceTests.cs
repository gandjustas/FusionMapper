using FusionMapper.Migration;
using System.Diagnostics;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace FusionMapper.Migration.Tests;

public class VersionIndependenceTests
{
    [Test]
    [Arguments("13.0.1")]
    [Arguments("17.0.0")]
    public async Task Extracts_Pairs_And_Detects_Version(string autoMapperVersion)
    {
        var dir = Path.Combine(Path.GetTempPath(), "fm-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "Sample.csproj"),
                $"""
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net8.0</TargetFramework>
                    <Nullable>enable</Nullable>
                    <ImplicitUsings>enable</ImplicitUsings>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="AutoMapper" Version="{autoMapperVersion}" />
                  </ItemGroup>
                </Project>
                """);
            File.WriteAllText(Path.Combine(dir, "Sample.slnx"),
                """
                <Solution>
                  <Project Path="Sample.csproj" />
                </Solution>
                """);
            File.WriteAllText(Path.Combine(dir, "MappingProfile.cs"),
                """
                using AutoMapper;

                public class Source { public int Id { get; set; } public string Name { get; set; } = ""; }
                public class Destination { public int Id { get; set; } public string Name { get; set; } = ""; }

                public class MappingProfile : Profile
                {
                    public MappingProfile()
                    {
                        CreateMap<Source, Destination>();
                    }
                }
                """);

            await RunDotnet("restore", dir);

            var solution = await WorkspaceFactory.LoadAsync(Path.Combine(dir, "Sample.slnx"));
            var pairs = await PairExtractor.ExtractAsync(solution, new MigrationConfig());

            await Assert.That(pairs.Count).IsEqualTo(1);
            await Assert.That(pairs[0].SourceType).IsEqualTo("Source");
            await Assert.That(pairs[0].TargetType).IsEqualTo("Destination");

            var compilation = await solution.Projects.Single().GetCompilationAsync();
            var api = AutoMapperApi.Resolve(compilation!);
            await Assert.That(api).IsNotNull();
            await Assert.That(api!.Version.Major).IsEqualTo(int.Parse(autoMapperVersion.Split('.')[0]));
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* best effort */ }
        }
    }

    private static async Task RunDotnet(string args, string workingDir)
    {
        var psi = new ProcessStartInfo("dotnet", args)
        {
            WorkingDirectory = workingDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using var proc = Process.Start(psi)!;
        await proc.WaitForExitAsync();
        if (proc.ExitCode != 0)
            throw new InvalidOperationException($"dotnet {args} failed: {await proc.StandardError.ReadToEndAsync()}");
    }
}
