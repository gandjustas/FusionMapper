using BenchmarkDotNet.Running;
using FusionMapper.Benchmarks;

#if NET11_0_OR_GREATER
// BenchmarkDotNet 0.15.8 cannot resolve the net11.0 SDK moniker for its generated project.
if (args.Length == 0)
{
    args = ["--filter", "*.SimpleMappingBenchmark.*", "*.CollectionMappingBenchmark.*",
        "*.NestedMappingBenchmark.*", "*.UpdateInPlaceBenchmark.*", "*.ProjectionBenchmark.*"];
}

if (!args.Contains("--inProcess", StringComparer.OrdinalIgnoreCase) && !args.Contains("-i", StringComparer.Ordinal))
{
    args = [.. args, "--inProcess"];
}
#endif

if (args.Length == 0)
{
    BenchmarkRunner.Run<SimpleMappingBenchmark>();
    BenchmarkRunner.Run<CollectionMappingBenchmark>();
    BenchmarkRunner.Run<NestedMappingBenchmark>();
    BenchmarkRunner.Run<UpdateInPlaceBenchmark>();
    BenchmarkRunner.Run<ProjectionBenchmark>();
}
else
{
    BenchmarkSwitcher.FromAssembly(typeof(SimpleMappingBenchmark).Assembly).Run(args);
}
