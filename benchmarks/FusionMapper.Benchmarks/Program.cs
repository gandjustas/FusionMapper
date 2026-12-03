using BenchmarkDotNet.Running;
using FusionMapper.Benchmarks;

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
